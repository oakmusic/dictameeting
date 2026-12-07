using DictaMeeting.Transcription.Models;

namespace DictaMeeting.Transcription.Services;

public static class SpeechRegionQualityFilter
{
    public static bool ShouldTranscribe(SpeechRegion region, float rms, TimeSpan speechPadding = default)
    {
        if (region.AverageProbability < 0.25f)
        {
            return false;
        }

        var detectedSpeechDuration = region.Duration - speechPadding - speechPadding;
        if (detectedSpeechDuration < TimeSpan.Zero)
        {
            detectedSpeechDuration = TimeSpan.Zero;
        }

        if (detectedSpeechDuration < TimeSpan.FromMilliseconds(900) && region.AverageProbability < 0.30f)
        {
            return false;
        }

        return rms >= 0.003f || region.AverageProbability >= 0.50f;
    }
}
