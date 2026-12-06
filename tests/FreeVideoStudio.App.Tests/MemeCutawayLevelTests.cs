using System;
using System.IO;
using System.Linq;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class MemeCutawayLevelTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray()));

    private static double HeardDb(double playerVolume, double newVolume) =>
        20.0 * Math.Log10(Math.Pow(newVolume / 100.0, 3) / Math.Pow(playerVolume / 100.0, 3));

    [Theory]
    [InlineData(100.0, -24.0)]
    [InlineData(100.0, -10.0)]
    [InlineData(100.0, 0.0)]
    [InlineData(100.0, 6.0)]
    [InlineData(100.0, 12.0)]
    [InlineData(55.0, 9.0)]
    [InlineData(23.0, -6.0)]
    public void CutawayGain_OnMpvsCubicVolume_IsExactlyTheExportsMemeGain(double playerVolume, double gainDb)
    {
        double next = MemePreviewDirector.MemeVolume(playerVolume, gainDb);
        Assert.Equal(gainDb, HeardDb(playerVolume, next), 2);
    }

    [Fact]
    public void LargestExportBoost_StaysInsideTheRaisedVolumeCeiling()
    {
        double next = MemePreviewDirector.MemeVolume(100.0, MemeLoudness.MaxGainDb);
        Assert.True(next <= 400.0);
        Assert.Equal(MemeLoudness.MaxGainDb, HeardDb(100.0, next), 2);
    }

    [Fact]
    public void ZeroPlayerVolume_StaysSilent()
    {
        Assert.Equal(0.0, MemePreviewDirector.MemeVolume(0.0, 12.0));
    }

    [Fact]
    public void Director_UsesTheCubeRootRule_NotALinearDecibelMultiply()
    {
        string src = Read("FreeVideoStudio.App", "Infrastructure", "MemePreviewDirector.cs");
        Assert.Contains("double target = MemeVolume(vol, gainDb);", src);
        Assert.Contains("Math.Pow(10, gainDb / 60.0)", src);
        Assert.DoesNotContain("Math.Pow(10, gainDb / 20.0)", src);
    }
}
