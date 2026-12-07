using DictaMeeting.Meetings.Enums;
using DictaMeeting.Meetings.Models;
using DictaMeeting.Transcription.Services;
using Xunit;

namespace DictaMeeting.Tests;

/// <summary>Limpieza común de la salida de Qwen3-ASR y Whisper: alfabetos ajenos y bucles de repetición.</summary>
public class AsrOutputSanitizerTests
{
    private static TranscriptSegment Seg(double start, string text) => new()
    {
        StartTime = TimeSpan.FromSeconds(start),
        EndTime = TimeSpan.FromSeconds(start + 1.5),
        Text = text,
        IsFinal = true
    };

    [Theory]
    [InlineData("咳。")]
    [InlineData("マジシャンと。")]
    [InlineData("기침")]
    public void SegmentWrittenOnlyInAnotherScript_IsDropped(string text)
    {
        var cleaned = AsrOutputSanitizer.CleanSegments(new[] { Seg(0, "Vamos a parar."), Seg(5, text) }, LanguageMode.Spanish);

        Assert.Single(cleaned);
        Assert.Equal("Vamos a parar.", cleaned[0].Text);
    }

    [Fact]
    public void ForeignCharactersInsideSpanishText_AreRemovedKeepingTheRest()
    {
        var text = AsrOutputSanitizer.CleanText(
            "esos sí es más complicado 我想到。puedes eso sería por hoy.", LanguageMode.Spanish);

        Assert.Equal("esos sí es más complicado puedes eso sería por hoy.", text);
    }

    [Theory]
    [InlineData(LanguageMode.Auto)]
    [InlineData(LanguageMode.English)]
    public void ForeignScriptsAreRemovedInEveryLatinLanguageMode(LanguageMode mode)
    {
        Assert.Equal("Let's go", AsrOutputSanitizer.CleanText("Let's go 好的", mode));
    }

    [Fact]
    public void SpanishAccentsAndPunctuation_AreKept()
    {
        const string text = "¿Qué tal, Begoña? ¡Pingüino! Déjà vu, 3,5 € y 20 %.";

        Assert.Equal(text, AsrOutputSanitizer.CleanText(text, LanguageMode.Spanish));
    }

    [Fact]
    public void PhraseLoopInsideASegment_IsCollapsedAndTheRestKept()
    {
        var looped = "Hablamos del presupuesto " + string.Concat(Enumerable.Repeat("la verdad es que ", 15)) + "y luego seguimos.";

        var text = AsrOutputSanitizer.CleanText(looped, LanguageMode.Spanish);

        Assert.Equal("Hablamos del presupuesto la verdad es que y luego seguimos.", text);
    }

    [Fact]
    public void SingleWordLoop_IsCollapsed()
    {
        var text = AsrOutputSanitizer.CleanText("Bueno " + string.Concat(Enumerable.Repeat("gracias, ", 20)) + "seguimos.", LanguageMode.Spanish);

        Assert.Equal("Bueno gracias, seguimos.", text);
    }

    [Theory]
    [InlineData("Sí, sí, claro.")]
    [InlineData("No, no, no, eso no.")]
    [InlineData("Vale vale, lo vemos mañana.")]
    [InlineData("Muy muy bien, perfecto, muy bien.")]
    public void NaturalShortRepetitions_AreKept(string text)
    {
        Assert.Equal(text, AsrOutputSanitizer.CleanText(text, LanguageMode.Spanish));
    }

    [Fact]
    public void RunOfIdenticalSegments_KeepsOnlyTheFirst()
    {
        var segments = new List<TranscriptSegment> { Seg(0, "Empezamos la reunión.") };
        for (int i = 0; i < 12; i++)
        {
            segments.Add(Seg(2 + i * 2, "Subtítulos realizados por la comunidad."));
        }
        segments.Add(Seg(40, "Primer punto del orden del día."));

        var cleaned = AsrOutputSanitizer.CleanSegments(segments, LanguageMode.Spanish);

        Assert.Equal(
            new[] { "Empezamos la reunión.", "Subtítulos realizados por la comunidad.", "Primer punto del orden del día." },
            cleaned.Select(s => s.Text));
    }

    [Fact]
    public void TwoIdenticalSegmentsInARow_AreKept()
    {
        var cleaned = AsrOutputSanitizer.CleanSegments(new[] { Seg(0, "Vale."), Seg(2, "Vale."), Seg(4, "Seguimos.") }, LanguageMode.Spanish);

        Assert.Equal(3, cleaned.Count);
    }

    [Fact]
    public void CleanText_LeavesUntouchedTextAsIs()
    {
        const string text = "Ya os he compartido la presentación. Muchas gracias.";

        Assert.Same(text, AsrOutputSanitizer.CleanText(text, LanguageMode.Spanish));
    }

    [Theory]
    [InlineData(LanguageMode.Spanish, "Spanish")]
    [InlineData(LanguageMode.English, "English")]
    [InlineData(LanguageMode.Auto, null)]
    public void QwenLanguageHint_ForcesTheMeetingLanguage(LanguageMode mode, string? expected)
    {
        Assert.Equal(expected, SherpaQwenTranscriptionService.GetQwenLanguageHint(mode));
    }
}
