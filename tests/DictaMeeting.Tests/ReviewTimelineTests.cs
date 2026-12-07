using DictaMeeting.App.ViewModels;
using Xunit;

namespace DictaMeeting.Tests;

/// <summary>Fase 2 · paso 4: lógica pura de la línea de tiempo de revisión.</summary>
public class ReviewTimelineTests
{
    private static TranscriptSegmentViewModel Seg(string speaker, double start, double end) => new()
    {
        SpeakerId = speaker,
        SpeakerDisplayName = speaker,
        StartTime = TimeSpan.FromSeconds(start),
        EndTime = TimeSpan.FromSeconds(end),
        ColorHex = "#112233"
    };

    [Fact]
    public void FindCurrentIndex_ReturnsLastItemAtOrBeforePosition()
    {
        var times = new List<TimeSpan> { TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60) };

        Assert.Equal(0, ReviewTimeline.FindCurrentIndex(times, TimeSpan.FromSeconds(5)));
        Assert.Equal(0, ReviewTimeline.FindCurrentIndex(times, TimeSpan.FromSeconds(10)));
        Assert.Equal(1, ReviewTimeline.FindCurrentIndex(times, TimeSpan.FromSeconds(45)));
        Assert.Equal(2, ReviewTimeline.FindCurrentIndex(times, TimeSpan.FromSeconds(500)));
        Assert.Equal(-1, ReviewTimeline.FindCurrentIndex(new List<TimeSpan>(), TimeSpan.Zero));
    }

    [Fact]
    public void AnyWithin_DetectsCapturesInsideAnIntervention()
    {
        var times = new List<TimeSpan> { TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(40) };

        Assert.True(ReviewTimeline.AnyWithin(times, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15)));
        Assert.False(ReviewTimeline.AnyWithin(times, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)));
        Assert.False(ReviewTimeline.AnyWithin(times, TimeSpan.FromSeconds(41), TimeSpan.FromSeconds(50)));
        Assert.False(ReviewTimeline.AnyWithin(new List<TimeSpan>(), TimeSpan.Zero, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void BuildSpeakerSpans_MergesConsecutiveSegmentsOfTheSameSpeaker()
    {
        var segments = new[] { Seg("A", 0, 10), Seg("A", 11, 20), Seg("B", 20, 40) };

        var spans = ReviewTimeline.BuildSpeakerSpans(segments, TimeSpan.FromSeconds(100));

        Assert.Equal(2, spans.Count);
        Assert.Equal(0.0, spans[0].Start, 3);
        Assert.Equal(0.2, spans[0].Width, 3);
        Assert.Equal(0.2, spans[1].Start, 3);
        Assert.Equal(0.2, spans[1].Width, 3);
    }

    [Fact]
    public void BuildSpeakerSpans_WithoutDuration_ReturnsNothing()
    {
        Assert.Empty(ReviewTimeline.BuildSpeakerSpans(new[] { Seg("A", 0, 10) }, TimeSpan.Zero));
    }
}
