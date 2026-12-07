using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using DictaMeeting.ScreenCapture.Models;
using DictaMeeting.ScreenCapture.Storage;

namespace DictaMeeting.App.ViewModels;

/// <summary>
/// Tramo de la franja «quién habla» bajo la línea de tiempo del reproductor.
/// Las posiciones son fracciones (0..1) de la duración del audio.
/// </summary>
public sealed record SpeakerSpan(double Start, double Width, string ColorHex, string SpeakerName);

/// <summary>Cálculos puros de la línea de tiempo del estado «Revisar».</summary>
public static class ReviewTimeline
{
    /// <summary>
    /// Agrupa los segmentos consecutivos del mismo interlocutor en tramos para la franja de voces.
    /// Los huecos de menos de <paramref name="mergeGap"/> entre dos segmentos del mismo interlocutor se unen.
    /// </summary>
    public static IReadOnlyList<SpeakerSpan> BuildSpeakerSpans(
        IEnumerable<TranscriptSegmentViewModel> segments, TimeSpan duration, TimeSpan? mergeGap = null)
    {
        if (duration <= TimeSpan.Zero) return Array.Empty<SpeakerSpan>();
        var gap = mergeGap ?? TimeSpan.FromSeconds(2);
        var total = duration.TotalSeconds;

        var spans = new List<(double start, double end, string speakerId, string name, string color)>();
        foreach (var seg in segments.OrderBy(s => s.StartTime))
        {
            var start = Math.Clamp(seg.StartTime.TotalSeconds, 0, total);
            var end = Math.Clamp(Math.Max(seg.EndTime.TotalSeconds, start), 0, total);
            if (end <= start) continue;

            var name = !string.IsNullOrWhiteSpace(seg.SpeakerDisplayName) ? seg.SpeakerDisplayName : seg.SpeakerId;
            if (spans.Count > 0)
            {
                var last = spans[^1];
                if (string.Equals(last.speakerId, seg.SpeakerId, StringComparison.OrdinalIgnoreCase) &&
                    start - last.end <= gap.TotalSeconds)
                {
                    spans[^1] = (last.start, Math.Max(last.end, end), last.speakerId, last.name, last.color);
                    continue;
                }
            }
            spans.Add((start, end, seg.SpeakerId, name, seg.ColorHex));
        }

        return spans
            .Select(s => new SpeakerSpan(s.start / total, (s.end - s.start) / total, s.color, s.name))
            .ToList();
    }

    /// <summary>
    /// Posición del elemento cuya hora es la última anterior o igual a <paramref name="position"/>.
    /// Si el audio aún no ha llegado a la primera, devuelve la primera. -1 si no hay elementos.
    /// </summary>
    public static int FindCurrentIndex(IReadOnlyList<TimeSpan> sortedTimes, TimeSpan position)
    {
        if (sortedTimes.Count == 0) return -1;

        int lo = 0, hi = sortedTimes.Count - 1, found = 0;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (sortedTimes[mid] <= position)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return found;
    }

    /// <summary>¿Hay alguna captura dentro del intervalo [start, end) de una intervención?</summary>
    public static bool AnyWithin(IReadOnlyList<TimeSpan> sortedTimes, TimeSpan start, TimeSpan end)
    {
        if (sortedTimes.Count == 0) return false;
        // Intervenciones sin fin conocido: se considera un tramo mínimo
        if (end <= start) end = start + TimeSpan.FromSeconds(1);

        int lo = 0, hi = sortedTimes.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (sortedTimes[mid] < start) lo = mid + 1;
            else hi = mid - 1;
        }
        return lo < sortedTimes.Count && sortedTimes[lo] < end;
    }

    public static string FormatTime(TimeSpan time) =>
        time.TotalHours >= 1
            ? string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", (int)time.TotalHours, time.Minutes, time.Seconds)
            : string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", time.Minutes, time.Seconds);
}

/// <summary>Una captura de pantalla de la reunión.</summary>
public sealed partial class ScreenshotItemViewModel : ObservableObject
{
    private BitmapSource? _thumbnail;
    private BitmapSource? _full;

    public ScreenshotItemViewModel(string filePath, TimeSpan time, int sequence, string? windowTitle)
    {
        FilePath = filePath;
        Time = time;
        Sequence = sequence;
        WindowTitle = windowTitle;
        TimeText = ReviewTimeline.FormatTime(time);
    }

    public string FilePath { get; }
    public TimeSpan Time { get; }
    public int Sequence { get; }
    public string? WindowTitle { get; }
    public string TimeText { get; }

    /// <summary>Posición en la línea de tiempo (0..1), calculada al conocer la duración del audio.</summary>
    [ObservableProperty]
    private double _fraction;

    [ObservableProperty]
    private bool _isCurrent;

    /// <summary>Miniatura (se carga al pedirla; no bloquea el archivo).</summary>
    public BitmapSource? Thumbnail => _thumbnail ??= Load(decodeWidth: 220);

    /// <summary>Imagen a tamaño de pantalla.</summary>
    public BitmapSource? Full => _full ??= Load(decodeWidth: 1600);

    private BitmapSource? Load(int decodeWidth)
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;   // no deja el archivo abierto
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.UriSource = new Uri(FilePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Capturas de la reunión abierta: la lista, y la captura «actual», que sigue a la posición del audio.
/// </summary>
public sealed partial class MeetingScreenshotsViewModel : ObservableObject
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private List<TimeSpan> _times = new();

    public ObservableCollection<ScreenshotItemViewModel> Items { get; } = new();

    public bool HasScreenshots => Items.Count > 0;

    public int Count => Items.Count;

    [ObservableProperty]
    private ScreenshotItemViewModel? _current;

    /// <summary>Horas de las capturas, ordenadas (para marcar las intervenciones con captura).</summary>
    public IReadOnlyList<TimeSpan> Times => _times;

    public void Clear()
    {
        Items.Clear();
        _times = new List<TimeSpan>();
        Current = null;
        NotifyCounts();
    }

    /// <summary>Carga el índice de capturas de la carpeta de la reunión. Sin carpeta o sin índice, la lista queda vacía.</summary>
    public void Load(string? meetingDirectory, TimeSpan duration)
    {
        Clear();
        if (string.IsNullOrWhiteSpace(meetingDirectory)) return;

        var dir = ScreenshotStorageService.GetCapturesDirectory(meetingDirectory);
        var indexPath = Path.Combine(dir, ScreenshotStorageService.IndexFileName);
        if (!File.Exists(indexPath)) return;

        try
        {
            var index = JsonSerializer.Deserialize<ScreenshotIndex>(File.ReadAllText(indexPath), JsonOptions);
            if (index == null) return;

            foreach (var entry in index.Captures.OrderBy(c => c.RelativeSeconds))
            {
                var path = Path.Combine(dir, entry.File);
                if (!File.Exists(path)) continue;
                Items.Add(new ScreenshotItemViewModel(path, TimeSpan.FromSeconds(entry.RelativeSeconds), entry.Sequence, entry.WindowTitle));
            }
        }
        catch
        {
            // Índice dañado: la reunión se abre igualmente, sin capturas
            Items.Clear();
        }

        _times = Items.Select(i => i.Time).ToList();
        SetDuration(duration);
        UpdatePosition(TimeSpan.Zero);
        NotifyCounts();
    }

    /// <summary>Recalcula la posición de cada marca cuando se conoce la duración del audio.</summary>
    public void SetDuration(TimeSpan duration)
    {
        var total = duration.TotalSeconds;
        foreach (var item in Items)
        {
            item.Fraction = total > 0 ? Math.Clamp(item.Time.TotalSeconds / total, 0, 1) : 0;
        }
    }

    /// <summary>La captura actual es la última tomada antes de <paramref name="position"/>.</summary>
    public void UpdatePosition(TimeSpan position)
    {
        var index = ReviewTimeline.FindCurrentIndex(_times, position);
        Select(index >= 0 ? Items[index] : null);
    }

    /// <summary>Marca una captura como la actual (por ejemplo al hacer clic en su miniatura).</summary>
    public void Select(ScreenshotItemViewModel? item)
    {
        if (ReferenceEquals(item, Current)) return;

        if (Current != null) Current.IsCurrent = false;
        Current = item;
        if (item != null) item.IsCurrent = true;
    }

    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(HasScreenshots));
        OnPropertyChanged(nameof(Count));
    }
}
