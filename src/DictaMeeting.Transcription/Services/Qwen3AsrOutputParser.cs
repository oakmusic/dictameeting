using System.Text.RegularExpressions;

namespace DictaMeeting.Transcription.Services;

public static class Qwen3AsrOutputParser
{
    private const string AsrTextMarker = "<asr_text>";
    private static readonly Regex LanguageHeader = new(
        @"^\*{0,2}language\s+[A-Za-z][A-Za-z_-]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string[] EndMarkers =
    [
        "<|endoftext|>",
        "<|im_end|>",
        "<|end|>"
    ];

    public static string Parse(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return string.Empty;
        }

        var text = output.Trim();
        var markerIndex = text.IndexOf(AsrTextMarker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return text;
        }

        var header = text[..markerIndex].Trim();
        if (header.Length > 0 && !LanguageHeader.IsMatch(header))
        {
            return text;
        }

        text = text[(markerIndex + AsrTextMarker.Length)..].Trim();
        bool removedMarker;
        do
        {
            removedMarker = false;
            foreach (var endMarker in EndMarkers)
            {
                if (text.EndsWith(endMarker, StringComparison.Ordinal))
                {
                    text = text[..^endMarker.Length].TrimEnd();
                    removedMarker = true;
                    break;
                }
            }
        } while (removedMarker);

        return text;
    }
}
