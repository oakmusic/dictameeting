using DictaMeeting.ScreenCapture.Models;

namespace DictaMeeting.ScreenCapture.Interfaces;

/// <summary>
/// Captura puntual del contenido de UNA ventana concreta mediante Windows Graphics Capture.
/// Nunca captura el escritorio ni otras ventanas.
/// </summary>
public interface IWindowCaptureService : IDisposable
{
    /// <summary>Indica si el sistema admite Windows Graphics Capture para ventanas (Windows 10 1903 o posterior).</summary>
    bool IsSupported { get; }

    /// <summary>
    /// Obtiene un fotograma de la ventana indicada. Devuelve null si no llega ningún fotograma a tiempo.
    /// Lanza <see cref="WindowUnavailableException"/> si la ventana ya no existe.
    /// </summary>
    Task<CapturedFrame?> CaptureWindowAsync(IntPtr windowHandle, CancellationToken cancellationToken);
}

/// <summary>Excepción lanzada cuando la ventana objetivo se ha cerrado o no se puede capturar.</summary>
public sealed class WindowUnavailableException : Exception
{
    public WindowUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Excepción lanzada cuando no queda espacio libre suficiente para guardar una captura sin comprometer la grabación.</summary>
public sealed class InsufficientDiskSpaceException : IOException
{
    public InsufficientDiskSpaceException(string message, long availableBytes) : base(message)
    {
        AvailableBytes = availableBytes;
    }

    public long AvailableBytes { get; }
}

/// <summary>Enumeración y consulta de estado de ventanas de nivel superior (Win32).</summary>
public interface IWindowEnumerationService
{
    /// <summary>Devuelve las ventanas visibles con título que el usuario puede elegir (excluye la propia app).</summary>
    IReadOnlyList<WindowInfo> GetCapturableWindows();

    /// <summary>Estado actual de la ventana: normal, minimizada o cerrada.</summary>
    WindowVisualState GetWindowState(IntPtr windowHandle);

    /// <summary>
    /// Estado de la ventana elegida, comprobando además que el HWND siga perteneciendo al mismo proceso
    /// (Windows puede reutilizar el identificador de una ventana cerrada para otra distinta).
    /// </summary>
    WindowVisualState GetWindowState(WindowInfo window) => GetWindowState(window.Handle);

    /// <summary>Título actual de la ventana o null si ya no existe.</summary>
    string? GetWindowTitle(IntPtr windowHandle);

    /// <summary>Icono pequeño de la ventana (HICON propiedad de la ventana: NO debe destruirse) o IntPtr.Zero.</summary>
    IntPtr GetWindowIconHandle(IntPtr windowHandle);
}

/// <summary>Firma reducida de un fotograma (escala de grises, 320 px de ancho, desenfocada) para comparar.</summary>
public sealed class FrameSignature
{
    public FrameSignature(int width, int height, byte[] luma)
    {
        Width = width;
        Height = height;
        Luma = luma;
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Luma { get; }
}

/// <summary>Resultado de comparar un fotograma con la última captura guardada.</summary>
public readonly record struct ChangeDetectionResult(bool IsSignificant, double ChangePercent);

/// <summary>Detector de cambios de contenido mediante visión clásica (sin dependencias externas).</summary>
public interface IFrameChangeDetector
{
    FrameSignature CreateSignature(CapturedFrame frame);

    /// <summary>
    /// Compara <paramref name="current"/> con la última firma GUARDADA. Si <paramref name="lastSaved"/> es null
    /// (primera captura de la sesión) el resultado es siempre significativo.
    /// </summary>
    ChangeDetectionResult Evaluate(FrameSignature? lastSaved, FrameSignature current, ScreenshotCaptureSettings settings);
}

/// <summary>Persistencia de capturas y de su índice dentro de la carpeta de la reunión.</summary>
public interface IScreenshotStorageService
{
    /// <summary>Nombre de la subcarpeta dentro de la carpeta de la reunión.</summary>
    string FolderName { get; }

    Task<ScreenshotIndexEntry> SaveAsync(
        ScreenshotSessionContext context,
        CapturedFrame frame,
        double changePercent,
        string? windowTitle,
        CancellationToken cancellationToken);
}

/// <summary>
/// Orquestador de la captura periódica durante la grabación: temporizador en segundo plano,
/// vigilancia del estado de la ventana, detección de cambios y guardado.
/// </summary>
public interface IScreenshotSessionService : IDisposable
{
    bool IsSupported { get; }
    bool IsRunning { get; }
    ScreenshotSessionStatus Status { get; }

    /// <summary>Se dispara (desde un hilo en segundo plano) cuando cambia el estado o el número de capturas.</summary>
    event EventHandler<ScreenshotSessionStatus>? StatusChanged;

    /// <summary>Ventana objetivo; puede cambiarse o quitarse (null) en cualquier momento, también durante la grabación.</summary>
    void SetTarget(WindowInfo? window);

    /// <summary>Sustituye los ajustes; se aplican a partir de la siguiente comprobación.</summary>
    void UpdateSettings(ScreenshotCaptureSettings settings);

    Task StartAsync(ScreenshotSessionContext context, CancellationToken cancellationToken = default);
    Task StopAsync();
}
