using DictaMeeting.Meetings.Enums;
using DictaMeeting.Transcription.Models;
using DictaMeeting.Transcription.Services;
using Microsoft.Extensions.Logging;
using NAudio.Wave;
using Xunit;
using Xunit.Abstractions;

namespace DictaMeeting.Tests;

public class ReferenceAudioTranscriptionTests
{
    private static readonly ModelSize[] Models =
    [
        ModelSize.Qwen3_06B,
        ModelSize.Qwen3_17B,
        ModelSize.Tiny,
        ModelSize.Base,
        ModelSize.Small,
        ModelSize.Medium,
        ModelSize.LargeV3Turbo
    ];

    private readonly ITestOutputHelper _output;

    private sealed class TestOutputLogger<T> : ILogger<T>
    {
        private readonly ITestOutputHelper _output;

        public TestOutputLogger(ITestOutputHelper output) => _output = output;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                _output.WriteLine($"{logLevel}: {formatter(state, exception)}");
            }
        }
    }

    public ReferenceAudioTranscriptionTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task ReferenceAudio_ProducesOnlyTheReportedSpeech_WhenConfigured()
    {
        string? audioPath = Environment.GetEnvironmentVariable("DICTAMEETING_REFERENCE_AUDIO");
        if (string.IsNullOrWhiteSpace(audioPath))
        {
            _output.WriteLine("Skipped: set DICTAMEETING_REFERENCE_AUDIO to run the model regression.");
            return;
        }

        Assert.True(File.Exists(audioPath), $"Reference audio not found: {audioPath}");

        string? modelsDirectory = Environment.GetEnvironmentVariable("DICTAMEETING_MODELS_DIRECTORY");
        var modelManager = new ModelManager(modelsDirectory);
        foreach (var model in Models)
        {
            Assert.True(modelManager.IsModelDownloaded(model), $"Required regression model is missing: {model}");
        }

        using var vad = new SileroVoiceActivityDetector();
        foreach (float threshold in new[] { 0.5f, 0.6f, 0.65f, 0.7f })
        {
            var regions = await vad.DetectSpeechRegionsAsync(
                audioPath,
                new SileroOfflineVadConfig { SpeechThreshold = threshold });
            _output.WriteLine($"VAD threshold {threshold:F2}: {regions.Count} region(s)");
            foreach (var region in regions)
            {
                _output.WriteLine(
                    $"{region.StartTime.TotalSeconds:F2}s–{region.EndTime.TotalSeconds:F2}s p={region.AverageProbability:F2}");
            }
        }

        using var qwen = new SherpaQwenTranscriptionService(modelManager, vad);
        using var whisper = new WhisperTranscriptionService(
            modelManager,
            logger: new TestOutputLogger<WhisperTranscriptionService>(_output),
            vad: vad);

        string silencePath = Path.Combine(Path.GetTempPath(), $"dictameeting_silence_{Guid.NewGuid():N}.wav");
        try
        {
            using (var writer = new WaveFileWriter(silencePath, new WaveFormat(16000, 16, 1)))
            {
                var silence = new byte[16000 * 3 * sizeof(short)];
                writer.Write(silence, 0, silence.Length);
            }

            Assert.Empty(await qwen.TranscribeAudioFileAsync(silencePath, ModelSize.Qwen3_06B, LanguageMode.Spanish));
            Assert.Empty(await whisper.TranscribeAudioFileAsync(silencePath, ModelSize.Tiny, LanguageMode.Spanish));
        }
        finally
        {
            if (File.Exists(silencePath))
            {
                File.Delete(silencePath);
            }
        }

        var failures = new List<string>();
        string? onlyModel = Environment.GetEnvironmentVariable("DICTAMEETING_REFERENCE_MODEL");
        foreach (var model in Models.Where(model =>
            string.IsNullOrWhiteSpace(onlyModel) ||
            string.Equals(model.ToString(), onlyModel, StringComparison.OrdinalIgnoreCase)))
        {
            IReadOnlyList<DictaMeeting.Meetings.Models.TranscriptSegment> segments =
                await (TranscriptionModelInfo.IsQwenModel(model)
                    ? qwen.TranscribeAudioFileAsync(audioPath, model, LanguageMode.Spanish)
                    : whisper.TranscribeAudioFileAsync(audioPath, model, LanguageMode.Spanish));

            var actualText = string.Join(" ", segments.Select(segment => segment.Text)).Trim();
            _output.WriteLine($"{model}: [{string.Join(" | ", segments.Select(segment => $"{segment.StartTime.TotalSeconds:F2}-{segment.EndTime.TotalSeconds:F2}s p={segment.Confidence:F3} {segment.Text}"))}]");

            if (segments.Count != 1 || segments.Any(segment =>
                segment.StartTime.TotalSeconds is < 120 or > 140 ||
                segment.Text.Contains("asr_text", StringComparison.OrdinalIgnoreCase) ||
                segment.Text.Contains("language ", StringComparison.OrdinalIgnoreCase) ||
                segment.Text is "[Music]" or "[Música]" or "[Silence]" or "[Silencio]" or "[Applause]" or "[Aplausos]"))
            {
                failures.Add($"{model}: output was empty, outside the speech timestamp, or contained a technical/sound-event marker");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
