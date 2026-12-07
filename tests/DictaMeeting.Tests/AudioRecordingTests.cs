using DictaMeeting.Audio.Recording;
using Xunit;

namespace DictaMeeting.Tests;

public class AudioRecordingTests : IDisposable
{
    private readonly string _testOutputDir;

    public AudioRecordingTests()
    {
        _testOutputDir = Path.Combine(Path.GetTempPath(), "DictaMeeting_Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testOutputDir);
    }

    [Fact]
    public async Task StartAndStopRecording_GeneratesAudioFile()
    {
        // Arrange
        using var recorder = new AudioRecordingService();
        var destinationPath = Path.Combine(_testOutputDir, "test_meeting_audio.mp3");

        // Act
        recorder.StartRecording(destinationPath);
        Assert.True(recorder.IsRecording);

        // Escribir 1 segundo de audio (16,000 muestras a 16 kHz)
        var samples = new float[16000];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * i / 16000);
        }
        recorder.WriteChunk(samples);

        var finalPath = await recorder.StopRecordingAsync();
        Assert.False(recorder.IsRecording);

        // Assert
        Assert.True(File.Exists(finalPath), $"El archivo final '{finalPath}' debe existir.");
        var fileInfo = new FileInfo(finalPath);
        Assert.True(fileInfo.Length > 0, "El archivo de audio generado no debe estar vacío.");
    }

    [Fact]
    public async Task StopRecording_WhenEncodingAndFallbackCopyFail_KeepsTemporaryAudio()
    {
        using var recorder = new AudioRecordingService();
        var meetingDir = Path.Combine(_testOutputDir, "reunion");
        var destinationPath = Path.Combine(meetingDir, "audio.mp3");

        recorder.StartRecording(destinationPath);
        recorder.WriteChunk(new float[16000]);

        // La carpeta de destino desaparece: fallan tanto la codificación como la copia de respaldo
        Directory.Delete(meetingDir, recursive: true);

        var finalPath = await recorder.StopRecordingAsync();

        Assert.True(File.Exists(finalPath), $"El audio debe conservarse en '{finalPath}'.");
        Assert.True(new FileInfo(finalPath).Length > 44, "El audio conservado debe contener las muestras grabadas.");
        File.Delete(finalPath);
    }

    [Fact]
    public void AbortRecording_AfterFailedStart_AllowsStartingANewRecording()
    {
        using var recorder = new AudioRecordingService();
        var destinationPath = Path.Combine(_testOutputDir, "audio.mp3");

        recorder.StartRecording(destinationPath);
        recorder.AbortRecording();

        Assert.False(recorder.IsRecording);
        recorder.StartRecording(destinationPath);
        Assert.True(recorder.IsRecording);
        recorder.AbortRecording();
    }

    [Fact]
    public void Dispose_WhileRecording_MovesAudioToMeetingFolder()
    {
        var destinationPath = Path.Combine(_testOutputDir, "reunion", "audio.mp3");
        var recorder = new AudioRecordingService();
        recorder.StartRecording(destinationPath);
        recorder.WriteChunk(new float[16000]);

        recorder.Dispose();

        var preserved = Path.ChangeExtension(destinationPath, ".wav");
        Assert.True(File.Exists(preserved), "El audio de una grabación interrumpida debe quedar en la carpeta de la reunión.");
        Assert.True(new FileInfo(preserved).Length > 44);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testOutputDir))
            {
                Directory.Delete(_testOutputDir, recursive: true);
            }
        }
        catch { }
    }
}
