using DictaMeeting.Transcription.Models;

namespace DictaMeeting.Transcription.Services;

/// <summary>
/// Archivos que necesita cada modelo sherpa-onnx «offline» (Parakeet y Cohere Transcribe) y dónde se
/// descargan. Los archivos son los del paquete oficial de sherpa-onnx (GitHub, release «asr-models»).
/// Los tamaños mínimos son algo inferiores a los reales para tolerar variaciones de compresión y bastan
/// para detectar descargas cortadas.
/// </summary>
public static class SherpaOfflineModelLayout
{
    public sealed record RequiredFile(string RelativePath, long MinimumSizeBytes);

    public sealed record Layout(
        ModelSize Model,
        string FolderName,
        string ArchiveFolderName,
        string DownloadUrl,
        long ArchiveSizeBytes,
        long InstalledSizeBytes,
        IReadOnlyList<RequiredFile> Files);

    public static readonly Layout Parakeet = new(
        ModelSize.ParakeetTdtV3,
        FolderName: "parakeet-tdt-0.6b-v3-int8",
        ArchiveFolderName: "sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8",
        DownloadUrl: "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2",
        ArchiveSizeBytes: 487_211_443,
        InstalledSizeBytes: 671_000_000,
        Files: new[]
        {
            new RequiredFile("encoder.int8.onnx", 600_000_000),
            new RequiredFile("decoder.int8.onnx", 10_000_000),
            new RequiredFile("joiner.int8.onnx", 5_000_000),
            new RequiredFile("tokens.txt", 50_000)
        });

    public static readonly Layout Cohere = new(
        ModelSize.CohereTranscribe,
        FolderName: "cohere-transcribe-int8",
        ArchiveFolderName: "sherpa-onnx-cohere-transcribe-14-lang-int8-2026-04-01",
        DownloadUrl: "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-cohere-transcribe-14-lang-int8-2026-04-01.tar.bz2",
        ArchiveSizeBytes: 1_699_791_751,
        InstalledSizeBytes: 2_850_000_000,
        Files: new[]
        {
            // El codificador guarda los pesos en un archivo externo que debe estar junto al .onnx
            new RequiredFile("encoder.int8.onnx", 1_000_000),
            new RequiredFile("encoder.int8.onnx.data", 2_400_000_000),
            new RequiredFile("decoder.int8.onnx", 140_000_000),
            new RequiredFile("tokens.txt", 100_000)
        });

    public static Layout? For(ModelSize model) => model switch
    {
        ModelSize.ParakeetTdtV3 => Parakeet,
        ModelSize.CohereTranscribe => Cohere,
        _ => null
    };

    /// <summary>Comprueba que la carpeta contiene todos los archivos del modelo con un tamaño plausible.</summary>
    public static bool IsDirectoryValid(string path, ModelSize model)
    {
        var layout = For(model);
        if (layout == null || string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        foreach (var file in layout.Files)
        {
            var filePath = Path.Combine(path, file.RelativePath);
            if (!File.Exists(filePath) || new FileInfo(filePath).Length < file.MinimumSizeBytes)
            {
                return false;
            }
        }

        return true;
    }
}
