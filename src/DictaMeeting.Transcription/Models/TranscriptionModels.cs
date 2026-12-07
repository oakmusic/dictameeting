namespace DictaMeeting.Transcription.Models;

public enum ModelSize
{
    Tiny,
    Base,
    Small,
    Medium,
    LargeV3Turbo,
    Qwen3_06B,
    Qwen3_17B,
    /// <summary>NVIDIA Parakeet TDT 0.6B v3 (25 idiomas europeos, transductor: no inventa texto en bucle).</summary>
    ParakeetTdtV3,
    /// <summary>Cohere Transcribe 03-2026 (2B, 14 idiomas, idioma fijado por el usuario).</summary>
    CohereTranscribe
}

public enum ModelEngineType
{
    Whisper,
    Qwen3,
    /// <summary>Transductor NeMo (Parakeet) ejecutado con sherpa-onnx.</summary>
    Parakeet,
    /// <summary>Cohere Transcribe ejecutado con sherpa-onnx.</summary>
    Cohere
}

public class ModelFileDownloadInfo
{
    public string RelativePath { get; set; } = string.Empty;
    public string PrimaryUrl { get; set; } = string.Empty;
    public string? FallbackUrl { get; set; }
    public long ExpectedSizeBytes { get; set; }
}

public class TranscriptionModelInfo
{
    public ModelSize Size { get; set; }
    public ModelEngineType Engine { get; set; } = ModelEngineType.Whisper;
    public string FamilyName { get; set; } = "Whisper (OpenAI)";
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public bool IsDownloaded { get; set; }
    public string DownloadUrl { get; set; } = string.Empty;
    public string LocalPath { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public IReadOnlyList<ModelFileDownloadInfo>? DownloadFiles { get; set; }

    public static bool IsQwenModel(ModelSize size) => size is ModelSize.Qwen3_06B or ModelSize.Qwen3_17B;

    /// <summary>Modelos que ejecuta <c>SherpaOfflineTranscriptionService</c> (Parakeet y Cohere Transcribe).</summary>
    public static bool IsSherpaOfflineModel(ModelSize size) => size is ModelSize.ParakeetTdtV3 or ModelSize.CohereTranscribe;

    public static bool IsWhisperModel(ModelSize size) => !IsQwenModel(size) && !IsSherpaOfflineModel(size);
}

public class HardwareCapabilities
{
    public int CpuLogicalCores { get; set; }
    public double TotalRamGb { get; set; }
    public bool HasDedicatedGpu { get; set; }
    public string GpuName { get; set; } = string.Empty;
    public double? VramGb { get; set; }
    public ModelSize RecommendedModel { get; set; }
    public ModelSize RecommendedLiveModel { get; set; }
    public ModelSize RecommendedFinalModel { get; set; }
}
