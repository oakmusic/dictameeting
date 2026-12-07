using DictaMeeting.App.Services;
using DictaMeeting.Meetings.Enums;
using DictaMeeting.Transcription.Models;
using DictaMeeting.Transcription.Services;
using Xunit;
using Xunit.Abstractions;

namespace DictaMeeting.Tests;

/// <summary>Modelos Parakeet TDT v3 y Cohere Transcribe (sherpa-onnx): catálogo, detección, motor y reglas.</summary>
public class ParakeetAndCohereModelTests : IDisposable
{
    private readonly string _modelsFolder;
    private readonly ITestOutputHelper _output;

    public ParakeetAndCohereModelTests(ITestOutputHelper output)
    {
        _output = output;
        _modelsFolder = Path.Combine(Path.GetTempPath(), "DictaMeeting_SherpaOfflineTest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_modelsFolder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_modelsFolder, true); } catch { }
    }

    /// <summary>Crea los archivos del modelo con el tamaño justo (SetLength no escribe los bytes).</summary>
    private static void CreateModelFolder(string path, SherpaOfflineModelLayout.Layout layout, bool skipLast = false)
    {
        Directory.CreateDirectory(path);
        var files = skipLast ? layout.Files.Take(layout.Files.Count - 1) : layout.Files;
        foreach (var file in files)
        {
            using var stream = File.Create(Path.Combine(path, file.RelativePath));
            stream.SetLength(file.MinimumSizeBytes);
        }
    }

    [Fact]
    public void Catalog_OffersBothModelsAsDownloadableArchives()
    {
        var models = new ModelManager(_modelsFolder).GetAvailableModels();

        var parakeet = Assert.Single(models, m => m.Size == ModelSize.ParakeetTdtV3);
        Assert.Equal(ModelEngineType.Parakeet, parakeet.Engine);
        Assert.True(parakeet.IsDirectory);
        Assert.False(parakeet.IsDownloaded);
        Assert.EndsWith(".tar.bz2", parakeet.DownloadUrl);

        var cohere = Assert.Single(models, m => m.Size == ModelSize.CohereTranscribe);
        Assert.Equal(ModelEngineType.Cohere, cohere.Engine);
        Assert.True(cohere.IsDirectory);
        Assert.EndsWith(".tar.bz2", cohere.DownloadUrl);
    }

    [Fact]
    public void ParakeetFolder_IsRecognizedWhenComplete()
    {
        var layout = SherpaOfflineModelLayout.Parakeet;
        CreateModelFolder(Path.Combine(_modelsFolder, layout.FolderName), layout);

        var manager = new ModelManager(_modelsFolder);

        Assert.True(manager.IsModelDownloaded(ModelSize.ParakeetTdtV3));
        Assert.Equal(Path.Combine(_modelsFolder, layout.FolderName), manager.GetModelPath(ModelSize.ParakeetTdtV3));
    }

    [Fact]
    public void ParakeetFolderAsExtractedFromTheOfficialArchive_IsAlsoRecognized()
    {
        var layout = SherpaOfflineModelLayout.Parakeet;
        CreateModelFolder(Path.Combine(_modelsFolder, layout.ArchiveFolderName), layout);

        Assert.True(new ModelManager(_modelsFolder).IsModelDownloaded(ModelSize.ParakeetTdtV3));
    }

    [Fact]
    public void IncompleteParakeetFolder_IsNotInstalledButIncomplete()
    {
        var layout = SherpaOfflineModelLayout.Parakeet;
        CreateModelFolder(Path.Combine(_modelsFolder, layout.FolderName), layout, skipLast: true);

        var manager = new ModelManager(_modelsFolder);

        Assert.False(manager.IsModelDownloaded(ModelSize.ParakeetTdtV3));
        Assert.True(manager.IsModelIncomplete(ModelSize.ParakeetTdtV3));
    }

    [Fact]
    public void CohereWithoutItsExternalEncoderWeights_IsNotValid()
    {
        var layout = SherpaOfflineModelLayout.Cohere;
        var path = Path.Combine(_modelsFolder, layout.FolderName);
        Directory.CreateDirectory(path);
        foreach (var file in layout.Files.Where(f => !f.RelativePath.EndsWith(".data", StringComparison.Ordinal)))
        {
            using var stream = File.Create(Path.Combine(path, file.RelativePath));
            stream.SetLength(file.MinimumSizeBytes);
        }

        Assert.False(SherpaOfflineModelLayout.IsDirectoryValid(path, ModelSize.CohereTranscribe));
    }

    [Fact]
    public void StorageScan_ListsTheNewModelFolders()
    {
        var layout = SherpaOfflineModelLayout.Parakeet;
        CreateModelFolder(Path.Combine(_modelsFolder, layout.FolderName), layout);

        var items = ModelStorageManager.ScanModels(_modelsFolder);

        var item = Assert.Single(items, i => i.RelativePath == layout.FolderName);
        Assert.True(item.IsValid);
        Assert.True(item.IsDirectory);
    }

    [Theory]
    [InlineData(LanguageMode.Spanish, "es")]
    [InlineData(LanguageMode.English, "en")]
    [InlineData(LanguageMode.Auto, "es")]
    public void Cohere_AlwaysGetsAnExplicitLanguage(LanguageMode mode, string expected)
    {
        Assert.Equal(expected, SherpaOfflineTranscriptionService.GetCohereLanguageCode(mode));
    }

    [Fact]
    public void LongRegions_AreSplitIntoChunksOfAtMost25Seconds()
    {
        var samples = new float[16000 * 60]; // 60 s

        var chunks = SherpaOfflineTranscriptionService.SplitIntoChunks(samples).ToList();

        Assert.Equal(3, chunks.Count);
        Assert.All(chunks, c => Assert.True(c.Samples.Length <= 16000 * 25));
        Assert.Equal(TimeSpan.FromSeconds(25), chunks[1].Offset);
        Assert.Equal(samples.Length, chunks.Sum(c => c.Samples.Length));
    }

    [Fact]
    public void TinyTail_IsMergedIntoThePreviousChunk()
    {
        var samples = new float[16000 * 25 + 4000]; // 25,25 s

        var chunks = SherpaOfflineTranscriptionService.SplitIntoChunks(samples).ToList();

        Assert.Single(chunks);
        Assert.Equal(samples.Length, chunks[0].Samples.Length);
    }

    [Fact]
    public void ShortRegion_IsDecodedInOnePiece()
    {
        var samples = new float[16000 * 8];

        var chunk = Assert.Single(SherpaOfflineTranscriptionService.SplitIntoChunks(samples));
        Assert.Same(samples, chunk.Samples);
    }

    [Fact]
    public void Policy_ParakeetIsTheLiveModelWhenInstalled_AndCohereTheBestFinal()
    {
        var installed = new HashSet<ModelSize> { ModelSize.Qwen3_06B, ModelSize.Qwen3_17B, ModelSize.ParakeetTdtV3, ModelSize.CohereTranscribe };

        Assert.Equal(ModelSize.ParakeetTdtV3, TranscriptionQualityPolicy.ResolveLive(installed));

        var fallback = TranscriptionQualityPolicy.ResolveFinal(ModelSize.LargeV3Turbo, ModelSize.Medium, installed);
        Assert.Equal(ModelSize.CohereTranscribe, fallback.Model);

        Assert.Equal(TranscriptionQuality.Maximum, TranscriptionQualityPolicy.QualityOf(ModelSize.CohereTranscribe));
        Assert.Equal(TranscriptionQuality.Fast, TranscriptionQualityPolicy.QualityOf(ModelSize.ParakeetTdtV3));
    }

    [Fact]
    public void Policy_NewModelsAreSelectableOnlyOnceDownloaded()
    {
        var withoutThem = TranscriptionQualityPolicy.SelectableFinalModels(new HashSet<ModelSize> { ModelSize.Qwen3_06B });
        Assert.DoesNotContain(ModelSize.ParakeetTdtV3, withoutThem);
        Assert.DoesNotContain(ModelSize.CohereTranscribe, withoutThem);

        var withThem = TranscriptionQualityPolicy.SelectableFinalModels(
            new HashSet<ModelSize> { ModelSize.ParakeetTdtV3, ModelSize.CohereTranscribe });
        Assert.Equal(
            new[] { ModelSize.CohereTranscribe, ModelSize.Qwen3_17B, ModelSize.ParakeetTdtV3, ModelSize.Qwen3_06B },
            withThem);
    }

    [Fact]
    public async Task Composite_RoutesTheNewModelsToTheSherpaOfflineEngine()
    {
        var manager = new ModelManager(_modelsFolder);
        using var whisper = new WhisperTranscriptionService(manager, vad: new MockVoiceActivityDetector());
        using var qwen = new SherpaQwenTranscriptionService(manager);
        using var offline = new SherpaOfflineTranscriptionService(manager);
        using var composite = new CompositeTranscriptionService(whisper, qwen, offlineService: offline);

        // Sin el modelo instalado, el error debe venir del motor sherpa-onnx offline y no de Whisper
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => composite.InitializeAsync(ModelSize.ParakeetTdtV3));
        Assert.Contains("Ajustes › Transcripción", ex.Message);
    }

    /// <summary>
    /// Prueba real opcional: con DICTAMEETING_MODELS_DIRECTORY (carpeta de modelos con Parakeet y/o Cohere
    /// descargados) y DICTAMEETING_SHERPA_AUDIO (un audio con voz en español) transcribe con cada modelo
    /// instalado. Sin esas variables no hace nada.
    /// </summary>
    [Theory]
    [InlineData(ModelSize.ParakeetTdtV3)]
    [InlineData(ModelSize.CohereTranscribe)]
    public async Task RealAudio_IsTranscribed_WhenModelAndAudioAreConfigured(ModelSize model)
    {
        var modelsDirectory = Environment.GetEnvironmentVariable("DICTAMEETING_MODELS_DIRECTORY");
        var audioPath = Environment.GetEnvironmentVariable("DICTAMEETING_SHERPA_AUDIO");
        if (string.IsNullOrWhiteSpace(modelsDirectory) || string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath))
        {
            _output.WriteLine("Omitida: define DICTAMEETING_MODELS_DIRECTORY y DICTAMEETING_SHERPA_AUDIO para ejecutarla.");
            return;
        }

        var manager = new ModelManager(modelsDirectory);
        if (!manager.IsModelDownloaded(model))
        {
            _output.WriteLine($"Omitida: {model} no está instalado en {modelsDirectory}.");
            return;
        }

        using var vad = new SileroVoiceActivityDetector();
        using var engine = new SherpaOfflineTranscriptionService(manager, vad);
        var started = DateTime.UtcNow;
        var segments = await engine.TranscribeAudioFileAsync(audioPath, model, LanguageMode.Spanish);
        var elapsed = DateTime.UtcNow - started;

        foreach (var segment in segments)
        {
            _output.WriteLine($"{segment.FormattedStartTime} {segment.Text}");
        }
        _output.WriteLine($"{model}: {segments.Count} segmentos en {elapsed.TotalSeconds:F1} s");

        Assert.NotEmpty(segments);
        Assert.All(segments, s => Assert.False(string.IsNullOrWhiteSpace(s.Text)));
    }
}
