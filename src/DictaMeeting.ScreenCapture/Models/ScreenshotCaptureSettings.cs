namespace DictaMeeting.ScreenCapture.Models;

/// <summary>
/// Región de interés expresada como márgenes porcentuales que se IGNORAN en la comparación.
/// En videollamadas, las miniaturas de cámara (laterales, franja superior o inferior) y las barras
/// de controles cambian constantemente; excluirlas evita capturas falsas.
/// </summary>
public sealed record RegionOfInterest(double LeftPercent, double TopPercent, double RightPercent, double BottomPercent)
{
    /// <summary>Máximo por margen: garantiza que siempre quede al menos un 10 % central para comparar.</summary>
    public const double MaxMarginPercent = 45.0;

    /// <summary>
    /// Valores por defecto pensados para Teams, Zoom y Meet: la columna derecha suele alojar las
    /// miniaturas de participantes (20 %), y las franjas superior/inferior contienen la barra de
    /// controles, el reloj y la tira de vídeos (12 %). El lateral izquierdo apenas se usa (5 %).
    /// </summary>
    public static RegionOfInterest Default { get; } = new(5, 12, 20, 12);

    public static RegionOfInterest FullFrame { get; } = new(0, 0, 0, 0);

    public RegionOfInterest Normalize() => new(
        Clamp(LeftPercent), Clamp(TopPercent), Clamp(RightPercent), Clamp(BottomPercent));

    private static double Clamp(double v) =>
        double.IsNaN(v) ? 0 : Math.Clamp(v, 0, MaxMarginPercent);
}

/// <summary>
/// Parámetros de la captura periódica. Inmutable: el orquestador sustituye la referencia completa
/// cuando el usuario modifica un ajuste durante la grabación.
/// </summary>
public sealed record ScreenshotCaptureSettings
{
    public const int DefaultIntervalSeconds = 60;

    /// <summary>
    /// Umbral por defecto del 4 % de píxeles cambiados dentro de la región de interés.
    /// Justificación: el cursor se excluye de la captura; un cambio de diapositiva altera
    /// habitualmente entre un 15 % y un 60 % del área central, mientras que animaciones pequeñas,
    /// resaltados del orador o un indicador de carga quedan por debajo del 1-2 %. Al comparar
    /// siempre contra la última captura GUARDADA, varias viñetas que aparecen poco a poco acaban
    /// superando el 4 % y generan una captura nueva.
    /// </summary>
    public const double DefaultChangeThresholdPercent = 4.0;

    /// <summary>
    /// Diferencia mínima de luminancia (0-255) tras el desenfoque para considerar que un píxel ha cambiado.
    /// 24 (≈9 %) absorbe ruido y artefactos de compresión del vídeo de la videollamada.
    /// </summary>
    public const int DefaultPixelThreshold = 24;

    public static readonly IReadOnlyList<int> AllowedIntervalsSeconds = new[] { 30, 60, 120 };

    public int IntervalSeconds { get; init; } = DefaultIntervalSeconds;
    public double ChangeThresholdPercent { get; init; } = DefaultChangeThresholdPercent;
    public int PixelThreshold { get; init; } = DefaultPixelThreshold;
    public RegionOfInterest Region { get; init; } = RegionOfInterest.Default;

    public static ScreenshotCaptureSettings Default { get; } = new();

    public TimeSpan Interval => TimeSpan.FromSeconds(Math.Clamp(IntervalSeconds, 5, 3600));
}
