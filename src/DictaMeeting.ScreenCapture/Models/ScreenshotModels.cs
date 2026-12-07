namespace DictaMeeting.ScreenCapture.Models;

/// <summary>Ventana de nivel superior candidata a ser capturada.</summary>
public sealed record WindowInfo(IntPtr Handle, string Title, string ProcessName, int ProcessId);

/// <summary>Estado de una ventana consultado mediante Win32.</summary>
public enum WindowVisualState
{
    Normal,
    Minimized,
    Closed
}

/// <summary>Estado de la sesión de capturas durante la grabación.</summary>
public enum ScreenshotSessionState
{
    /// <summary>No hay grabación en curso o la función está desactivada.</summary>
    Inactive,
    /// <summary>Grabando, pero sin ventana seleccionada.</summary>
    NoWindow,
    /// <summary>Capturando con normalidad.</summary>
    Active,
    /// <summary>La ventana está minimizada: no se guardan capturas hasta que se restaure.</summary>
    Minimized,
    /// <summary>La ventana se ha cerrado o ya no existe.</summary>
    WindowLost,
    /// <summary>Error transitorio al capturar; se reintenta en el siguiente intervalo.</summary>
    Error,
    /// <summary>Queda poco espacio libre en el disco de la reunión: las capturas se pausan para no comprometer el audio.</summary>
    LowDiskSpace,
    /// <summary>Windows Graphics Capture no está disponible en este sistema.</summary>
    Unsupported
}

/// <summary>Instantánea inmutable del estado que se publica a la interfaz.</summary>
public sealed record ScreenshotSessionStatus(
    ScreenshotSessionState State,
    string? WindowTitle,
    int SavedCount,
    double? LastChangePercent,
    DateTimeOffset? LastSavedAt)
{
    public static ScreenshotSessionStatus Inactive { get; } = new(ScreenshotSessionState.Inactive, null, 0, null, null);
}

/// <summary>Datos de contexto de la grabación necesarios para iniciar una sesión de capturas.</summary>
public sealed record ScreenshotSessionContext(string MeetingDirectory, DateTimeOffset RecordingStartedAt);

/// <summary>Entrada del índice de capturas de una reunión.</summary>
public sealed class ScreenshotIndexEntry
{
    public string File { get; set; } = string.Empty;
    public int Sequence { get; set; }
    /// <summary>Instante relativo al inicio de la grabación en formato hh:mm:ss.</summary>
    public string RelativeTime { get; set; } = string.Empty;
    public double RelativeSeconds { get; set; }
    public DateTimeOffset CapturedAt { get; set; }
    /// <summary>Porcentaje de píxeles cambiados respecto a la captura guardada anterior (100 en la primera).</summary>
    public double ChangePercent { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? WindowTitle { get; set; }
}

/// <summary>Índice JSON de capturas, guardado en la subcarpeta de la reunión.</summary>
public sealed class ScreenshotIndex
{
    public int Version { get; set; } = 1;
    public DateTimeOffset RecordingStartedAt { get; set; }
    public List<ScreenshotIndexEntry> Captures { get; set; } = new();
}
