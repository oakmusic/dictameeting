using DictaMeeting.Meetings.Enums;
using DictaMeeting.Meetings.Models;
using DictaMeeting.Meetings.Services;
using DictaMeeting.Meetings.Vocabulary;
using DictaMeeting.Transcription.Interfaces;
using DictaMeeting.Transcription.Models;
using Microsoft.Extensions.Logging;
using NAudio.Wave;
using SherpaOnnx;

namespace DictaMeeting.Transcription.Services;

/// <summary>
/// Motor de transcripción para los modelos sherpa-onnx que no son Qwen3: NVIDIA Parakeet TDT 0.6B v3
/// (transductor NeMo) y Cohere Transcribe (codificador-decodificador). Sigue el mismo esquema que el motor
/// Qwen3: regiones de voz de Silero VAD, filtro de calidad por región y detector de anomalías.
/// <list type="bullet">
/// <item>Parakeet detecta el idioma solo y no acepta glosario; al ser un transductor no genera texto en
/// bucle como los modelos autorregresivos.</item>
/// <item>Cohere Transcribe necesita el idioma explícito (código ISO: «es», «en»).</item>
/// </list>
/// </summary>
public sealed class SherpaOfflineTranscriptionService : ITranscriptionService
{
    /// <summary>Duración máxima de audio por decodificación; las regiones más largas se trocean.</summary>
    public static readonly TimeSpan MaxChunkDuration = TimeSpan.FromSeconds(25);

    private const int SampleRate = 16000;

    private readonly IModelManager _modelManager;
    private readonly IVoiceActivityDetector? _vad;
    private readonly IVocabularyService? _vocabularyService;
    private readonly ILogger<SherpaOfflineTranscriptionService>? _logger;
    private readonly object _recognizerLock = new();
    private OfflineRecognizer? _recognizer;
    private ModelSize _currentModel = ModelSize.ParakeetTdtV3;
    private bool _isInitialized;
    private bool _disposed;

    public SherpaOfflineTranscriptionService(
        IModelManager modelManager,
        IVoiceActivityDetector? vad = null,
        IVocabularyService? vocabularyService = null,
        ILogger<SherpaOfflineTranscriptionService>? logger = null)
    {
        _modelManager = modelManager;
        _vad = vad;
        _vocabularyService = vocabularyService;
        _logger = logger;
    }

    public bool IsInitialized => _isInitialized;

    public ModelSize CurrentModel => _currentModel;

    public LanguageMode CurrentLanguage { get; set; } = LanguageMode.Auto;

    /// <summary>
    /// Código de idioma para Cohere Transcribe. El modo automático de DictaMeeting es «español + inglés»;
    /// Cohere no detecta idioma, así que se transcribe como español (el inglés técnico intercalado lo
    /// reconoce igualmente). Parakeet no usa este valor.
    /// </summary>
    public static string GetCohereLanguageCode(LanguageMode language) => language switch
    {
        LanguageMode.English => "en",
        _ => "es"
    };

    public Task InitializeAsync(ModelSize modelSize, CancellationToken cancellationToken = default)
    {
        EnsureSupported(modelSize);
        if (!_modelManager.IsModelDownloaded(modelSize))
        {
            throw new InvalidOperationException($"El modelo '{modelSize}' no está instalado. Descárgalo en Ajustes › Transcripción.");
        }

        var modelPath = _modelManager.GetModelPath(modelSize);
        lock (_recognizerLock)
        {
            DisposeRecognizer();
            _recognizer = CreateRecognizer(modelSize, modelPath);
            _currentModel = modelSize;
            _isInitialized = true;
        }

        _logger?.LogInformation("Motor sherpa-onnx inicializado con {Model} ({Path}).", modelSize, modelPath);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TranscriptSegment>> TranscribeAudioFileAsync(
        string audioFilePath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        TranscribeAudioFileAsync(audioFilePath, _currentModel, CurrentLanguage, progress, cancellationToken);

    public async Task<IReadOnlyList<TranscriptSegment>> TranscribeAudioFileAsync(
        string audioFilePath,
        ModelSize modelSize,
        LanguageMode language,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        EnsureSupported(modelSize);
        if (!File.Exists(audioFilePath))
        {
            return Array.Empty<TranscriptSegment>();
        }

        if (!_modelManager.IsModelDownloaded(modelSize))
        {
            throw new InvalidOperationException($"El modelo '{modelSize}' no está instalado. Descárgalo en Ajustes › Transcripción.");
        }

        var modelPath = _modelManager.GetModelPath(modelSize);
        var segments = new List<TranscriptSegment>();
        var tempWavPath = Path.Combine(Path.GetTempPath(), $"dictameeting_sherpa_asr_{Guid.NewGuid():N}.wav");

        try
        {
            await Task.Run(async () =>
            {
                using (var reader = new AudioFileReader(audioFilePath))
                {
                    using var resampler = new MediaFoundationResampler(reader, new WaveFormat(SampleRate, 16, 1));
                    WaveFileWriter.CreateWaveFile(tempWavPath, resampler);
                }

                cancellationToken.ThrowIfCancellationRequested();

                IReadOnlyList<SpeechRegion> regions;
                using (var probe = new WaveFileReader(tempWavPath))
                {
                    regions = _vad != null
                        ? await _vad.DetectSpeechRegionsAsync(
                            tempWavPath, null, new Progress<double>(p => progress?.Report(p * 0.20)), cancellationToken).ConfigureAwait(false)
                        : FixedWindows(probe.SampleCount);
                }

                _logger?.LogInformation("Transcribiendo {Count} región(es) de voz con {Model}.", regions.Count, modelSize);

                using var recognizer = CreateRecognizer(modelSize, modelPath);
                var officialVocabulary = _vocabularyService?.GetOfficialWords() ?? Array.Empty<string>();
                using var waveReader = new WaveFileReader(tempWavPath);
                long totalSamples = waveReader.SampleCount;

                for (int r = 0; r < regions.Count; r++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var region = regions[r];
                    var samples = ReadSamples(waveReader, region.StartSample, region.EndSample, totalSamples);
                    if (samples.Length == 0)
                    {
                        continue;
                    }

                    float rms = Rms(samples);
                    if (_vad != null && !SpeechRegionQualityFilter.ShouldTranscribe(region, rms, TimeSpan.FromMilliseconds(50)))
                    {
                        continue;
                    }

                    if (_vad == null && rms < 0.001f)
                    {
                        continue;
                    }

                    foreach (var (chunk, chunkOffset) in SplitIntoChunks(samples))
                    {
                        var text = Decode(recognizer, modelSize, language, chunk);
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            continue;
                        }

                        var chunkStart = region.StartTime + chunkOffset;
                        var chunkDuration = TimeSpan.FromSeconds((double)chunk.Length / SampleRate);
                        var anomaly = AsrAnomalyDetector.DetectAnomaly(text, chunkDuration, officialVocabulary);
                        if (anomaly.IsAnomalous)
                        {
                            _logger?.LogWarning("Fragmento de {Model} descartado en {Start} ({Reason}): '{Text}'.",
                                modelSize, chunkStart, anomaly.Reason, text);
                            continue;
                        }

                        segments.Add(new TranscriptSegment
                        {
                            StartTime = chunkStart,
                            EndTime = chunkStart + chunkDuration,
                            Text = text,
                            Confidence = region.AverageProbability,
                            IsFinal = true
                        });
                    }

                    progress?.Report(0.20 + (0.80 * ((double)(r + 1) / regions.Count)));
                }

                progress?.Report(1.0);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (File.Exists(tempWavPath)) File.Delete(tempWavPath);
            }
            catch
            {
                // El temporal se limpia en el próximo arranque del sistema
            }
        }

        var consolidated = TranscriptSegmentConsolidator.ConsolidateSegments(segments);
        if (_vocabularyService != null)
        {
            foreach (var segment in consolidated)
            {
                segment.Text = _vocabularyService.ReplaceAliases(segment.Text);
            }
        }

        return consolidated;
    }

    public async Task<TranscriptSegment?> TranscribeAudioChunkAsync(
        byte[] pcmAudioData,
        TimeSpan offset,
        CancellationToken cancellationToken = default)
    {
        // Menos de 200 ms de audio (16 kHz, 16 bits) no da para una palabra
        if (!_isInitialized || pcmAudioData.Length < 6400)
        {
            return null;
        }

        return await Task.Run(() =>
        {
            int sampleCount = pcmAudioData.Length / 2;
            var samples = new float[sampleCount];
            for (int i = 0; i < sampleCount; i++)
            {
                samples[i] = BitConverter.ToInt16(pcmAudioData, i * 2) / 32768f;
            }

            if (Rms(samples) < 0.003f)
            {
                return null;
            }

            string text;
            lock (_recognizerLock)
            {
                if (_recognizer == null) return null;
                text = Decode(_recognizer, _currentModel, CurrentLanguage, samples);
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var duration = TimeSpan.FromSeconds((double)sampleCount / SampleRate);
            var officialVocabulary = _vocabularyService?.GetOfficialWords() ?? Array.Empty<string>();
            if (AsrAnomalyDetector.DetectAnomaly(text, duration, officialVocabulary).IsAnomalous)
            {
                return null;
            }

            if (_vocabularyService != null)
            {
                text = _vocabularyService.ReplaceAliases(text);
            }

            return new TranscriptSegment
            {
                StartTime = offset,
                EndTime = offset + duration,
                Text = text,
                Confidence = 0.95f,
                IsFinal = false
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    public void UnloadModel()
    {
        lock (_recognizerLock)
        {
            if (_recognizer != null)
            {
                _logger?.LogInformation("Descargando de memoria el modelo {Model}.", _currentModel);
                DisposeRecognizer();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_recognizerLock)
        {
            DisposeRecognizer();
        }
    }

    /// <summary>Configuración de sherpa-onnx para cada modelo, con los archivos del paquete oficial.</summary>
    internal static OfflineRecognizerConfig BuildConfig(ModelSize model, string modelPath)
    {
        var modelConfig = new OfflineModelConfig
        {
            Tokens = Path.Combine(modelPath, "tokens.txt"),
            NumThreads = Math.Max(1, Math.Min(Environment.ProcessorCount - 2, 8)),
            Provider = "cpu",
            Debug = 0
        };

        switch (model)
        {
            case ModelSize.ParakeetTdtV3:
                modelConfig.Transducer.Encoder = Path.Combine(modelPath, "encoder.int8.onnx");
                modelConfig.Transducer.Decoder = Path.Combine(modelPath, "decoder.int8.onnx");
                modelConfig.Transducer.Joiner = Path.Combine(modelPath, "joiner.int8.onnx");
                modelConfig.ModelType = "nemo_transducer";
                break;

            case ModelSize.CohereTranscribe:
                modelConfig.CohereTranscribe.Encoder = Path.Combine(modelPath, "encoder.int8.onnx");
                modelConfig.CohereTranscribe.Decoder = Path.Combine(modelPath, "decoder.int8.onnx");
                modelConfig.CohereTranscribe.UsePunct = 1;
                modelConfig.CohereTranscribe.UseItn = 1;
                break;

            default:
                throw new NotSupportedException($"El motor sherpa-onnx offline no admite el modelo {model}.");
        }

        var config = new OfflineRecognizerConfig { ModelConfig = modelConfig };
        config.DecodingMethod = "greedy_search";
        return config;
    }

    /// <summary>Trocea una región larga en piezas de como mucho <see cref="MaxChunkDuration"/>.</summary>
    public static IEnumerable<(float[] Samples, TimeSpan Offset)> SplitIntoChunks(float[] samples)
    {
        int maxSamples = (int)(MaxChunkDuration.TotalSeconds * SampleRate);
        if (samples.Length <= maxSamples)
        {
            yield return (samples, TimeSpan.Zero);
            yield break;
        }

        var starts = new List<int>();
        for (int start = 0; start < samples.Length; start += maxSamples)
        {
            starts.Add(start);
        }

        // Un resto de menos de medio segundo se une a la pieza anterior en lugar de decodificarse solo
        if (starts.Count > 1 && samples.Length - starts[^1] < SampleRate / 2)
        {
            starts.RemoveAt(starts.Count - 1);
        }

        for (int i = 0; i < starts.Count; i++)
        {
            int start = starts[i];
            int end = i + 1 < starts.Count ? starts[i + 1] : samples.Length;
            var chunk = new float[end - start];
            Array.Copy(samples, start, chunk, 0, chunk.Length);
            yield return (chunk, TimeSpan.FromSeconds((double)start / SampleRate));
        }
    }

    private OfflineRecognizer CreateRecognizer(ModelSize model, string modelPath)
    {
        var recognizer = new OfflineRecognizer(BuildConfig(model, modelPath));
        using var probe = recognizer.CreateStream();
        if (probe.Handle == IntPtr.Zero)
        {
            recognizer.Dispose();
            throw new InvalidOperationException($"No se pudo inicializar sherpa-onnx con el modelo {model} en {modelPath}. Comprueba los archivos del modelo.");
        }

        return recognizer;
    }

    private string Decode(OfflineRecognizer recognizer, ModelSize model, LanguageMode language, float[] samples)
    {
        using var stream = recognizer.CreateStream();
        if (stream.Handle == IntPtr.Zero)
        {
            return string.Empty;
        }

        if (model == ModelSize.CohereTranscribe)
        {
            stream.SetOption("language", GetCohereLanguageCode(language));
        }

        stream.AcceptWaveform(SampleRate, samples);
        recognizer.Decode(stream);

        try
        {
            return stream.Result?.Text?.Trim() ?? string.Empty;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "No se pudo leer el texto decodificado por {Model}.", model);
            return string.Empty;
        }
    }

    private static float[] ReadSamples(WaveFileReader reader, int startSample, int endSample, long totalSamples)
    {
        int start = (int)Math.Clamp(startSample, 0, totalSamples);
        int end = (int)Math.Clamp(endSample, start, totalSamples);
        int count = end - start;
        if (count <= 0)
        {
            return Array.Empty<float>();
        }

        reader.Position = (long)start * 2;
        var bytes = new byte[count * 2];
        int read = 0;
        while (read < bytes.Length)
        {
            int n = reader.Read(bytes, read, bytes.Length - read);
            if (n <= 0) break;
            read += n;
        }

        var samples = new float[read / 2];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        }

        return samples;
    }

    /// <summary>Sin VAD: ventanas fijas de 20 s sobre todo el audio.</summary>
    private static IReadOnlyList<SpeechRegion> FixedWindows(long totalSamples)
    {
        var regions = new List<SpeechRegion>();
        int window = SampleRate * 20;
        for (long start = 0; start < totalSamples; start += window)
        {
            long end = Math.Min(totalSamples, start + window);
            regions.Add(new SpeechRegion(
                TimeSpan.FromSeconds((double)start / SampleRate),
                TimeSpan.FromSeconds((double)end / SampleRate),
                (int)start,
                (int)end));
        }

        return regions;
    }

    private static float Rms(float[] samples)
    {
        if (samples.Length == 0) return 0f;
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        return (float)Math.Sqrt(sum / samples.Length);
    }

    private static void EnsureSupported(ModelSize model)
    {
        if (!TranscriptionModelInfo.IsSherpaOfflineModel(model))
        {
            throw new NotSupportedException($"El motor sherpa-onnx offline no admite el modelo {model}.");
        }
    }

    private void DisposeRecognizer()
    {
        _recognizer?.Dispose();
        _recognizer = null;
        _isInitialized = false;
    }
}
