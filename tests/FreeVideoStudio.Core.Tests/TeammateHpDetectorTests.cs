using System;
using System.Collections.Generic;
using System.IO;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class TeammateHpDetectorTests
{
    private const int W = TeammateHpDetector.AnalysisWidth;
    private const int H = TeammateHpDetector.AnalysisHeight;
    private static readonly ScanBox Team = new(10, 30, 120, 80);

    private static List<byte[]> Frames(bool movingScene, bool bars, int count = TeammateHpDetector.FrameCount, int seed = 7)
    {
        var rng = new Random(seed);
        var list = new List<byte[]>();
        for (int f = 0; f < count; f++)
        {
            var frame = new byte[W * H];
            for (int i = 0; i < frame.Length; i++) frame[i] = movingScene ? (byte)rng.Next(0, 256) : (byte)90;
            if (bars)
                for (int row = 0; row < 4; row++)
                    for (int y = Team.Y + 6 + row * 18; y < Team.Y + 14 + row * 18; y++)
                        for (int x = Team.X + 8; x < Team.X + 100; x++)
                            frame[y * W + x] = (byte)((x / 6) % 2 == 0 ? 230 : 30);
            list.Add(frame);
        }
        return list;
    }

    [Fact]
    public void SteadyBarsOverMovingGameplay_AreFound()
        => Assert.Equal(TeammatePresence.Found, TeammateHpDetector.Classify(Frames(true, true), W, H, Team, TeammateHpDetector.ReferenceBox));

    [Fact]
    public void MovingGameplayOnly_IsSolo()
        => Assert.Equal(TeammatePresence.Solo, TeammateHpDetector.Classify(Frames(true, false), W, H, Team, TeammateHpDetector.ReferenceBox));

    [Fact]
    public void StillScene_IsUnsure()
        => Assert.Equal(TeammatePresence.Unsure, TeammateHpDetector.Classify(Frames(false, true), W, H, Team, TeammateHpDetector.ReferenceBox));

    [Fact]
    public void TooFewFrames_IsUnsure()
        => Assert.Equal(TeammatePresence.Unsure, TeammateHpDetector.Classify(Frames(true, true, TeammateHpDetector.MinFrames - 1), W, H, Team, TeammateHpDetector.ReferenceBox));

    [Fact]
    public void ToAnalysis_ScalesTheSourceBox()
    {
        var b = TeammateHpDetector.ToAnalysis(new ScanBox(10, 836, 184, 122), 1920, 1080);
        Assert.Equal(new ScanBox(3, 278, 62, 42), b);
    }

    [Fact]
    public void SampleTimes_SpreadInsideTheVideo()
    {
        var t = TeammateHpDetector.SampleTimes(100);
        Assert.Equal(TeammateHpDetector.FrameCount, t.Count);
        Assert.True(t[0] > 0 && t[^1] < 100);
        Assert.Empty(TeammateHpDetector.SampleTimes(0));
    }

    [Fact]
    public void Cache_RemembersFoundAndSolo_NeverUnsure_AndKeysOnTheTeamBox()
    {
        string dir = Path.Combine(Path.GetTempPath(), "FvsTeamCache_" + Guid.NewGuid().ToString("N"));
        string video = Path.Combine(dir, "clip.mp4");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllBytes(video, new byte[] { 1, 2, 3 });
            var cache = new TeammateScanCache(dir);
            string key = TeammateScanCache.KeyFor(video, new ScanBox(1, 2, 3, 4))!;
            Assert.NotEqual(key, TeammateScanCache.KeyFor(video, new ScanBox(1, 2, 3, 5)));
            Assert.Null(cache.TryGet(key));
            cache.Store(key, TeammatePresence.Unsure);
            Assert.Null(cache.TryGet(key));
            cache.Store(key, TeammatePresence.Found);
            Assert.Equal(TeammatePresence.Found, new TeammateScanCache(dir).TryGet(key));
            Assert.Null(TeammateScanCache.KeyFor(Path.Combine(dir, "missing.mp4"), default));
        }
        finally { Directory.Delete(dir, true); }
    }
}
