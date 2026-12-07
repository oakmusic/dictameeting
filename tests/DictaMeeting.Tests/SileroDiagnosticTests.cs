using System;
using System.IO;
using DictaMeeting.Transcription.Interfaces;
using DictaMeeting.Transcription.Models;
using DictaMeeting.Transcription.Services;
using Xunit;
using Xunit.Abstractions;

namespace DictaMeeting.Tests;

public class SileroDiagnosticTests
{
    private readonly ITestOutputHelper _output;

    public SileroDiagnosticTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void TestSineWaveVAD()
    {
        var modelPath = SileroVoiceActivityDetector.ResolveModelPath(null, "silero_vad.onnx");
        if (!File.Exists(modelPath))
        {
            _output.WriteLine("Modelo Silero VAD no encontrado en el entorno de pruebas. Prueba omitida limpiamente.");
            return;
        }

        using var vad = new SileroVoiceActivityDetector();
        using var session = vad.CreateStreamingSession(new SileroStreamingVadConfig
        {
            SpeechThreshold = 0.50f,
            NegativeSpeechThreshold = 0.35f,
            MinSilenceDuration = TimeSpan.FromMilliseconds(100)
        });

        // Generate 200 ms of sine wave (300 Hz)
        var sinePcm = GenerateSine(200, 300, 10000);
        float[] samples = new float[sinePcm.Length / 2];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = BitConverter.ToInt16(sinePcm, i * 2) / 32768f;
        }

        _output.WriteLine($"Total sine samples: {samples.Length}");
        for (int i = 0; i + 512 <= samples.Length; i += 512)
        {
            var res = session.ProcessFrame(samples.AsSpan(i, 512));
            _output.WriteLine($"Sine frame {i / 512}: Prob = {res.Probability}, Event = {res.EventType}");
        }
    }

    [Theory]
    [InlineData(0.19f, 0.95f, 0.1021f, false)]
    [InlineData(0.28f, 0.75f, 0.0122f, false)]
    [InlineData(0.33f, 0.98f, 0.0135f, true)]
    [InlineData(0.32f, 2.00f, 0.0015f, false)]
    [InlineData(0.55f, 0.45f, 0.0015f, true)]
    public void SpeechRegionQualityFilter_RejectsMusicCandidatesWithoutDroppingStrongShortSpeech(
        float probability,
        double durationSeconds,
        float rms,
        bool expected)
    {
        var region = new SpeechRegion(
            TimeSpan.Zero,
            TimeSpan.FromSeconds(durationSeconds),
            0,
            (int)(durationSeconds * 16000),
            probability);

        Assert.Equal(expected, SpeechRegionQualityFilter.ShouldTranscribe(region, rms));
    }

    [Fact]
    public void SpeechRegionQualityFilter_UsesUnpaddedDurationForShortMusicCandidates()
    {
        var shortMusic = new SpeechRegion(
            TimeSpan.Zero,
            TimeSpan.FromSeconds(1.352),
            0,
            16000,
            0.28f);
        var spokenPhrase = new SpeechRegion(
            TimeSpan.Zero,
            TimeSpan.FromSeconds(1.58),
            0,
            16000,
            0.33f);
        var padding = TimeSpan.FromMilliseconds(500);

        Assert.False(SpeechRegionQualityFilter.ShouldTranscribe(shortMusic, 0.0096f, padding));
        Assert.True(SpeechRegionQualityFilter.ShouldTranscribe(spokenPhrase, 0.0135f, padding));
    }

    [Fact]
    public void OfflineVad_DoesNotDetectCompletelySilentAudio()
    {
        var modelPath = SileroVoiceActivityDetector.ResolveModelPath(null, "silero_vad_16k_sequence.onnx");
        if (!File.Exists(modelPath))
        {
            _output.WriteLine("Modelo Silero sequence no encontrado. Prueba omitida limpiamente.");
            return;
        }

        using var vad = new SileroVoiceActivityDetector();
        Assert.Empty(vad.DetectSpeechRegions(new float[16000 * 3]));
    }

    private static byte[] GenerateSine(int durationMs, int frequency, short amplitude)
    {
        int sampleRate = 16000;
        int totalSamples = sampleRate * durationMs / 1000;
        byte[] buffer = new byte[totalSamples * 2];
        for (int i = 0; i < totalSamples; i++)
        {
            double t = (double)i / sampleRate;
            short sample = (short)(amplitude * Math.Sin(2.0 * Math.PI * frequency * t));
            buffer[i * 2] = (byte)(sample & 0xFF);
            buffer[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return buffer;
    }
}
