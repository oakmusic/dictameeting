using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DictaMeeting.Meetings.Enums;
using DictaMeeting.Meetings.Models;
using DictaMeeting.Meetings.Vocabulary;
using DictaMeeting.Transcription.Interfaces;
using DictaMeeting.Transcription.Models;
using Microsoft.Extensions.Logging;
using NAudio.Wave;
using Whisper.net;

namespace DictaMeeting.Transcription.Services;

public class WhisperTranscriptionService : ITranscriptionService
{
    private readonly IModelManager _modelManager;
    private readonly IVocabularyService? _vocabularyService;
    private readonly ILogger<WhisperTranscriptionService>? _logger;
    private readonly IVoiceActivityDetector _vad;
    private readonly bool _ownsVad;
    private readonly object _factoryLock = new();
    private const float NoSpeechThreshold = 0.6f;
    internal const float WhisperTemperatureIncrement = 0.2f;
    internal const float WhisperEntropyThreshold = 2.4f;
    internal const float WhisperLogProbThreshold = -1.0f;
    private static readonly HashSet<string> SoundEventAnnotations = new(StringComparer.OrdinalIgnoreCase)
    {
        "[music]", "[música]", "[silence]", "[silencio]", "[applause]", "[aplausos]",
        "[laughter]", "[risas]", "[noise]", "[ruido]"
    };

    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;
    private ModelSize _currentModel = ModelSize.Base;
    private LanguageMode _currentLanguage = LanguageMode.Auto;
    private int _activeOperations;
    private bool _isInitialized;
    private bool _disposed;

    public bool IsInitialized
    {
        get
        {
            lock (_factoryLock)
            {
                return _isInitialized;
            }
        }
    }

    public ModelSize CurrentModel => _currentModel;

    public LanguageMode CurrentLanguage
    {
        get => _currentLanguage;
        set
        {
            lock (_factoryLock)
            {
                if (_currentLanguage != value)
                {
                    _currentLanguage = value;
                    if (_isInitialized && _factory != null)
                    {
                        RebuildProcessor();
                    }
                }
            }
        }
    }

    public WhisperTranscriptionService(
        IModelManager modelManager,
        IVocabularyService? vocabularyService = null,
        ILogger<WhisperTranscriptionService>? logger = null,
        IVoiceActivityDetector? vad = null)
    {
        _modelManager = modelManager;
        _vocabularyService = vocabularyService;
        _logger = logger;
        _vad = vad ?? new SileroVoiceActivityDetector();
        _ownsVad = vad == null;

        if (_vocabularyService != null)
        {
            _vocabularyService.VocabularyChanged += OnVocabularyChanged;
        }
    }

    private void OnVocabularyChanged(object? sender, EventArgs e)
    {
        lock (_factoryLock)
        {
            if (_isInitialized && _factory != null)
            {
                RebuildProcessor();
            }
        }
    }

    public async Task InitializeAsync(ModelSize modelSize, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!_modelManager.IsModelDownloaded(modelSize))
            {
                throw new InvalidOperationException($"El modelo Whisper '{modelSize}' no está instalado. Debe descargarse manualmente antes de inicializar la transcripción.");
            }

            var modelPath = _modelManager.GetModelPath(modelSize);

            lock (_factoryLock)
            {
                _currentModel = modelSize;
                DisposeProcessorInternal();

                _factory = WhisperFactory.FromPath(modelPath);
                RebuildProcessor();
                _isInitialized = true;
            }

            _logger?.LogInformation("Motor Whisper inicializado con modelo {Model} e idioma {Language}.", modelSize, _currentLanguage);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al inicializar el motor Whisper con el modelo {Model}.", modelSize);
            throw;
        }
    }

    /// <summary>
    /// Descarga el modelo Whisper de memoria si no hay operaciones de inferencia activas.
    /// </summary>
    public void UnloadModel()
    {
        lock (_factoryLock)
        {
            if (_activeOperations > 0)
            {
                _logger?.LogDebug("No se puede descargar el modelo Whisper: hay {Count} operación(es) activa(s).", _activeOperations);
                return;
            }

            if (_factory != null)
            {
                _logger?.LogInformation("Descargando modelo Whisper de memoria para liberar recursos.");
                DisposeProcessorInternal();
            }
        }
    }

    private void RebuildProcessor()
    {
        if (_factory == null) return;

        _processor?.Dispose();
        _processor = CreateProcessor(_factory, _currentLanguage, attachSegmentHandler: true);
    }

    private WhisperProcessor CreateProcessor(WhisperFactory factory, LanguageMode language, bool attachSegmentHandler)
    {
        int optimalThreads = Math.Max(1, Math.Min(Environment.ProcessorCount - 2, 8));
        // Decodificación voraz (temperatura 0) con reintento a más temperatura solo cuando la ventana sale mal.
        // Sin ese reintento (antes TemperatureInc = 0) Whisper no tiene forma de salir de un bucle: repetía la
        // misma palabra o frase 10-20 veces. El umbral de entropía detecta la repetición (texto muy poco
        // variado) y el de log-probabilidad la decodificación de baja confianza; son los valores de referencia
        // de Whisper. Solo cuestan tiempo en las ventanas que fallan.
        var builder = factory.CreateBuilder()
            .WithThreads(optimalThreads)
            .WithTemperature(0f)
            .WithTemperatureInc(WhisperTemperatureIncrement)
            .WithEntropyThreshold(WhisperEntropyThreshold)
            .WithLogProbThreshold(WhisperLogProbThreshold)
            .WithNoSpeechThreshold(NoSpeechThreshold)
            .WithCarryInitialPrompt(false);

        switch (language)
        {
            case LanguageMode.Spanish:
                builder.WithLanguage("es");
                break;
            case LanguageMode.English:
                builder.WithLanguage("en");
                break;
            default:
                builder.WithLanguage("auto");
                break;
        }

        string glossary = _vocabularyService?.FormatWhisperGlossaryPrompt() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(glossary))
        {
            builder.WithPrompt(glossary);
        }

        if (attachSegmentHandler)
        {
            builder.WithSegmentEventHandler(OnSegmentProcessed);
        }

        return builder.Build();
    }

    private static bool IsSoundEventAnnotation(string text) =>
        SoundEventAnnotations.Contains(text.Trim());

    private void OnSegmentProcessed(SegmentData segmentData)
    {
        // Segmento recibido durante el procesamiento continuo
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
        if (!File.Exists(audioFilePath))
        {
            return Array.Empty<TranscriptSegment>();
        }

        if (!_modelManager.IsModelDownloaded(modelSize))
        {
            throw new InvalidOperationException($"El modelo Whisper '{modelSize}' no está instalado. Debe descargarse manualmente antes de transcribir.");
        }

        var modelPath = _modelManager.GetModelPath(modelSize);
        var segments = new List<TranscriptSegment>();
        var tempWavPath = Path.Combine(Path.GetTempPath(), $"dictameeting_asr_{Guid.NewGuid():N}.wav");

        try
        {
            await Task.Run(async () =>
            {
                // Cargar audio y asegurar formato 16 kHz Mono para Whisper sin cargarlo todo en memoria RAM
                using (var reader = new AudioFileReader(audioFilePath))
                {
                    var outFormat = new WaveFormat(16000, 16, 1);
                    using var resampler = new MediaFoundationResampler(reader, outFormat);
                    WaveFileWriter.CreateWaveFile(tempWavPath, resampler);
                }

                cancellationToken.ThrowIfCancellationRequested();

                WhisperFactory? tempFactory = null;
                WhisperFactory activeFactory;

                lock (_factoryLock)
                {
                    bool useExistingFactory = _factory != null && modelSize == _currentModel && !_disposed;
                    if (!useExistingFactory)
                    {
                        tempFactory = WhisperFactory.FromPath(modelPath);
                    }

                    activeFactory = useExistingFactory ? _factory! : tempFactory!;
                    _activeOperations++;
                }

                try
                {
                    IReadOnlyList<string> officialVocabulary = _vocabularyService?.GetOfficialWords() ?? Array.Empty<string>();
                    var speechPadding = TimeSpan.FromMilliseconds(200);
                    var vadProgress = new Progress<double>(p => progress?.Report(p * 0.05));
                    var regions = await _vad.DetectSpeechRegionsAsync(
                        tempWavPath,
                        new SileroOfflineVadConfig
                        {
                            MinSpeechDuration = TimeSpan.FromMilliseconds(250),
                            SpeechPadDuration = speechPadding
                        },
                        vadProgress,
                        cancellationToken).ConfigureAwait(false);

                    _logger?.LogInformation(
                        "Silero VAD para Whisper detectó {RegionCount} región(es) de voz.",
                        regions.Count);

                    using var waveReader = new WaveFileReader(tempWavPath);
                    long totalWavSamples = waveReader.SampleCount;
                    for (int regionIndex = 0; regionIndex < regions.Count; regionIndex++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var region = regions[regionIndex];
                        _logger?.LogDebug(
                            "Región VAD de Whisper {Index}: {Start:F2}s–{End:F2}s (probabilidad media {Probability:F2}).",
                            regionIndex + 1,
                            region.StartTime.TotalSeconds,
                            region.EndTime.TotalSeconds,
                            region.AverageProbability);

                        int startSample = Math.Clamp(region.StartSample, 0, (int)Math.Min(totalWavSamples, int.MaxValue));
                        int endSample = Math.Clamp(region.EndSample, startSample, (int)Math.Min(totalWavSamples, int.MaxValue));
                        int sampleCount = endSample - startSample;
                        if (sampleCount <= 0)
                        {
                            continue;
                        }

                        waveReader.Position = (long)startSample * 2;
                        var regionPcm = new byte[sampleCount * 2];
                        int bytesRead = 0;
                        while (bytesRead < regionPcm.Length)
                        {
                            int read = waveReader.Read(regionPcm, bytesRead, regionPcm.Length - bytesRead);
                            if (read <= 0) break;
                            bytesRead += read;
                        }

                        if (bytesRead < 2)
                        {
                            continue;
                        }

                        int samplesRead = bytesRead / 2;
                        double regionEnergy = 0;
                        for (int i = 0; i < samplesRead; i++)
                        {
                            float sample = BitConverter.ToInt16(regionPcm, i * 2) / 32768f;
                            regionEnergy += sample * sample;
                        }
                        float regionRms = (float)Math.Sqrt(regionEnergy / samplesRead);
                        if (!SpeechRegionQualityFilter.ShouldTranscribe(region, regionRms, speechPadding))
                        {
                            _logger?.LogDebug(
                                "Región VAD de Whisper descartada ({Start}–{End}, duración {Duration:F0}ms, p={Probability:F2}, RMS={Rms:F4}).",
                                region.StartTime,
                                region.EndTime,
                                region.Duration.TotalMilliseconds,
                                region.AverageProbability,
                                regionRms);
                            progress?.Report(0.05 + (0.95 * ((double)(regionIndex + 1) / Math.Max(1, regions.Count))));
                            continue;
                        }

                        using var regionStream = new MemoryStream(bytesRead + 44);
                        using (var writer = new WaveFileWriter(regionStream, new WaveFormat(16000, 16, 1)))
                        {
                            writer.Write(regionPcm, 0, bytesRead);
                        }
                        regionStream.Position = 0;

                        using var processor = CreateProcessor(activeFactory, language, attachSegmentHandler: false);
                        await foreach (var segmentData in processor.ProcessAsync(regionStream, cancellationToken))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            _logger?.LogDebug(
                                "Whisper segmento {Start}–{End}: p_speech={SpeechProbability:F3}, p_no_speech={NoSpeechProbability:F3}.",
                                region.StartTime + segmentData.Start,
                                region.StartTime + segmentData.End,
                                segmentData.Probability,
                                segmentData.NoSpeechProbability);
                            if (segmentData.NoSpeechProbability >= NoSpeechThreshold)
                            {
                                _logger?.LogDebug(
                                    "Segmento Whisper descartado por probabilidad de ausencia de voz {Probability:F2} ({Start}–{End}).",
                                    segmentData.NoSpeechProbability,
                                    segmentData.Start,
                                    segmentData.End);
                                continue;
                            }

                            var text = segmentData.Text?.Trim() ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(text) || IsSoundEventAnnotation(text))
                            {
                                continue;
                            }

                            // El glosario va en el prompt de Whisper: si el segmento es solo una lista de
                            // términos del glosario sin habla alrededor, lo ha «leído» del prompt, no del audio
                            if (officialVocabulary.Count > 0)
                            {
                                var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                                    .Select(w => w.Trim(',', '.', ';', ':', '!', '?', '¿', '¡', '"', '(', ')'))
                                    .Where(w => w.Length > 0)
                                    .ToList();
                                var echo = AsrAnomalyDetector.CheckVocabularyEchoing(words, officialVocabulary);
                                if (echo.IsAnomalous)
                                {
                                    _logger?.LogWarning(
                                        "Segmento Whisper descartado ({Start}–{End}): {Reason} Texto: '{Text}'.",
                                        region.StartTime + segmentData.Start,
                                        region.StartTime + segmentData.End,
                                        echo.Reason,
                                        text);
                                    continue;
                                }
                            }

                            if (_vocabularyService != null)
                            {
                                text = _vocabularyService.ReplaceAliases(text);
                            }

                            segments.Add(new TranscriptSegment
                            {
                                StartTime = region.StartTime + segmentData.Start,
                                EndTime = region.StartTime + segmentData.End,
                                Text = text,
                                Confidence = segmentData.Probability,
                                IsFinal = true
                            });
                        }

                        progress?.Report(0.05 + (0.95 * ((double)(regionIndex + 1) / Math.Max(1, regions.Count))));
                    }

                    if (regions.Count == 0)
                    {
                        progress?.Report(1.0);
                    }
                }
                finally
                {
                    lock (_factoryLock)
                    {
                        _activeOperations--;
                        tempFactory?.Dispose();
                    }
                }
            }, cancellationToken);
        }
        finally
        {
            try
            {
                if (File.Exists(tempWavPath))
                {
                    File.Delete(tempWavPath);
                }
            }
            catch { }
        }

        return segments;
    }

    public async Task<TranscriptSegment?> TranscribeAudioChunkAsync(
        byte[] pcmAudioData,
        TimeSpan offset,
        CancellationToken cancellationToken = default)
    {
        WhisperProcessor? currentProcessor;
        lock (_factoryLock)
        {
            if (!_isInitialized || _processor == null || pcmAudioData.Length == 0 || _disposed)
            {
                return null;
            }
            currentProcessor = _processor;
            _activeOperations++;
        }

        try
        {
            return await Task.Run(async () =>
            {
                using var wavStream = new MemoryStream();
                using (var writer = new WaveFileWriter(wavStream, new WaveFormat(16000, 16, 1)))
                {
                    writer.Write(pcmAudioData, 0, pcmAudioData.Length);
                }
                wavStream.Position = 0;

                var detectedTexts = new List<string>();
                TimeSpan start = offset;
                TimeSpan end = offset;

                await foreach (var segment in currentProcessor.ProcessAsync(wavStream, cancellationToken))
                {
                    var text = segment.Text?.Trim();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        detectedTexts.Add(text);
                        end = offset + segment.End;
                    }
                }

                if (detectedTexts.Count == 0) return null;

                var fullText = string.Join(" ", detectedTexts);
                if (_vocabularyService != null)
                {
                    fullText = _vocabularyService.ReplaceAliases(fullText);
                }

                return new TranscriptSegment
                {
                    StartTime = start,
                    EndTime = end > start ? end : start.Add(TimeSpan.FromSeconds(2)),
                    Text = fullText,
                    IsFinal = false
                };
            }, cancellationToken);
        }
        finally
        {
            lock (_factoryLock)
            {
                _activeOperations--;
            }
        }
    }

    private void DisposeProcessorInternal()
    {
        _processor?.Dispose();
        _processor = null;
        _factory?.Dispose();
        _factory = null;
        _isInitialized = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_vocabularyService != null)
        {
            _vocabularyService.VocabularyChanged -= OnVocabularyChanged;
        }

        lock (_factoryLock)
        {
            DisposeProcessorInternal();
        }

        if (_ownsVad)
        {
            _vad.Dispose();
        }
    }
}