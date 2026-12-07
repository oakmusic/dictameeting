using System.Runtime.Versioning;
using DictaMeeting.ScreenCapture.Interfaces;
using DictaMeeting.ScreenCapture.Models;
using Microsoft.Extensions.Logging;
using Windows.Foundation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace DictaMeeting.ScreenCapture.Capture;

/// <summary>
/// Captura puntual de una ventana con Windows Graphics Capture.
/// En cada captura se abre una sesión efímera (pool de 1 búfer), se espera el primer fotograma,
/// se copia a CPU y se liberan pool y sesión. Entre capturas no queda nada activo, por lo que el
/// coste en reposo es nulo y no se retienen fotogramas antiguos. Funciona con la ventana tapada
/// o en segundo plano; el cursor se excluye para no provocar cambios falsos.
/// </summary>
public sealed class WindowsGraphicsCaptureService : IWindowCaptureService
{
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DisposeWaitTimeout = TimeSpan.FromSeconds(5);

    private readonly ILogger<WindowsGraphicsCaptureService>? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lazy<bool> _isSupported;
    private IDirect3DDevice? _device;
    private bool _disposed;

    public WindowsGraphicsCaptureService(ILogger<WindowsGraphicsCaptureService>? logger = null)
    {
        _logger = logger;
        _isSupported = new Lazy<bool>(CheckSupport);
    }

    public bool IsSupported => _isSupported.Value;

    private bool CheckSupport()
    {
        // CreateForWindow (IGraphicsCaptureItemInterop) requiere Windows 10 1903 (build 18362)
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            return false;
        }

        try
        {
            return GraphicsCaptureSession.IsSupported();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Windows Graphics Capture no está disponible en este sistema.");
            return false;
        }
    }

    public async Task<CapturedFrame?> CaptureWindowAsync(IntPtr windowHandle, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsSupported || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            throw new PlatformNotSupportedException("Windows Graphics Capture no está disponible.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Dispose pudo ejecutarse mientras se esperaba el turno: no crear un dispositivo nuevo tras liberarlo
            ObjectDisposedException.ThrowIf(_disposed, this);
            return await CaptureCoreAsync(windowHandle, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not WindowUnavailableException and not OperationCanceledException and not ObjectDisposedException)
        {
            // Posible pérdida del dispositivo gráfico (cambio de GPU, suspensión...): se recrea en el siguiente intento
            ResetDevice();
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    [SupportedOSPlatform("windows10.0.18362.0")]
    private async Task<CapturedFrame?> CaptureCoreAsync(IntPtr windowHandle, CancellationToken cancellationToken)
    {
        GraphicsCaptureItem item;
        try
        {
            item = CaptureInterop.CreateItemForWindow(windowHandle);
        }
        catch (Exception ex)
        {
            throw new WindowUnavailableException("No se puede capturar la ventana seleccionada.", ex);
        }

        var size = item.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return null;
        }

        var device = _device ??= CaptureInterop.CreateDirect3DDevice();
        var arrived = new TaskCompletionSource<Direct3D11CaptureFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
        using var session = framePool.CreateCaptureSession(item);

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            try { session.IsCursorCaptureEnabled = false; } catch { /* API opcional según la build */ }
        }

        // Delegados guardados para desuscribirlos al terminar: no deben mantener vivos el pool ni el item
        TypedEventHandler<Direct3D11CaptureFramePool, object> onFrameArrived = (pool, _) =>
        {
            var frame = pool.TryGetNextFrame();
            if (frame != null && !arrived.TrySetResult(frame))
            {
                frame.Dispose();
            }
        };
        TypedEventHandler<GraphicsCaptureItem, object> onClosed =
            (_, _) => arrived.TrySetException(new WindowUnavailableException("La ventana capturada se ha cerrado."));

        framePool.FrameArrived += onFrameArrived;
        item.Closed += onClosed;
        Direct3D11CaptureFrame? captured;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(FrameTimeout);
            using var registration = timeout.Token.Register(() => arrived.TrySetResult(null));

            session.StartCapture();
            captured = await arrived.Task.ConfigureAwait(false);
        }
        finally
        {
            framePool.FrameArrived -= onFrameArrived;
            item.Closed -= onClosed;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            // El fotograma pudo llegar justo al cancelar: su textura de GPU se libera ya, no en el finalizador
            captured?.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (captured == null)
        {
            _logger?.LogDebug("No llegó ningún fotograma de la ventana en {Timeout}.", FrameTimeout);
            return null;
        }

        using (captured)
        {
            var capturedAt = DateTimeOffset.Now;
            using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(captured.Surface, BitmapAlphaMode.Premultiplied);
            return CopyToFrame(bitmap, capturedAt);
        }
    }

    /// <summary>Copia el SoftwareBitmap (que puede tener stride con relleno) a un búfer BGRA empaquetado.</summary>
    [SupportedOSPlatform("windows10.0.18362.0")]
    private static unsafe CapturedFrame CopyToFrame(SoftwareBitmap bitmap, DateTimeOffset capturedAt)
    {
        using var buffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read);
        var plane = buffer.GetPlaneDescription(0);
        using var reference = buffer.CreateReference();
        reference.As<CaptureInterop.IMemoryBufferByteAccess>().GetBuffer(out byte* data, out uint capacity);

        int width = plane.Width;
        int height = plane.Height;
        int rowBytes = width * 4;
        long required = plane.StartIndex + (long)plane.Stride * (height - 1) + rowBytes;
        if (required > capacity)
        {
            throw new InvalidOperationException("El búfer del fotograma es más pequeño de lo esperado.");
        }

        var frame = CapturedFrame.Rent(width, height, capturedAt);
        var dst = frame.Pixels;
        for (int y = 0; y < height; y++)
        {
            new ReadOnlySpan<byte>(data + plane.StartIndex + (long)y * plane.Stride, rowBytes)
                .CopyTo(dst.Slice(y * rowBytes, rowBytes));
        }
        return frame;
    }

    private void ResetDevice()
    {
        try { _device?.Dispose(); } catch { /* ignorar */ }
        _device = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Esperar a que termine una captura en curso antes de liberar el dispositivo que está usando
        bool acquired = false;
        try
        {
            acquired = _gate.Wait(DisposeWaitTimeout);
        }
        catch
        {
            // Cierre de la aplicación: no bloquear
        }

        try
        {
            ResetDevice();
        }
        finally
        {
            if (acquired) _gate.Release();
        }
    }
}
