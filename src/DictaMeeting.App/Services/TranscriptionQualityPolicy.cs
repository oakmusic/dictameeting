using DictaMeeting.Transcription.Models;

namespace DictaMeeting.App.Services;

/// <summary>Calidad de la transcripción final que ve el usuario (en vez de nombres de modelo).</summary>
public enum TranscriptionQuality
{
    /// <summary>Qwen3-ASR 0.6B.</summary>
    Fast,
    /// <summary>Qwen3-ASR 1.7B.</summary>
    Maximum
}

/// <summary>Cómo se ha llegado al modelo que se usará.</summary>
public enum ModelResolutionKind
{
    /// <summary>El modelo pedido está instalado.</summary>
    Chosen,
    /// <summary>No estaba; se usa el recomendado para el equipo.</summary>
    Recommended,
    /// <summary>No estaba ni el recomendado; se usa el mejor instalado (hay que avisar).</summary>
    BestInstalled,
    /// <summary>No hay ningún modelo instalado: hay que ofrecer la descarga.</summary>
    None
}

public sealed record ModelResolution(ModelSize? Model, ModelResolutionKind Kind)
{
    public bool IsFallback => Kind is ModelResolutionKind.Recommended or ModelResolutionKind.BestInstalled;
    public bool HasModel => Model.HasValue;
}

/// <summary>
/// La regla única de modelos (Fase 2 · §5): el usuario elige el modelo en vivo (uno ligero) y el modelo
/// final (los dos Qwen3 se presentan como «Máxima calidad» y «Rápida»; los demás descargados también se
/// pueden elegir); grabar, importar y reprocesar resuelven el modelo real con las mismas funciones.
/// </summary>
public static class TranscriptionQualityPolicy
{
    /// <summary>Modelo en vivo mientras el usuario no elija otro en Ajustes.</summary>
    public const ModelSize DefaultLiveModel = ModelSize.ParakeetTdtV3;

    /// <summary>Modelo final mientras el usuario no elija otro en Ajustes.</summary>
    public const ModelSize DefaultFinalModel = ModelSize.Qwen3_17B;

    // De mejor a peor calidad, para elegir «el mejor instalado»
    private static readonly ModelSize[] ByQuality =
    {
        ModelSize.CohereTranscribe, ModelSize.Qwen3_17B, ModelSize.LargeV3Turbo, ModelSize.ParakeetTdtV3,
        ModelSize.Qwen3_06B, ModelSize.Medium, ModelSize.Small, ModelSize.Base, ModelSize.Tiny
    };

    // El modelo en vivo es siempre el más rápido que esté instalado. Parakeet va primero: es el más rápido
    // en CPU y, al ser un transductor, no inventa texto en bucle. Cohere Transcribe es demasiado pesado
    // para el directo y va el último.
    private static readonly ModelSize[] ByLiveSpeed =
    {
        ModelSize.ParakeetTdtV3, ModelSize.Qwen3_06B, ModelSize.Tiny, ModelSize.Base, ModelSize.Small,
        ModelSize.Medium, ModelSize.LargeV3Turbo, ModelSize.Qwen3_17B, ModelSize.CohereTranscribe
    };

    public static ModelSize ModelFor(TranscriptionQuality quality) =>
        quality == TranscriptionQuality.Maximum ? ModelSize.Qwen3_17B : ModelSize.Qwen3_06B;

    /// <summary>
    /// Modelos que se ofrecen para la transcripción final, de mejor a peor: los dos Qwen3 siempre (son las
    /// opciones principales y, si faltan, se ofrece descargarlos) y además cualquier Whisper descargado.
    /// El modelo elegido se incluye aunque ya no esté instalado, para que la selección no desaparezca.
    /// </summary>
    public static IReadOnlyList<ModelSize> SelectableFinalModels(IReadOnlySet<ModelSize> installed, ModelSize? selected = null)
    {
        var list = new List<ModelSize>();
        foreach (var candidate in ByQuality)
        {
            if (TranscriptionModelInfo.IsQwenModel(candidate) || installed.Contains(candidate) || candidate == selected)
            {
                list.Add(candidate);
            }
        }

        return list;
    }

    /// <summary>
    /// Lee el modelo final guardado: un nombre de modelo («Qwen3_17B», «LargeV3Turbo»…) o, en ajustes
    /// antiguos, una calidad («Maximum» / «Fast»).
    /// </summary>
    public static ModelSize? ParseSavedFinalModel(string? savedModel, string? legacyQuality)
    {
        if (!string.IsNullOrWhiteSpace(savedModel)
            && Enum.TryParse<ModelSize>(savedModel, ignoreCase: true, out var model)
            && Enum.IsDefined(model))
        {
            return model;
        }

        if (!string.IsNullOrWhiteSpace(legacyQuality)
            && Enum.TryParse<TranscriptionQuality>(legacyQuality, ignoreCase: true, out var quality)
            && Enum.IsDefined(quality))
        {
            return ModelFor(quality);
        }

        return null;
    }

    /// <summary>Calidad que representa un modelo (los Whisper se agrupan según su tamaño).</summary>
    public static TranscriptionQuality QualityOf(ModelSize model) => model switch
    {
        ModelSize.CohereTranscribe or ModelSize.Qwen3_17B or ModelSize.LargeV3Turbo or ModelSize.Medium => TranscriptionQuality.Maximum,
        _ => TranscriptionQuality.Fast
    };

    /// <summary>Calidad por defecto cuando el usuario aún no ha elegido: la que recomienda el equipo.</summary>
    public static TranscriptionQuality DefaultQuality(ModelSize recommendedFinal) => QualityOf(recommendedFinal);

    /// <summary>
    /// 1) el modelo elegido, si está instalado; 2) si no, el recomendado, si está instalado;
    /// 3) si no, el mejor instalado; 4) si no hay ninguno, <see cref="ModelResolutionKind.None"/>.
    /// </summary>
    public static ModelResolution ResolveFinal(ModelSize chosen, ModelSize recommended, IReadOnlySet<ModelSize> installed)
    {
        if (installed.Contains(chosen)) return new ModelResolution(chosen, ModelResolutionKind.Chosen);
        if (installed.Contains(recommended)) return new ModelResolution(recommended, ModelResolutionKind.Recommended);

        foreach (var candidate in ByQuality)
        {
            if (installed.Contains(candidate)) return new ModelResolution(candidate, ModelResolutionKind.BestInstalled);
        }

        return new ModelResolution(null, ModelResolutionKind.None);
    }

    /// <summary>Modelo de transcripción en vivo automático: el más rápido de los instalados; null si no hay ninguno.</summary>
    public static ModelSize? ResolveLive(IReadOnlySet<ModelSize> installed)
    {
        foreach (var candidate in ByLiveSpeed)
        {
            if (installed.Contains(candidate)) return candidate;
        }
        return null;
    }

    // Modelos que se pueden elegir para el directo: solo los ligeros, que siguen el ritmo de la reunión en CPU
    private static readonly ModelSize[] LiveCapable =
    {
        ModelSize.ParakeetTdtV3, ModelSize.Qwen3_06B, ModelSize.Tiny, ModelSize.Base, ModelSize.Small
    };

    /// <summary>¿Es un modelo lo bastante ligero para la transcripción en vivo?</summary>
    public static bool IsLiveCapable(ModelSize model) => Array.IndexOf(LiveCapable, model) >= 0;

    /// <summary>
    /// Modelos que se ofrecen para la transcripción en vivo, del más rápido al más lento: Parakeet y
    /// Qwen3 0.6B siempre (son los recomendados y, si faltan, se ofrece descargarlos) y además cualquier
    /// Whisper ligero descargado. El modelo elegido se incluye aunque ya no esté instalado.
    /// </summary>
    public static IReadOnlyList<ModelSize> SelectableLiveModels(IReadOnlySet<ModelSize> installed, ModelSize? selected = null)
    {
        var list = new List<ModelSize>();
        foreach (var candidate in LiveCapable)
        {
            if (candidate is ModelSize.ParakeetTdtV3 or ModelSize.Qwen3_06B
                || installed.Contains(candidate) || candidate == selected)
            {
                list.Add(candidate);
            }
        }

        if (selected is { } chosen && !list.Contains(chosen))
        {
            list.Add(chosen);
        }

        return list;
    }

    /// <summary>
    /// Modelo en vivo de una reunión: 1) el elegido, si está instalado; 2) si no, el más rápido instalado
    /// (hay que avisar); 3) si no hay ninguno, <see cref="ModelResolutionKind.None"/>.
    /// </summary>
    public static ModelResolution ResolveLiveChoice(ModelSize chosen, IReadOnlySet<ModelSize> installed)
    {
        if (installed.Contains(chosen)) return new ModelResolution(chosen, ModelResolutionKind.Chosen);
        return ResolveLive(installed) is { } fastest
            ? new ModelResolution(fastest, ModelResolutionKind.BestInstalled)
            : new ModelResolution(null, ModelResolutionKind.None);
    }

    /// <summary>Lee el modelo en vivo guardado en Ajustes (nombre de <see cref="ModelSize"/>); null = automático.</summary>
    public static ModelSize? ParseSavedLiveModel(string? savedModel) =>
        !string.IsNullOrWhiteSpace(savedModel)
        && Enum.TryParse<ModelSize>(savedModel, ignoreCase: true, out var model)
        && Enum.IsDefined(model)
            ? model
            : null;

    /// <summary>Precisión orientativa de cada modelo, de 1 a 5, para el selector.</summary>
    public static int AccuracyLevel(ModelSize model) => model switch
    {
        ModelSize.CohereTranscribe or ModelSize.Qwen3_17B => 5,
        ModelSize.LargeV3Turbo or ModelSize.ParakeetTdtV3 or ModelSize.Medium => 4,
        ModelSize.Qwen3_06B or ModelSize.Small => 3,
        ModelSize.Base => 2,
        _ => 1
    };

    /// <summary>Velocidad orientativa de cada modelo, de 1 a 5, según los minutos por hora de audio.</summary>
    public static int SpeedLevel(ModelSize model) => MinutesPerAudioHour(model) switch
    {
        <= 2 => 5,
        <= 4 => 4,
        <= 6 => 3,
        <= 10 => 2,
        _ => 1
    };

    /// <summary>
    /// Minutos de proceso por hora de audio. Con una medida real del equipo (factor = segundos de proceso
    /// por segundo de audio) se usa esa; si no, una estimación por modelo.
    /// </summary>
    public static double MinutesPerAudioHour(ModelSize model, double? measuredRealtimeFactor = null)
    {
        if (measuredRealtimeFactor is > 0)
        {
            return Math.Round(measuredRealtimeFactor.Value * 60.0, 1);
        }

        return model switch
        {
            ModelSize.CohereTranscribe => 12,
            ModelSize.Qwen3_17B => 9,
            ModelSize.LargeV3Turbo => 12,
            ModelSize.ParakeetTdtV3 => 2,
            ModelSize.Medium => 14,
            ModelSize.Qwen3_06B => 4,
            ModelSize.Small => 6,
            ModelSize.Base => 3,
            _ => 2
        };
    }

    /// <summary>Tiempo estimado para un audio concreto.</summary>
    public static TimeSpan EstimateProcessing(ModelSize model, TimeSpan audioDuration, double? measuredRealtimeFactor = null) =>
        TimeSpan.FromMinutes(MinutesPerAudioHour(model, measuredRealtimeFactor) * audioDuration.TotalHours);
}
