using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class MergerMusicPreviewTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    [Fact]
    public void Merger_UsesTheSharedMusicPlayer_WithTheMainAppsSyncRules()
    {
        string music = Read("FreeVideoStudio.App", "VideoMergerWindow.MusicPreview.cs");
        Assert.Contains("private readonly Controls.MusicBedPreviewPlayer _mergerMusic = new() { KeepMusicDuringMeme = true };", music);
        Assert.Contains("_mergerMusic.UpdateOnOutputClock(plan,", music);
        Assert.DoesNotContain("LoadFileAsync", music);
        Assert.DoesNotContain("CurrentTime", music);
        Assert.Contains("_plan?.FreezeOutputWindows()", music);
        Assert.Contains("bool play = videoPlaying && !_previewMuted && !_musicIsStale && _musicResult != null && _clipLoadGraceTicks == 0;", music);
    }

    [Fact]
    public void MergerMemes_KeepTheMusicRunning_SilentOnlyUnderMemesThatStopIt()
    {
        string preview = Read("FreeVideoStudio.App", "VideoMergerWindow.EdlPreview.cs");
        Assert.DoesNotContain("MemeStarted += () => _ = StopMergerMusicPreview();", preview);
        Assert.Contains("if (_memePreview.IsActive) UpdateMergerMusicDuringMeme();", preview);
        Assert.Contains("Infrastructure.MemeMusicPreview.ActiveMemeStopsMusic(_plan?.MemePlacements, _memePreview?.ActiveMemeId)",
            Read("FreeVideoStudio.App", "VideoMergerWindow.MusicPreview.cs"));
    }

    [Fact]
    public void MergerFreezeSound_IsLeveledToTheClipItFreezes()
    {
        string preview = Read("FreeVideoStudio.App", "VideoMergerWindow.EdlPreview.cs");
        Assert.Contains("_freezeSound.PlayHold(step.HoldSec, MergerFreezeLoudnessPath(step.ClipIndex), MergerGameBalance(),", preview);
        Assert.Contains("if (clip.Effects.Freezes.Count > 0) VideoLoudnessCache.EnsureAsync(ffmpeg, clip.Path).Forget();", preview);
        Assert.Matches(new Regex(@"_plan = MergerPreviewPlan\.Build\(composite\);\s*_appliedSpeed = double\.NaN;\s*MeasureMergerFreezeLoudness\(edl\);"), preview);
    }

    [Fact]
    public void MusicVolumeChanges_ReachTheMergerMusic()
    {
        Assert.Contains("_mergerMusic.ApplyGain();", Read("FreeVideoStudio.App", "VideoMergerWindow.VolumeSync.cs"));
        Assert.Contains("ShutdownMergerMusicPreview();", Read("FreeVideoStudio.App", "VideoMergerWindow.axaml.cs"));
    }

    [Fact]
    public void LiveMusic_CarriesTheExportFades_AndTheFreezeDip_InOneFilter()
    {
        var plan = new List<MusicBedSegment> { new("a.mp3", 0, 40, 0), new("b.mp3", 0, 30, 40, 3, 1) };
        string fade = MusicBedPreviewPlayer.EnvelopeAf(plan, 0);
        Assert.StartsWith("@fvsfade:lavfi=graph=%", fade);
        Assert.Contains("clip((40-t)/7,0,1)", fade);
        string freeze = MusicBedPreviewPlayer.FreezeAf(plan, 0, new[] { (10.0, 11.0) });
        string both = MusicBedPreviewPlayer.JoinAf(fade, freeze);
        Assert.Equal(fade + "," + freeze, both);
        Assert.Equal(freeze, MusicBedPreviewPlayer.JoinAf("", freeze));
        Assert.Equal("", MusicBedPreviewPlayer.EnvelopeAf(plan, 5));
        string player = Read("FreeVideoStudio.App", "Controls", "MusicBedPreviewPlayer.cs");
        Assert.Contains("_wantedAf = JoinAf(EnvelopeAf(plan, segment, _leadFadeIn, _tailFadeOut), FreezeAf(plan, segment, frame.FreezeWindows, toBedClock));", player);
        Assert.Contains("_leadFadeIn = MusicPreviewEnvelope.LeadFadeIn(result.TimelineStartSeconds * 1000.0, trimStartMs);", player);
    }

    [Fact]
    public void MusicBedPlayer_WithoutMusic_NeverStartsAPlayer()
    {
        int made = 0;
        using var bed = new MusicBedPreviewPlayer(() => { made++; return new MpvIpcClient(); });
        bed.UpdateOnOutputClock(new List<MusicBedSegment> { new("a.mp3", 0, 10, 0) },
            new MusicPreviewFrame(0, 0, ms => ms / 1000.0, 1.0, true, false, true, false, null));
        Assert.Equal(0, made);
        Assert.False(bed.IsPlaying);
    }
}
