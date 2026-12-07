using DictaMeeting.Meetings.Enums;
using DictaMeeting.Meetings.Models;
using DictaMeeting.Transcription.Interfaces;
using DictaMeeting.Transcription.Models;
using Microsoft.Extensions.Logging;

namespace DictaMeeting.Transcription.Services;

/// <summary>
/// Despachador unificado que enruta de forma transparente las peticiones de transcripción
/// hacia el motor correspondiente (Whisper o Qwen3-ASR) según el modelo configurado.
/// </summary>
public class CompositeTranscriptionService : ITranscriptionService
{
    private readonly WhisperTranscriptionService _whisperService;
    private readonly SherpaQwenTranscriptionService _qwenService;
    private readonly SherpaOfflineTranscriptionService? _offlineService;
    private readonly ILogger<CompositeTranscriptionService>? _logger;

    private ModelSize _currentModel = ModelSize.Qwen3_06B;
    private LanguageMode _currentLanguage = LanguageMode.Auto;
    private bool _disposed;

    public bool IsInitialized => EngineFor(_currentModel).IsInitialized;

    public ModelSize CurrentModel => _currentModel;

    public LanguageMode CurrentLanguage
    {
        get => _currentLanguage;
        set
        {
            _currentLanguage = value;
            _whisperService.CurrentLanguage = value;
            _qwenService.CurrentLanguage = value;
            if (_offlineService != null) _offlineService.CurrentLanguage = value;
        }
    }

    public CompositeTranscriptionService(
        WhisperTranscriptionService whisperService,
        SherpaQwenTranscriptionService qwenService,
        ILogger<CompositeTranscriptionService>? logger = null,
        SherpaOfflineTranscriptionService? offlineService = null)
    {
        _whisperService = whisperService;
        _qwenService = qwenService;
        _offlineService = offlineService;
        _logger = logger;
    }

    /// <summary>Motor que ejecuta cada modelo: Qwen3, Parakeet/Cohere (sherpa-onnx) o Whisper.</summary>
    private ITranscriptionService EngineFor(ModelSize modelSize)
    {
        if (TranscriptionModelInfo.IsQwenModel(modelSize)) return _qwenService;
        if (TranscriptionModelInfo.IsSherpaOfflineModel(modelSize))
        {
            return _offlineService ?? throw new NotSupportedException($"El motor para {modelSize} no está disponible.");
        }

        return _whisperService;
    }

    public async Task InitializeAsync(ModelSize modelSize, CancellationToken cancellationToken = default)
    {
        _currentModel = modelSize;
        var engine = EngineFor(modelSize);
        _logger?.LogInformation("Enrutando inicialización al motor {Engine} para el modelo {Model}.", engine.GetType().Name, modelSize);
        engine.CurrentLanguage = _currentLanguage;
        await engine.InitializeAsync(modelSize, cancellationToken);
    }

    public Task<IReadOnlyList<TranscriptSegment>> TranscribeAudioFileAsync(
        string audioFilePath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return TranscribeAudioFileAsync(audioFilePath, _currentModel, _currentLanguage, progress, cancellationToken);
    }

    public async Task<IReadOnlyList<TranscriptSegment>> TranscribeAudioFileAsync(
        string audioFilePath,
        ModelSize modelSize,
        LanguageMode language,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var engine = EngineFor(modelSize);
        _logger?.LogInformation("Transcribiendo archivo con {Engine} ({Model}, {Lang}).", engine.GetType().Name, modelSize, language);
        var raw = await engine.TranscribeAudioFileAsync(audioFilePath, modelSize, language, progress, cancellationToken);

        return Sanitize(raw, language, modelSize);
    }

    /// <summary>Última barrera común a todos los motores: alfabetos ajenos al idioma y bucles de repetición.</summary>
    private IReadOnlyList<TranscriptSegment> Sanitize(IReadOnlyList<TranscriptSegment> raw, LanguageMode language, ModelSize modelSize)
    {
        var originalTexts = raw.Select(s => s.Text).ToList();
        var cleaned = AsrOutputSanitizer.CleanSegments(raw, language);

        int changed = 0;
        for (int i = 0; i < raw.Count; i++)
        {
            if (!string.Equals(raw[i].Text, originalTexts[i], StringComparison.Ordinal)) changed++;
        }

        int removed = raw.Count - cleaned.Count;
        if (changed > 0 || removed > 0)
        {
            _logger?.LogInformation(
                "Limpieza de la salida de {Model}: {Changed} segmento(s) corregido(s) y {Removed} descartado(s) por alfabeto ajeno al idioma o bucle de repetición.",
                modelSize, changed, removed);
        }

        return cleaned;
    }

    public async Task<TranscriptSegment?> TranscribeAudioChunkAsync(
        byte[] pcmAudioData,
        TimeSpan offset,
        CancellationToken cancellationToken = default)
    {
        var segment = await EngineFor(_currentModel).TranscribeAudioChunkAsync(pcmAudioData, offset, cancellationToken);

        if (segment == null)
        {
            return null;
        }

        segment.Text = AsrOutputSanitizer.CleanText(segment.Text, _currentLanguage);
        return string.IsNullOrWhiteSpace(segment.Text) || !segment.Text.Any(char.IsLetterOrDigit) ? null : segment;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _whisperService.Dispose();
        _qwenService.Dispose();
        _offlineService?.Dispose();
    }
}
