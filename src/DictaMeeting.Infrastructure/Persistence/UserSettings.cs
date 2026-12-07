namespace DictaMeeting.Infrastructure.Persistence;

/// <summary>
/// Modelo de configuración de preferencias de usuario persistidas entre sesiones locales.
/// </summary>
public class UserSettings
{
    public bool CaptureMicrophone { get; set; } = true;
    public string? SelectedMicrophoneId { get; set; }
    public string? SelectedMicrophoneName { get; set; }

    public bool CaptureSystemAudio { get; set; } = true;
    public string? SelectedSystemDeviceId { get; set; }
    public string? SelectedSystemDeviceName { get; set; }

    public string? SelectedLiveModel { get; set; }
    public string? SelectedFinalModel { get; set; }

    /// <summary>
    /// Modelo de la transcripción final (nombre de <c>ModelSize</c>: "Qwen3_17B", "LargeV3Turbo"…).
    /// Null = el recomendado para el equipo.
    /// </summary>
    public string? FinalTranscriptionModel { get; set; }

    /// <summary>
    /// Modelo predeterminado de la transcripción en vivo (nombre de <c>ModelSize</c>: "ParakeetTdtV3",
    /// "Qwen3_06B"…). Null = automático, el más rápido instalado.
    /// </summary>
    public string? LiveTranscriptionModel { get; set; }

    /// <summary>Calidad de la transcripción final de versiones anteriores: "Fast" o "Maximum". Se lee si falta el modelo.</summary>
    public string? FinalTranscriptionQuality { get; set; }
    public string? SelectedLanguage { get; set; }
    public string? UiLanguage { get; set; }
    public bool IsDarkMode { get; set; } = false;

    /// <summary>"System" (por defecto), "Light" u "Dark".</summary>
    public string? ThemeMode { get; set; }

    // Preferencias de procesamiento (diarización por defecto al transcribir)
    public bool EnableDiarizationOnTranscription { get; set; } = true;

    // Configuración de Servidor Personalizado de IA (OpenAI-compatible)
    public string? CustomAiEndpoint { get; set; }

    /// <summary>
    /// Modelo del servidor personalizado que se usa por defecto (el elegido para actas). Antes de las listas
    /// de modelos era el único modelo; se sigue escribiendo para que versiones anteriores lo lean.
    /// </summary>
    public string? CustomAiModel { get; set; }

    /// <summary>Formato anterior: id del modelo elegido para actas ("custom_server" = servidor personalizado).</summary>
    public string? SelectedAiModelId { get; set; }

    public string? SelectedAiConfigProvider { get; set; } = "OpenRouter";

    // Modelos de IA para actas que el usuario añade, edita y elimina en Ajustes (null = aún no configurado)
    public List<string>? OpenRouterModels { get; set; }
    public List<string>? CustomAiModels { get; set; }

    // Selección en la pantalla de generar acta: servidor ("OpenRouter" o "CustomServer") y último modelo de cada uno
    public string? SelectedActaProvider { get; set; }
    public string? SelectedOpenRouterModel { get; set; }

    // Privacidad y grabación
    public bool ShowRecordingNotice { get; set; } = true;
    public bool HasSeenRecordingNotice { get; set; } = false;

    // Capturas periódicas de una ventana durante la grabación (desactivado por defecto)
    public bool ScreenCaptureEnabled { get; set; } = false;
    public int ScreenCaptureIntervalSeconds { get; set; } = 60;
    public double ScreenCaptureChangeThresholdPercent { get; set; } = 4.0;
    public double ScreenCaptureMarginLeftPercent { get; set; } = 5.0;
    public double ScreenCaptureMarginTopPercent { get; set; } = 12.0;
    public double ScreenCaptureMarginRightPercent { get; set; } = 20.0;
    public double ScreenCaptureMarginBottomPercent { get; set; } = 12.0;
    // Última ventana elegida (solo se recupera si coinciden exactamente proceso y título)
    public string? ScreenCaptureWindowProcessName { get; set; }
    public string? ScreenCaptureWindowTitle { get; set; }

    // Primer arranque - Asistente de descarga de modelos básicos
    public bool FirstRunModelsPromptCompleted { get; set; } = false;

    // Ubicación personalizada para el almacenamiento de modelos locales (null o vacío = ubicación predeterminada en AppData)
    public string? ModelsDirectory { get; set; }

    // Paneles de la página de reunión: ancho y estado colapsado
    public double ParticipantsPanelWidth { get; set; } = 260;
    public bool ParticipantsPanelCollapsed { get; set; } = false;
    public double SidePanelWidth { get; set; } = 380;
    public bool SidePanelCollapsed { get; set; } = false;

    /// <summary>
    /// Ruta predeterminada en %LOCALAPPDATA%\DictaMeeting\models
    /// </summary>
    public static string DefaultModelsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DictaMeeting", "models");

    /// <summary>
    /// Ruta efectiva resolviendo a la predeterminada si ModelsDirectory no está configurado.
    /// </summary>
    public string EffectiveModelsDirectory =>
        !string.IsNullOrWhiteSpace(ModelsDirectory) ? ModelsDirectory : DefaultModelsDirectory;

    /// <summary>
    /// Indica si el usuario ha configurado una ruta distinta a la predeterminada.
    /// </summary>
    public bool IsCustomModelsDirectory =>
        !string.IsNullOrWhiteSpace(ModelsDirectory) &&
        !string.Equals(
            Path.GetFullPath(ModelsDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(DefaultModelsDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
}
