using System;
using System.IO;
using System.Linq;
using FreeVideoStudio.App;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiAudit15Tests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(RepoRoot.SourcePath(new[] { "src", "FreeVideoStudio.App" }.Concat(parts).ToArray()));

    [Fact]
    public void AiButtons_AllCarryTheSameAiIcon()
    {
        Assert.Contains("Classes=\"Success AiFeature\" Content=\"GENERATE CAPTIONS\"", Src("Controls", "AiCommentaryDialogWindow.axaml"));
        Assert.Contains("Classes=\"Success AiFeature\" Content=\"PROCEED\"", Src("Controls", "AiSubjectPickerWindow.axaml"));
        Assert.Contains("Name=\"TestAndSaveBtn\" Grid.Column=\"2\" Classes=\"Success AiFeature\"", Src("Controls", "AiSetupWizardWindow.axaml"));
        string settings = Src("Controls", "SettingsWindow.axaml");
        Assert.Contains("Name=\"AiAccountsBtn\" Grid.Column=\"1\" Classes=\"Secondary AiFeature\"", settings);
        Assert.Contains("Name=\"AiAddKeyBtn\" Grid.Column=\"2\" Classes=\"Primary AiFeature\"", settings);
        Assert.Contains("start.Classes.Add(\"AiFeature\")", Src("Controls", "AiZoomStartWindow.cs"));
        Assert.Contains("AiIcon.Make(", Src("MainWindow.AiElimination.cs"));
        Assert.Contains("AiIcon.Make(", Src("GranularSpeedEditorWindow.axaml.cs"));
        Assert.Equal("AiFeature", AiIcon.ButtonClass);
        Assert.DoesNotContain("✨", AiCaptionReviewWindow.WriteNewLabel);
        Assert.DoesNotContain("🔊", AiCaptionReviewWindow.AskVoiceLabel);
    }

    [Fact]
    public void OverGameSound_OpensTheReviewListWithoutAnExtraQuestion()
    {
        string src = Src("GranularSpeedEditorWindow.AiCommentary.cs");
        Assert.DoesNotContain("Review Over Game Sound?", src);
        Assert.Contains("NotifyError(OverSoundNotice)", src);
        Assert.Contains("KEEP", GranularSpeedEditorWindow.OverSoundNotice);
    }

    [Fact]
    public void Pacing_TalksTheViewerThrough_WithoutSpam()
    {
        Assert.Equal(4.0, CommentaryPacing.MinGapSec(CommentaryChattiness.Normal));
        Assert.Equal(2.5, CommentaryPacing.MinGapSec(CommentaryChattiness.Busy));
        Assert.Equal(9.0, CommentaryPacing.MinGapSec(CommentaryChattiness.Quiet));
        Assert.Equal(1.5, CommentaryEditorial.SameIdeaSec);
        Assert.Contains("Talk the viewer through the video", Src("Services", "AiCommentaryPrompts.cs"));
    }

    [Fact]
    public void Provenance_TellsAiLinesFromUserChanges()
    {
        var before = new CaptionTrack(Lines: [new CaptionLine(1, 1, 3, "Going in."), new CaptionLine(2, 5, 7, "Nice shot."), new CaptionLine(3, 9, 11, "Reloading.")]);
        var after = before with
        {
            Lines = [new CaptionLine(1, 1, 3, "Going in."), new CaptionLine(2, 5.5, 7.5, "Great shot!"), new CaptionLine(4, 12, 14, "My own line")],
        };
        var log = AiCaptionReviewWindow.Provenance(before, after);
        Assert.Contains(log, l => l.StartsWith("#1 ") && l.Contains(" AI: \"Going in.\""));
        Assert.Contains(log, l => l.StartsWith("#2 ") && l.Contains("TEXT EDITED BY USER") && l.Contains("TIME MOVED BY USER") && l.Contains("AI wrote: \"Nice shot.\""));
        Assert.Contains(log, l => l.StartsWith("#4 ") && l.Contains("ADDED BY USER"));
        Assert.Contains(log, l => l.StartsWith("#3 ") && l.Contains("DELETED BY USER"));
    }

    [Fact]
    public void ReviewWindow_TypedTimes_RoundTrip()
    {
        Assert.Equal("1:05.5", AiCaptionReviewWindow.ClockText(65.5));
        Assert.Equal("0:00.0", AiCaptionReviewWindow.ClockText(-2));
        Assert.Equal("1:00.0", AiCaptionReviewWindow.ClockText(59.97));
        Assert.True(EditCaptionDialogWindow.TryParseTime(AiCaptionReviewWindow.ClockText(83.2), out double back));
        Assert.Equal(83.2, back, 3);
    }

    [Fact]
    public void ReviewWindow_SoundChoices_DefaultOff_AndAreRemembered()
    {
        var s = new AppSettings();
        Assert.False(s.AiVoiceDuckLast);
        Assert.False(s.AiVoiceCarveLast);
        var track = new CaptionTrack(Voice: CaptionVoice.Female);
        var remembered = AiCaptionReviewWindow.WithRememberedSound(track, true, false);
        Assert.True(remembered.DuckUnderVoice);
        Assert.False(remembered.CarveUnderVoice);
        Assert.Equal(150, AiCaptionReviewWindow.VolumePercent(CaptionTrack.DefaultVoiceVolume));
        string src = Src("Controls", "AiCaptionReviewWindow.cs");
        Assert.Contains("x.AiVoiceDuckLast = duck; x.AiVoiceCarveLast = carve;", src);
        Assert.Contains("footer.Children.Add(_soundPanel);", src);
        Assert.Contains("IsVisible = Speaks,", src);
    }
}
