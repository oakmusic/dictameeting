using DictaMeeting.ScreenCapture.Interfaces;
using DictaMeeting.ScreenCapture.Models;
using Microsoft.Extensions.Logging;

namespace DictaMeeting.ScreenCapture.Services;

/// <summary>
/// Orquesta la captura periódica de la ventana elegida mientras dura la grabación.
/// Un único bucle en segundo plano comprueba cada segundo el estado de la ventana (llamadas Win32
/// baratas, para que la interfaz refleje enseguida si se minimiza o se cierra) y, cuando vence el
/// intervalo configurado, captura, compara contra la última captura GUARDADA y guarda solo si hay
/// un cambio significativo. Nada se ejecuta en el hilo de la interfaz ni toca el pipeline de audio.
/// </summary>
public sealed class ScreenshotSessionService : IScreenshotSessionService
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryAfterEmptyFrame = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RetryAfterError = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RetryAfterLowDiskSpace = TimeSpan.FromSeconds(60);
    // Fallos seguidos de "ventana no disponible" (con la ventana abierta) antes de darla por perdida
    private const int MaxConsecutiveUnavailable = 3;

    private readonly IWindowCaptureService _capture;
    private readonly IWindowEnumerationService _windows;
    private readonly IFrameChangeDetector _detector;
    private readonly IScreenshotStorageService _storage;
    private readonly ILogger<ScreenshotSessionService>? _logger;
    private readonly TimeSpan _pollInterval;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);

    private volatile WindowInfo? _target;
    private volatile ScreenshotCaptureSettings _settings = ScreenshotCaptureSettings.Default;
    private int _targetChanged;

    // Estado de la sesión: solo lo modifica el bucle (o Start/Stop con el bucle detenido)
    private ScreenshotSessionContext? _context;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private FrameSignature? _lastSavedSignature;
    private int _savedCount;
    private double? _lastChangePercent;
    private DateTimeOffset? _lastSavedAt;
    private DateTimeOffset _nextCaptureAt;
    private IntPtr _unavailableHandle;
    private int _consecutiveUnavailable;
    private bool _lowDiskSpaceReported;
    private ScreenshotSessionStatus _status = ScreenshotSessionStatus.Inactive;

    public ScreenshotSessionService(
        IWindowCaptureService capture,
        IWindowEnumerationService windows,
        IFrameChangeDetector detector,
        IScreenshotStorageService storage,
        ILogger<ScreenshotSessionService>? logger = null,
        TimeSpan? pollInterval = null)
    {
        _capture = capture;
        _windows = windows;
        _detector = detector;
        _storage = storage;
        _logger = logger;
        _pollInterval = pollInterval ?? DefaultPollInterval;
    }

    public event EventHandler<ScreenshotSessionStatus>? StatusChanged;

    public bool IsSupported => _capture.IsSupported;

    public bool IsRunning
    {
        get { lock (_sync) return _loop != null; }
    }

    public ScreenshotSessionStatus Status => Volatile.Read(ref _status);

    public void SetTarget(WindowInfo? window)
    {
        _target = window;
        Interlocked.Exchange(ref _targetChanged, 1);
    }

    public void UpdateSettings(ScreenshotCaptureSettings settings)
    {
        _settings = settings ?? ScreenshotCaptureSettings.Default;
    }

    public async Task StartAsync(ScreenshotSessionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Inicio y parada se serializan: una parada lenta (captura en curso) no puede pisar una sesión nueva
        await _lifecycle.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);

            if (!IsSupported)
            {
                Publish(ScreenshotSessionState.Unsupported, null);
                return;
            }

            BeginSession(context);
            lock (_sync)
            {
                _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var token = _cts.Token;
                _loop = Task.Run(() => RunLoopAsync(token), CancellationToken.None);
            }
            _logger?.LogInformation("Captura periódica de ventana iniciada en '{Dir}'.", context.MeetingDirectory);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        Task? loop;
        CancellationTokenSource? cts;
        lock (_sync)
        {
            loop = _loop;
            cts = _cts;
            _loop = null;
            _cts = null;
        }

        if (cts != null)
        {
            cts.Cancel();
            if (loop != null)
            {
                try { await loop.ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { /* el bucle ya registra sus errores */ }
            }
            cts.Dispose();
            _logger?.LogInformation("Captura periódica de ventana detenida ({Count} capturas guardadas).", _savedCount);
        }

        _context = null;
        _lastSavedSignature = null;
        Publish(ScreenshotSessionState.Inactive, null, reset: true);
    }

    /// <summary>Inicializa el estado de una sesión nueva (la primera captura se guarda siempre).</summary>
    internal void BeginSession(ScreenshotSessionContext context)
    {
        _context = context;
        _lastSavedSignature = null;
        _savedCount = 0;
        _lastChangePercent = null;
        _lastSavedAt = null;
        _unavailableHandle = IntPtr.Zero;
        _consecutiveUnavailable = 0;
        _lowDiskSpaceReported = false;
        _nextCaptureAt = DateTimeOffset.MinValue;
        Interlocked.Exchange(ref _targetChanged, 0);
    }

    /// <summary>Marca la captura como vencida (uso en pruebas).</summary>
    internal void ForceCaptureDue() => _nextCaptureAt = DateTimeOffset.MinValue;

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(_pollInterval);
            do
            {
                try
                {
                    await TickAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // Nunca se debe propagar: la grabación de audio continúa pase lo que pase aquí
                    _logger?.LogError(ex, "Error inesperado en la captura periódica de ventana.");
                    Publish(ScreenshotSessionState.Error, _target?.Title);
                }
            }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Parada normal
        }
    }

    /// <summary>Una iteración del bucle: vigila la ventana y captura si ha vencido el intervalo.</summary>
    internal async Task TickAsync(CancellationToken ct)
    {
        var context = _context;
        if (context == null) return;

        if (Interlocked.Exchange(ref _targetChanged, 0) == 1)
        {
            // Ventana nueva: su primera captura se guarda siempre
            _lastSavedSignature = null;
            _unavailableHandle = IntPtr.Zero;
            _consecutiveUnavailable = 0;
            _nextCaptureAt = DateTimeOffset.MinValue;
        }

        var target = _target;
        if (target == null)
        {
            Publish(ScreenshotSessionState.NoWindow, null);
            return;
        }

        var state = _windows.GetWindowState(target);
        if (state == WindowVisualState.Closed || _unavailableHandle == target.Handle)
        {
            Publish(ScreenshotSessionState.WindowLost, target.Title);
            return;
        }
        var title = _windows.GetWindowTitle(target.Handle) is { Length: > 0 } t ? t : target.Title;
        if (state == WindowVisualState.Minimized)
        {
            // Sin capturas mientras esté minimizada; al restaurarse se captura de inmediato si había vencido
            Publish(ScreenshotSessionState.Minimized, title);
            return;
        }

        var now = DateTimeOffset.Now;
        if (now < _nextCaptureAt)
        {
            if (_status.State is ScreenshotSessionState.Minimized or ScreenshotSessionState.NoWindow or ScreenshotSessionState.Inactive)
            {
                Publish(ScreenshotSessionState.Active, title);
            }
            return;
        }

        var settings = _settings;
        _nextCaptureAt = now + settings.Interval;

        CapturedFrame? frame;
        try
        {
            frame = await _capture.CaptureWindowAsync(target.Handle, ct).ConfigureAwait(false);
        }
        catch (WindowUnavailableException ex)
        {
            // Solo se da por perdida si está cerrada de verdad o si el fallo persiste: un fallo puntual se reintenta
            _consecutiveUnavailable++;
            if (_windows.GetWindowState(target) == WindowVisualState.Closed || _consecutiveUnavailable >= MaxConsecutiveUnavailable)
            {
                _logger?.LogWarning(ex, "La ventana seleccionada ya no está disponible para capturar.");
                _unavailableHandle = target.Handle;
                Publish(ScreenshotSessionState.WindowLost, target.Title);
                return;
            }

            _logger?.LogWarning(ex, "No se pudo capturar la ventana ({Attempt}/{Max}); se reintentará.", _consecutiveUnavailable, MaxConsecutiveUnavailable);
            _nextCaptureAt = now + Min(settings.Interval, RetryAfterError);
            Publish(ScreenshotSessionState.Error, title);
            return;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Fallo al capturar la ventana; se reintentará.");
            _nextCaptureAt = now + Min(settings.Interval, RetryAfterError);
            Publish(ScreenshotSessionState.Error, title);
            return;
        }

        if (frame == null)
        {
            _consecutiveUnavailable = 0;
            _nextCaptureAt = now + Min(settings.Interval, RetryAfterEmptyFrame);
            Publish(ScreenshotSessionState.Active, title);
            return;
        }

        _consecutiveUnavailable = 0;
        using (frame)
        {
            // Si se minimizó mientras se capturaba, el fotograma no es fiable: se repite al restaurar
            if (_windows.GetWindowState(target) != WindowVisualState.Normal)
            {
                _nextCaptureAt = DateTimeOffset.MinValue;
                return;
            }

            // No guardar nada fuera del periodo de grabación
            ct.ThrowIfCancellationRequested();

            var signature = _detector.CreateSignature(frame);
            var result = _detector.Evaluate(_lastSavedSignature, signature, settings);
            _lastChangePercent = result.ChangePercent;

            if (result.IsSignificant)
            {
                try
                {
                    var entry = await _storage.SaveAsync(context, frame, result.ChangePercent, title, ct).ConfigureAwait(false);
                    _lastSavedSignature = signature;
                    _savedCount++;
                    _lastSavedAt = entry.CapturedAt;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (InsufficientDiskSpaceException ex)
                {
                    // Se avisa una vez por episodio; la comprobación es barata y se reintenta hasta que haya espacio
                    if (!_lowDiskSpaceReported)
                    {
                        _logger?.LogWarning("Capturas en pausa por falta de espacio en disco: {Message}", ex.Message);
                        _lowDiskSpaceReported = true;
                    }
                    _nextCaptureAt = now + Max(settings.Interval, RetryAfterLowDiskSpace);
                    Publish(ScreenshotSessionState.LowDiskSpace, title);
                    return;
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "No se pudo guardar la captura de pantalla.");
                    _nextCaptureAt = now + Min(settings.Interval, RetryAfterError);
                    Publish(ScreenshotSessionState.Error, title);
                    return;
                }
                _lowDiskSpaceReported = false;
            }
            else
            {
                _logger?.LogDebug("Captura descartada: cambio del {Change:F2} % (umbral {Threshold} %).", result.ChangePercent, settings.ChangeThresholdPercent);
            }
        }

        Publish(ScreenshotSessionState.Active, title);
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private void Publish(ScreenshotSessionState state, string? windowTitle, bool reset = false)
    {
        if (reset)
        {
            _savedCount = 0;
            _lastChangePercent = null;
            _lastSavedAt = null;
        }

        var next = new ScreenshotSessionStatus(state, windowTitle, _savedCount, _lastChangePercent, _lastSavedAt);
        var previous = Interlocked.Exchange(ref _status, next);
        if (previous == next) return;

        try
        {
            StatusChanged?.Invoke(this, next);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error en un suscriptor del estado de capturas.");
        }
    }

    public void Dispose()
    {
        try
        {
            StopAsync().Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // Cierre de la aplicación: no bloquear
        }
    }
}
