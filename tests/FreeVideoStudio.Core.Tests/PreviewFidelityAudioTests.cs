using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class PreviewFidelityAudioTests
{
    [Fact]
    public void NoAudioGaps_NoAudioWarnings()
        => Assert.Empty(PreviewFidelity.Evaluate(new PreviewFidelityInputs()));

    [Fact]
    public void EachAudioGap_IsNamedInPlainWords()
    {
        var issues = PreviewFidelity.Evaluate(new PreviewFidelityInputs
        {
            MusicDuckingNotPreviewed = true, LimiterNotPreviewed = true, ClipLevelsNotPreviewed = true, MemeLevelsNotPreviewed = true,
        });
        Assert.Equal(new[] { PreviewFidelity.MusicDucking, PreviewFidelity.Limiter, PreviewFidelity.ClipLevels, PreviewFidelity.MemeLevels },
            issues.Select(i => i.Code));
        string tip = PreviewFidelity.Describe(issues)!;
        Assert.Contains("Music is not lowered", tip);
        Assert.Contains("peak limiter", tip);
        Assert.Contains("evens out their levels", tip);
        Assert.Contains("Meme sound plays at its own level", tip);
        Assert.Contains("The exported file is always the reference.", tip);
        Assert.All(issues, i => Assert.DoesNotContain("sidechain", i.Message, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(true, false, false, false, PreviewFidelity.MusicDucking)]
    [InlineData(false, true, false, false, PreviewFidelity.Limiter)]
    [InlineData(false, false, true, false, PreviewFidelity.ClipLevels)]
    [InlineData(false, false, false, true, PreviewFidelity.MemeLevels)]
    public void OnlyTheGapThatExists_IsListed(bool ducking, bool limiter, bool clips, bool memes, string code)
    {
        var issues = PreviewFidelity.Evaluate(new PreviewFidelityInputs
        {
            MusicDuckingNotPreviewed = ducking, LimiterNotPreviewed = limiter, ClipLevelsNotPreviewed = clips, MemeLevelsNotPreviewed = memes,
        });
        Assert.Equal(code, Assert.Single(issues).Code);
    }
}
