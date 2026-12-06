using System;
using System.IO;
using System.Linq;
using FreeVideoStudio.App.Infrastructure;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class EditorAudioFidelityBadgeTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    [Fact]
    public void MusicCountsAsDucking_OnlyWhenDuckingOrCarvingIsOn()
    {
        Assert.False(WindowFidelityBadge.MusicDucks(null));
        Assert.False(WindowFidelityBadge.MusicDucks(new MusicWizardResult { EnableDucking = false, EnableCarving = false }));
        Assert.True(WindowFidelityBadge.MusicDucks(new MusicWizardResult { EnableDucking = true, EnableCarving = false }));
        Assert.True(WindowFidelityBadge.MusicDucks(new MusicWizardResult { EnableDucking = false, EnableCarving = true }));
    }

    [Theory]
    [InlineData("GranularSpeedEditorWindow.axaml.cs", "\"Speed Editor\", () => _videoHost, SpeedEditorFidelityInputs)")]
    [InlineData("VoiceOverWindow.axaml.cs", "\"Voice-over Studio\", () => _videoHost, VoiceStudioFidelityInputs)")]
    [InlineData("VideoMergerWindow.Preview.cs", "\"Video Merger\", () => _videoHost, MergerFidelityInputs)")]
    public void EveryEditorWithLivePlayers_ShowsTheBadge(string file, string start)
        => Assert.Contains("Infrastructure.WindowFidelityBadge.Start(this, " + start, Read("FreeVideoStudio.App", file));

    [Fact]
    public void EditorsReport_DuckingAndLimiter_TheMergerAlsoClipAndMemeLevels()
    {
        foreach (var file in new[] { "GranularSpeedEditorWindow.axaml.cs", "VoiceOverWindow.axaml.cs" })
        {
            string src = Read("FreeVideoStudio.App", file);
            Assert.Contains("MusicDuckingNotPreviewed = Infrastructure.WindowFidelityBadge.MusicDucks(_previewLayers.Music),", src);
            Assert.Contains("LimiterNotPreviewed = Infrastructure.WindowFidelityBadge.LimiterWanted(),", src);
        }
        string merger = Read("FreeVideoStudio.App", "VideoMergerWindow.Preview.cs");
        Assert.Contains("MusicDuckingNotPreviewed = Infrastructure.WindowFidelityBadge.MusicDucks(_musicResult),", merger);
        Assert.Contains("LimiterNotPreviewed = Infrastructure.WindowFidelityBadge.MergerLimiterWanted(),", merger);
        Assert.Contains("ClipLevelsNotPreviewed = Infrastructure.WindowFidelityBadge.MergerClipMatchWanted() && _timeline.Clips.Count(c => ClipHasAudio(c.Path)) > 1,", merger);
        Assert.Contains("MemeLevelsNotPreviewed = memes.Any(m => m.PlaySound && !FreeVideoStudio.Core.Media.MemePlacement.IsStillImageFile(m.FilePath)),", merger);
    }

    [Fact]
    public void Badge_StopsRefreshingWhenTheWindowCloses()
    {
        string helper = Read("FreeVideoStudio.App", "Infrastructure", "WindowFidelityBadge.cs");
        Assert.Contains("owner.Closed += (_, _) => _timer.Stop();", helper);
        Assert.Contains("if (host == null || inputs == null) { _badge.Hide(); return; }", helper);
    }
}
