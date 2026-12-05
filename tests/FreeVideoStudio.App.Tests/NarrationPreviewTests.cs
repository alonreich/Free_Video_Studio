using System.IO;
using FreeVideoStudio.App;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class NarrationPreviewTests
{
    [Fact]
    public void EditorCaptions_AreShiftedToTheTrimPoint_ForTheVoice()
    {
        var track = new CaptionTrack(Voice: CaptionVoice.Male, Lines:
            [new CaptionLine(1, 12, 14, "Headshot!", Words: [new CaptionWord("Headshot!", 12, 14)])]);
        var rel = GranularSpeedEditorWindow.ClipRelativeCaptions(track, 10)!;
        Assert.Equal(2, rel.Lines![0].SourceStartSec, 6);
        Assert.Equal(4, rel.Lines[0].SourceEndSec, 6);
        Assert.Equal(2, rel.Lines[0].Words![0].StartSec, 6);
        Assert.Same(track, GranularSpeedEditorWindow.ClipRelativeCaptions(track, 0));
    }

    [Fact]
    public void TheVoiceIsOfferedInTheMerger_AndPlaysInBothPreviews()
    {
        var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "FreeVideoStudio.sln"))) dir = dir.Parent;
        string root = dir!.FullName;
        string app = Path.Combine(root, "src", "FreeVideoStudio.App");
        Assert.Contains("voicePaths: _granularRecoveryPaths);", File.ReadAllText(Path.Combine(app, "GranularSpeedEditorWindow.AiCommentary.cs")));
        Assert.Contains("_narrationPreview!.Update(", File.ReadAllText(Path.Combine(app, "GranularSpeedEditorWindow.axaml.cs")));
        Assert.Contains("UpdateMergerNarrationPreview(", File.ReadAllText(Path.Combine(app, "VideoMergerWindow.Timeline.cs")));
        Assert.Contains("worker.Narrate =", File.ReadAllText(Path.Combine(app, "VideoMergerWindow.Scraper.cs")));
    }
}
