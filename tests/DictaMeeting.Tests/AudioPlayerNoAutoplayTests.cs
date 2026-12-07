using System.Reflection;
using System.Windows.Media;
using System.Windows.Threading;
using DictaMeeting.App.Services;

namespace DictaMeeting.Tests;

/// <summary>
/// v2.0: abrir una reunión no debe reproducir el audio. Al cargar una reunión se restablece la velocidad a 1×
/// y el MediaPlayer de WPF empieza a sonar si se le cambia SpeedRatio (o la posición) sin estar en pausa,
/// mientras el botón seguía en «play».
/// </summary>
public class AudioPlayerNoAutoplayTests
{
    [Fact]
    public void LoadingAudio_ThenResettingSpeedAndSeeking_DoesNotStartPlayback()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                RunScenario();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(30));

        if (failure != null) throw failure;
    }

    private static void RunScenario()
    {
        var wavPath = Path.Combine(Path.GetTempPath(), $"noautoplay_{Guid.NewGuid():N}.wav");
        WriteSilentWav(wavPath, seconds: 6);

        var service = new AudioPlayerService { IsMuted = true };
        try
        {
            var opened = false;
            service.MediaOpened += (_, _) => opened = true;

            // Lo mismo que hace la página de reunión al entrar: cargar, restablecer la velocidad y situar el cursor
            service.Load(wavPath, TimeSpan.FromSeconds(6));
            service.PlaybackRate = 1.0;
            Pump(TimeSpan.FromSeconds(3), () => opened);

            if (!opened)
            {
                // Sin Media Foundation (p. ej. un agente de CI sin audio) no hay nada que comprobar
                return;
            }

            service.PlaybackRate = 1.0;
            service.Seek(TimeSpan.FromSeconds(1));
            Pump(TimeSpan.FromMilliseconds(1500), () => false);

            var player = (MediaPlayer)typeof(AudioPlayerService)
                .GetField("_player", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(service)!;

            Assert.False(service.IsPlaying);
            Assert.True(player.Position <= TimeSpan.FromSeconds(1.1),
                $"El audio avanzó sin pulsar play: posición {player.Position}");

            // Y play sigue funcionando
            service.Play();
            Pump(TimeSpan.FromMilliseconds(800), () => false);
            Assert.True(service.IsPlaying);
            Assert.True(player.Position > TimeSpan.FromSeconds(1.2), $"Play no avanzó: posición {player.Position}");
        }
        finally
        {
            service.Dispose();
            try { File.Delete(wavPath); } catch { }
        }
    }

    private static void Pump(TimeSpan maxDuration, Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow + maxDuration;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) =>
        {
            if (done() || DateTime.UtcNow >= deadline)
            {
                timer.Stop();
                frame.Continue = false;
            }
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void WriteSilentWav(string path, int seconds)
    {
        const int sampleRate = 16000;
        var dataBytes = sampleRate * 2 * seconds;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8.ToArray());
        writer.Write(dataBytes);
        writer.Write(new byte[dataBytes]);
    }
}
