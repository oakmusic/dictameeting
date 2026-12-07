using DictaMeeting.App.Services;
using DictaMeeting.Transcription.Models;
using Xunit;

namespace DictaMeeting.Tests;

/// <summary>Fase 2 · paso 5: la regla única de modelos.</summary>
public class TranscriptionQualityPolicyTests
{
    private static HashSet<ModelSize> Installed(params ModelSize[] models) => new(models);

    [Fact]
    public void QualityMapsToQwenModels()
    {
        Assert.Equal(ModelSize.Qwen3_06B, TranscriptionQualityPolicy.ModelFor(TranscriptionQuality.Fast));
        Assert.Equal(ModelSize.Qwen3_17B, TranscriptionQualityPolicy.ModelFor(TranscriptionQuality.Maximum));
    }

    [Fact]
    public void ResolveFinal_UsesChosenModelWhenInstalled()
    {
        var r = TranscriptionQualityPolicy.ResolveFinal(ModelSize.Qwen3_17B, ModelSize.Qwen3_06B,
            Installed(ModelSize.Qwen3_06B, ModelSize.Qwen3_17B));

        Assert.Equal(ModelSize.Qwen3_17B, r.Model);
        Assert.Equal(ModelResolutionKind.Chosen, r.Kind);
        Assert.False(r.IsFallback);
    }

    [Fact]
    public void ResolveFinal_FallsBackToRecommended()
    {
        var r = TranscriptionQualityPolicy.ResolveFinal(ModelSize.Qwen3_17B, ModelSize.Qwen3_06B,
            Installed(ModelSize.Qwen3_06B, ModelSize.Tiny));

        Assert.Equal(ModelSize.Qwen3_06B, r.Model);
        Assert.Equal(ModelResolutionKind.Recommended, r.Kind);
        Assert.True(r.IsFallback);
    }

    [Fact]
    public void ResolveFinal_FallsBackToBestInstalled_AndWarns()
    {
        var r = TranscriptionQualityPolicy.ResolveFinal(ModelSize.Qwen3_17B, ModelSize.Qwen3_06B,
            Installed(ModelSize.Tiny, ModelSize.Small));

        Assert.Equal(ModelSize.Small, r.Model);
        Assert.Equal(ModelResolutionKind.BestInstalled, r.Kind);
        Assert.True(r.IsFallback);
    }

    [Fact]
    public void ResolveFinal_WithNothingInstalled_ReportsNone()
    {
        var r = TranscriptionQualityPolicy.ResolveFinal(ModelSize.Qwen3_17B, ModelSize.Qwen3_06B, Installed());

        Assert.Null(r.Model);
        Assert.False(r.HasModel);
        Assert.Equal(ModelResolutionKind.None, r.Kind);
    }

    [Fact]
    public void ResolveLive_PicksTheFastestInstalled()
    {
        Assert.Equal(ModelSize.Qwen3_06B, TranscriptionQualityPolicy.ResolveLive(Installed(ModelSize.Qwen3_17B, ModelSize.Qwen3_06B)));
        Assert.Equal(ModelSize.Base, TranscriptionQualityPolicy.ResolveLive(Installed(ModelSize.Medium, ModelSize.Base)));
        Assert.Null(TranscriptionQualityPolicy.ResolveLive(Installed()));
    }

    [Fact]
    public void Estimate_UsesMeasuredSpeedWhenAvailable_ElseHardwareDefault()
    {
        Assert.Equal(9, TranscriptionQualityPolicy.MinutesPerAudioHour(ModelSize.Qwen3_17B));
        Assert.Equal(6, TranscriptionQualityPolicy.MinutesPerAudioHour(ModelSize.Qwen3_17B, 0.1));

        var twoHours = TranscriptionQualityPolicy.EstimateProcessing(ModelSize.Qwen3_17B, TimeSpan.FromHours(2));
        Assert.Equal(18, twoHours.TotalMinutes, 3);
    }

    [Fact]
    public void QualityOf_GroupsModelsByTier()
    {
        Assert.Equal(TranscriptionQuality.Maximum, TranscriptionQualityPolicy.QualityOf(ModelSize.Qwen3_17B));
        Assert.Equal(TranscriptionQuality.Fast, TranscriptionQualityPolicy.QualityOf(ModelSize.Tiny));
    }

    [Fact]
    public void SelectableFinalModels_AlwaysOffersQwen_PlusDownloadedWhisper()
    {
        var offered = TranscriptionQualityPolicy.SelectableFinalModels(Installed(ModelSize.Qwen3_06B, ModelSize.Medium));

        Assert.Equal(new[] { ModelSize.Qwen3_17B, ModelSize.Qwen3_06B, ModelSize.Medium }, offered);
    }

    [Fact]
    public void SelectableFinalModels_KeepsTheChosenModelEvenIfDeleted()
    {
        var offered = TranscriptionQualityPolicy.SelectableFinalModels(Installed(ModelSize.Qwen3_06B), ModelSize.Small);

        Assert.Contains(ModelSize.Small, offered);
    }

    [Theory]
    [InlineData("LargeV3Turbo", null, ModelSize.LargeV3Turbo)]
    [InlineData("Qwen3_06B", "Maximum", ModelSize.Qwen3_06B)]
    [InlineData(null, "Maximum", ModelSize.Qwen3_17B)]
    [InlineData(null, "Fast", ModelSize.Qwen3_06B)]
    [InlineData("NoExiste", "Fast", ModelSize.Qwen3_06B)]
    public void ParseSavedFinalModel_ReadsModelOrLegacyQuality(string? model, string? quality, ModelSize expected)
    {
        Assert.Equal(expected, TranscriptionQualityPolicy.ParseSavedFinalModel(model, quality));
    }

    [Fact]
    public void ParseSavedFinalModel_WithNothingSaved_ReturnsNull()
    {
        Assert.Null(TranscriptionQualityPolicy.ParseSavedFinalModel(null, null));
        Assert.Null(TranscriptionQualityPolicy.ParseSavedFinalModel("", "7"));
    }

    [Fact]
    public void SelectableLiveModels_OffersLightModelsOnly()
    {
        var offered = TranscriptionQualityPolicy.SelectableLiveModels(
            Installed(ModelSize.Qwen3_17B, ModelSize.Medium, ModelSize.Base));

        Assert.Equal(new[] { ModelSize.ParakeetTdtV3, ModelSize.Qwen3_06B, ModelSize.Base }, offered);
        Assert.False(TranscriptionQualityPolicy.IsLiveCapable(ModelSize.Qwen3_17B));
        Assert.True(TranscriptionQualityPolicy.IsLiveCapable(ModelSize.ParakeetTdtV3));
    }

    [Fact]
    public void SelectableLiveModels_KeepsTheChosenModelEvenIfDeleted()
    {
        var offered = TranscriptionQualityPolicy.SelectableLiveModels(Installed(ModelSize.Qwen3_06B), ModelSize.Small);
        Assert.Contains(ModelSize.Small, offered);
    }

    [Fact]
    public void ResolveLiveChoice_ChosenThenFastestThenNone()
    {
        var chosen = TranscriptionQualityPolicy.ResolveLiveChoice(ModelSize.Base, Installed(ModelSize.Base, ModelSize.Qwen3_06B));
        Assert.Equal(ModelSize.Base, chosen.Model);
        Assert.Equal(ModelResolutionKind.Chosen, chosen.Kind);

        var fallback = TranscriptionQualityPolicy.ResolveLiveChoice(ModelSize.ParakeetTdtV3, Installed(ModelSize.Qwen3_06B, ModelSize.Medium));
        Assert.Equal(ModelSize.Qwen3_06B, fallback.Model);
        Assert.True(fallback.IsFallback);

        Assert.False(TranscriptionQualityPolicy.ResolveLiveChoice(ModelSize.Tiny, Installed()).HasModel);
    }

    [Fact]
    public void ParseSavedLiveModel_ReadsNamesAndIgnoresGarbage()
    {
        Assert.Equal(ModelSize.ParakeetTdtV3, TranscriptionQualityPolicy.ParseSavedLiveModel("ParakeetTdtV3"));
        Assert.Null(TranscriptionQualityPolicy.ParseSavedLiveModel(null));
        Assert.Null(TranscriptionQualityPolicy.ParseSavedLiveModel("Auto"));
    }

    [Fact]
    public void AccuracyAndSpeedLevels_StayWithinOneToFive()
    {
        foreach (var model in Enum.GetValues<ModelSize>())
        {
            Assert.InRange(TranscriptionQualityPolicy.AccuracyLevel(model), 1, 5);
            Assert.InRange(TranscriptionQualityPolicy.SpeedLevel(model), 1, 5);
        }

        Assert.True(TranscriptionQualityPolicy.AccuracyLevel(ModelSize.Qwen3_17B) > TranscriptionQualityPolicy.AccuracyLevel(ModelSize.Tiny));
        Assert.True(TranscriptionQualityPolicy.SpeedLevel(ModelSize.ParakeetTdtV3) > TranscriptionQualityPolicy.SpeedLevel(ModelSize.Qwen3_17B));
    }
}
