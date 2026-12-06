using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class MergerMutedPreviewSoundTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    [Fact]
    public void MutedMergerPreview_GivesTheFreezeSoundZeroGameBalance()
    {
        string src = Read("FreeVideoStudio.App", "VideoMergerWindow.EdlPreview.cs");
        Assert.Contains("private double MergerGameBalance() => _previewMuted ? 0.0 : _musicResult?.VideoVolume ?? 1.0;", src);
    }

    [Fact]
    public void ZeroGameBalance_MeansTheFreezeSoundIsNeverStarted()
    {
        Assert.Equal(0.0, Services.FreezeSoundPreview.OutputVolume(0.0));
        string preview = Read("FreeVideoStudio.App", "Services", "FreezeSoundPreview.cs");
        Assert.Matches(new Regex(@"if \(durationSec <= 0\.01 \|\| volume01 <= 0\) return;"), preview);
    }

    [Fact]
    public void TakingManualControl_ReappliesTheFreezeSoundBalance()
    {
        string src = Read("FreeVideoStudio.App", "VideoMergerWindow.axaml.cs");
        Assert.Matches(new Regex(@"_previewMuted = false;\s*_videoHost\?\.IpcClient\?\.SetPropertyAsync\(""mute"", ""no""\)\.Forget\(\);\s*_freezeSound\.SetGameBalance\(MergerGameBalance\(\)\);"), src);
    }

    [Fact]
    public void MusicAndAiVoice_AlsoStaySilentWhileTheMergerPreviewIsMuted()
    {
        Assert.Contains("bool play = videoPlaying && !_previewMuted && !_musicIsStale", Read("FreeVideoStudio.App", "VideoMergerWindow.MusicPreview.cs"));
        Assert.Contains("_mergerNarration.Update(!playing || _previewMuted,", Read("FreeVideoStudio.App", "VideoMergerWindow.NarrationPreview.cs"));
    }
}
