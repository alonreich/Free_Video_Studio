using System.Linq;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class MergerCanvasTextTests
{
    [Fact]
    public void TallClipInATallVideoUsesTheMainAppsTopStrip()
        => Assert.Equal(new CanvasStripRect(0, 0, 1080, 150), MergerCanvasText.StripRect(1080, 1920, 1080, 1920));

    [Fact]
    public void TallClipInAWideVideoGetsTheStripOfItsPillarboxedPicture()
        => Assert.Equal(new CanvasStripRect(656, 0, 608, 84), MergerCanvasText.StripRect(1080, 1920, 1920, 1080));

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(1280, 720)]
    [InlineData(1080, 1080)]
    [InlineData(0, 0)]
    public void ClipsWithoutTheMainAppsTallLayoutAreLeftAlone(int w, int h)
        => Assert.Null(MergerCanvasText.StripRect(w, h, 1080, 1920));

    [Fact]
    public void EmptyTextOnlyBlanksTheStripAndTextAddsTheImageOverIt()
    {
        var strip = new CanvasStripRect(0, 0, 1080, 150);
        var blank = MergerCanvasText.Filters("[v0_keeptext]", "[v0]", strip, null, "ct0");
        Assert.Equal("[v0_keeptext]drawbox=x=0:y=0:w=1080:h=150:color=black:t=fill[v0]", Assert.Single(blank));
        var text = MergerCanvasText.Filters("[v0_keeptext]", "[v0]", strip, @"C:\Temp\job\it's.png", "ct0");
        Assert.Equal(3, text.Count);
        Assert.Contains(@"movie=filename='C\:/Temp/job/it\'\''s.png':loop=0", text[0]);
        Assert.EndsWith("[ct0_t]", text[0]);
        Assert.StartsWith("[v0_keeptext]drawbox", text[1]);
        Assert.Equal("[ct0_b][ct0_t]overlay=x=0:y=0:shortest=1:format=auto[v0]", text[2]);
    }
}
