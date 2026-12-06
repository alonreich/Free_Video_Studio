using System;
using System.IO;
using System.Linq;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class MergerMemeMusicTests
{
    private static string Source(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { AudioTempoFilterBuilderTests.FindRepoRoot() }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    private static MergeEdl Edl(params EdlMeme[] memes) => new()
    {
        Clips = new[]
        {
            new EdlClip { Path = @"C:\c\a.mp4", DurationUs = 10_000_000, Effects = new EdlEffects { Freezes = new[] { new EdlFreeze(2_000_000, 1.0) } } },
            new EdlClip { Path = @"C:\c\b.mp4", DurationUs = 10_000_000, Effects = new EdlEffects { Memes = memes } },
        },
    };

    [Theory]
    [InlineData(@"C:\m\boom.mp4", null, false)]
    [InlineData(@"C:\m\face.png", null, true)]
    [InlineData(@"C:\m\boom.mp4", true, true)]
    [InlineData(@"C:\m\face.png", false, false)]
    public void MergerMeme_UsesTheMainAppRule_PicturesContinueVideosStop_UnlessTheUserChose(string path, bool? chosen, bool keeps)
    {
        var m = new EdlMeme("m", path, EdlMemePlacement.Mid, 1_000_000, 2.0, MusicContinues: chosen);
        Assert.Equal(keeps, m.MusicKeepsPlaying);
        Assert.Equal(new MemePlacement(path, 1, 2, "m", MusicContinues: chosen).MusicKeepsPlaying, m.MusicKeepsPlaying);
    }

    [Fact]
    public void TheSwitch_SurvivesSavingAndReopeningTheMerge()
    {
        var edl = Edl(new EdlMeme("m1", @"C:\m\face.png", EdlMemePlacement.Mid, 4_000_000, 3.0, MusicContinues: false));
        var back = MergeEdl.FromJson(edl.ToJson())!;
        Assert.False(back.Clips[1].Effects.Memes.Single().MusicContinues);
        Assert.Null(MergeEdl.FromJson(Edl(new EdlMeme("m2", @"C:\m\boom.mp4", EdlMemePlacement.Mid, 4_000_000, 2.0)).ToJson())!
            .Clips[1].Effects.Memes.Single().MusicContinues);
    }

    [Fact]
    public void TheSwitch_SurvivesTheSpeedEditorRoundTrip()
    {
        var edl = Edl();
        var src = MergeEditorSource.Build(CompositeTimeline.Build(edl));
        var st = new MergeEditorState(Array.Empty<SpeedSegment>(), -1, 1, Array.Empty<CutRange>(),
            new[]
            {
                new MemePlacement(@"C:\m\face.png", 14.0, 3, "stop", MusicContinues: false),
                new MemePlacement(@"C:\m\boom.mp4", 17.0, 1, "keep", MusicContinues: true),
            }, 1.0);
        var back = src.FromEditor(st, edl);
        var memes = back.Clips.SelectMany(c => c.Effects.Memes).ToDictionary(m => m.Id);
        Assert.False(memes["stop"].MusicContinues);
        Assert.True(memes["keep"].MusicContinues);
        var shown = MergeEditorSource.Build(CompositeTimeline.Build(back)).ToEditor(back).Memes.ToDictionary(m => m.Id);
        Assert.False(shown["stop"].MusicContinues);
        Assert.True(shown["keep"].MusicContinues);
    }

    [Fact]
    public void StopWindows_AreTheStopMemesOnTheOutputClock_AndThePreviewSeesTheSameSwitch()
    {
        var plan = MergerPreviewPlan.Build(CompositeTimeline.Build(Edl(
            new EdlMeme("stop", @"C:\m\boom.mp4", EdlMemePlacement.Mid, 3_000_000, 2.0),
            new EdlMeme("keep", @"C:\m\face.png", EdlMemePlacement.Mid, 7_000_000, 4.0))));
        var stopStep = plan.Steps.Single(s => s.Kind == PreviewStepKind.Meme && s.Meme!.Id == "stop");
        var windows = plan.MemeMusicStopWindows();
        Assert.Single(windows);
        Assert.Equal(stopStep.OutputStartSec, windows[0].Start, 9);
        Assert.Equal(stopStep.OutputStartSec + stopStep.HoldSec, windows[0].End, 9);
        Assert.False(plan.MemePlacements.Single(m => m.Id == "stop").MusicKeepsPlaying);
        Assert.True(plan.MemePlacements.Single(m => m.Id == "keep").MusicKeepsPlaying);
    }

    [Fact]
    public void FreezeWindows_AreTheFreezeHoldsOnTheOutputClock()
    {
        var plan = MergerPreviewPlan.Build(CompositeTimeline.Build(Edl()));
        var hold = plan.Steps.Single(s => s.Kind == PreviewStepKind.Freeze);
        var w = plan.FreezeOutputWindows().Single();
        Assert.Equal((hold.OutputStartSec, hold.OutputStartSec + hold.HoldSec), w);
    }

    [Fact]
    public void MusicGate_IsSilentUnderAStopMeme_AndFullElsewhere()
    {
        var windows = new[] { (10.0, 12.0) };
        Assert.Equal(1.0, MemeMusicStop.PulseAt(11.0, windows), 9);
        Assert.Equal(0.0, MemeMusicStop.PulseAt(9.0, windows), 9);
        Assert.Equal(0.0, MemeMusicStop.PulseAt(12.5, windows), 9);
    }

    [Fact]
    public void MergerExport_PassesTheMemeStopAndFreezeDipToTheMusicMix()
    {
        string worker = Source("src", "FreeVideoStudio.Core", "Media", "MergerWorker.cs");
        Assert.Contains("string? memeStopPulse = MemeMusicStop.Pulse(memeStopWindows);", worker);
        Assert.Contains("FreezeSoundEffect.MusicDipPulse(outputPlan.FreezeOutputWindows())", worker);
        Assert.Contains("freezeMusicDipPulse: freezeDipPulse,", worker);
        Assert.Contains("memeStopMusicPulse: memeStopPulse", worker);
        Assert.Contains("canvasW: canvasW, canvasH: canvasH, freezeVideoLufs: freezeLufs[i], inputChannels: fileChannels[i]);", worker);
        Assert.Contains("freezeLufs[i] = await VideoLoudnessCache.EnsureAsync(_ffmpegPath, InputFiles[i])", worker);
        Assert.Contains("cuts: cuts, freezeVideoLufs: freezeVideoLufs);", Source("src", "FreeVideoStudio.Core", "Media", "MergeClipGraph.cs"));
    }

    [Fact]
    public void MusicMix_WithTheStopPulse_GatesTheMusicBeforeTheMix()
    {
        var tracks = new System.Collections.Generic.List<MusicTrack> { new("song.mp3", 0, 30) };
        var (chain, _) = AudioFilterChain.Build(new System.Text.Json.Nodes.JsonObject(), 0, 30, 1.0, false, 0, null, 48000, tracks, 1, 30, "[a]",
            freezeMusicDipPulse: FreezeSoundEffect.MusicDipPulse(new[] { (2.0, 3.0) }),
            memeStopMusicPulse: MemeMusicStop.Pulse(new[] { (10.0, 12.0) }));
        string g = string.Join(";", chain);
        Assert.Contains("[a_bg_meme_stop]", g);
        Assert.Contains("[a_bg_freeze_dip]", g);
    }
}
