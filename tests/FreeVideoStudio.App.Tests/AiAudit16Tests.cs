using System;
using System.IO;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiAudit16Tests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(RepoRoot.SourcePath(new[] { "src", "FreeVideoStudio.App" }.Concat(parts).ToArray()));

    private static CaptionLine Line(int id, double s, double e, string text)
        => new(id, s, e, text, Words: CaptionTimeline.DistributeWords(text, s, e));

    private static CaptionTrack Track(CaptionVoice voice = CaptionVoice.Off) => new(
        Lines: new[] { Line(1, 2, 4, "Storm is closing"), Line(2, 6, 8, "Clean shot"), Line(3, 12, 14, "Victory") },
        Voice: voice);

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Button Btn(Window w, string startsWith)
        => w.GetLogicalDescendants().OfType<Button>().First(b => (b.Content as string ?? "").StartsWith(startsWith, StringComparison.Ordinal));

    private static T Named<T>(Window w, string name) where T : Control
        => w.GetLogicalDescendants().OfType<T>().First(c => AutomationProperties.GetName(c) == name);

    [Fact]
    public void ThrowAway_AsksForNewAiCaptionsAndForChangedKeptCaptions()
    {
        Assert.Equal(AiCaptionReviewWindow.NewThrowAwayText, AiCaptionReviewWindow.ThrowAwayQuestion(editingKept: false, changed: false));
        Assert.Equal(AiCaptionReviewWindow.EditedThrowAwayText, AiCaptionReviewWindow.ThrowAwayQuestion(editingKept: true, changed: true));
        Assert.Null(AiCaptionReviewWindow.ThrowAwayQuestion(editingKept: true, changed: false));
    }

    [AvaloniaFact]
    public void ThrowAway_KeepEditing_LeavesTheListOpen()
    {
        var host = new AiCaptionReviewTests.FakeHost { ConfirmAnswer = false };
        var w = new AiCaptionReviewWindow(host, Track());
        Click(Btn(w, AiCaptionReviewWindow.DiscardLabel));
        Assert.Equal(1, host.Confirms);
        Assert.Null(host.Finished);
        host.ConfirmAnswer = true;
        Click(Btn(w, AiCaptionReviewWindow.DiscardLabel));
        Assert.False(host.Finished!.Value.Accept);
    }

    [AvaloniaFact]
    public void CancelMyChanges_WithoutChanges_DoesNotAsk()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track(), writeNew: () => { });
        Click(Btn(w, AiCaptionReviewWindow.CancelEditLabel));
        Assert.Equal(0, host.Confirms);
        Assert.False(host.Finished!.Value.Accept);
    }

    [Fact]
    public void PlayLine_PausesAfterTheLine_AndForgetsWhenTheUserSeeksAway()
    {
        Assert.Equal((false, false, false), AiCaptionReviewWindow.StopCheck(0.5, 6, 8.3, false));
        Assert.Equal((false, false, true), AiCaptionReviewWindow.StopCheck(6.0, 6, 8.3, false));
        Assert.Equal((true, true, true), AiCaptionReviewWindow.StopCheck(8.4, 6, 8.3, true));
        Assert.Equal((false, true, true), AiCaptionReviewWindow.StopCheck(1.0, 6, 8.3, true));
        Assert.Equal((false, true, true), AiCaptionReviewWindow.StopCheck(20, 6, 8.3, true));
    }

    [AvaloniaFact]
    public void RowPlay_StartsAtTheLine_AndSpaceTogglesPlay()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track());
        Click(Btn(w, "▶ 2"));
        Assert.Equal(6, host.PlayedFrom);
        w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
        Assert.Equal(1, host.Toggles);
    }

    [AvaloniaFact]
    public void TimeBox_ArrowKeys_StepByATenth()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track());
        var start = Named<TextBox>(w, "Start time of line 2");
        start.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
        var moved = host.Previews[^1].Lines!.Single(l => l.Id == 2);
        Assert.Equal(6.1, moved.SourceStartSec, 3);
        Assert.Equal(8.1, moved.SourceEndSec, 3);
        var end = Named<TextBox>(w, "End time of line 2");
        end.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, KeyModifiers = KeyModifiers.Shift });
        Assert.Equal(7.6, host.Previews[^1].Lines!.Single(l => l.Id == 2).SourceEndSec, 3);
    }

    [AvaloniaFact]
    public void Rows_GroupMoveButtonsByTheTimeTheyChange_AndNameThem()
    {
        var w = new AiCaptionReviewWindow(new AiCaptionReviewTests.FakeHost(), Track());
        foreach (string name in new[] { "Move line 1 earlier", "Move line 1 later", "Make line 1 shorter", "Make line 1 longer", "Delete line 1", "Move line 1 to the play position" })
        {
            var b = Named<Button>(w, name);
            Assert.True(b.MinWidth >= 24 && b.MinHeight >= 24, name);
        }
        Assert.IsType<StackPanel>(Named<TextBox>(w, "Start time of line 1").Parent);
    }

    [AvaloniaFact]
    public void VoiceAndLook_ChangeWithoutAskingTheAi_AndUndo()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track(CaptionVoice.Female));
        var large = w.GetLogicalDescendants().OfType<RadioButton>().First(r => AutomationProperties.GetName(r) == "Size Large");
        large.IsChecked = true;
        Assert.Equal(CaptionSize.Large, host.Previews[^1].Size);
        var off = w.GetLogicalDescendants().OfType<RadioButton>().First(r => AutomationProperties.GetName(r) == "Voice Off");
        off.IsChecked = true;
        Assert.Equal(CaptionVoice.Off, host.Previews[^1].Voice);
        Assert.False(Btn(w, AiCaptionReviewWindow.AskVoiceLabel).IsVisible);
        Click(Btn(w, AiCaptionReviewWindow.UndoLabel));
        Assert.Equal(CaptionVoice.Female, host.Previews[^1].Voice);
        Assert.True(w.GetLogicalDescendants().OfType<RadioButton>().First(r => AutomationProperties.GetName(r) == "Voice Female").IsChecked);
        Click(Btn(w, AiCaptionReviewWindow.KeepLabel));
        Assert.Empty(host.Asked);
        Assert.Equal(CaptionSize.Large, host.Finished!.Value.Track.Size);
    }

    [AvaloniaFact]
    public void VoiceRow_IsHiddenWhenTheVoicePackIsNotReady()
    {
        var w = new AiCaptionReviewWindow(new AiCaptionReviewTests.FakeHost { VoiceReady = false }, Track());
        Assert.DoesNotContain(w.GetLogicalDescendants().OfType<RadioButton>(), r => (AutomationProperties.GetName(r) ?? "").StartsWith("Voice ", StringComparison.Ordinal));
        Assert.Contains(w.GetLogicalDescendants().OfType<RadioButton>(), r => AutomationProperties.GetName(r) == "Place Upper");
    }

    [AvaloniaFact]
    public void EditorVolume_And_TimelineEdits_ReachTheOpenList()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track(CaptionVoice.Male));
        w.SetVolumeFromHost(0.8);
        Assert.Equal(0.8, w.Track.VoiceVolume, 3);
        var box = w.GetLogicalDescendants().OfType<TextBox>().First(b => AutomationProperties.GetName(b) == "Words of line 3");
        box.Text = "Victory royale";
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Assert.Equal(0.8, host.Previews[^1].VoiceVolume, 3);
        var moved = CaptionReviewEdits.Move(w.Track, 1, 1, 0, 15);
        w.ApplyFromHost(moved, "moved on the timeline");
        Assert.Equal(3, w.Track.Lines!.Single(l => l.Id == 1).SourceStartSec, 3);
        Click(Btn(w, AiCaptionReviewWindow.UndoLabel));
        Assert.Equal(2, w.Track.Lines!.Single(l => l.Id == 1).SourceStartSec, 3);
    }

    [Fact]
    public void AskStop_CancelsTheVoiceCheck()
    {
        var src = Src("Controls", "AiCaptionReviewWindow.cs");
        Assert.Contains("if (_askCts != null) { _askCts.Cancel(); return; }", src);
        Assert.Contains("_askBtn.Content = StopAskLabel;", src);
    }

    [AvaloniaFact]
    public void EditDialog_UsesClockTimes_LineNumbers_AndWarnsAboutLongLines()
    {
        var line = Line(9, 65.5, 66.5, "one two three four five six seven eight nine ten");
        var dlg = new EditCaptionDialogWindow(line, 0, 120, number: 2, speaks: true);
        var boxes = dlg.GetLogicalDescendants().OfType<TextBox>().ToList();
        Assert.Equal("1:05.5", boxes.First(b => b.Name == "StartTimeBox").Text);
        Assert.Equal("1:06.5", boxes.First(b => b.Name == "EndTimeBox").Text);
        Assert.Equal("Edit caption line 2", dlg.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Name == "DialogTitleText").Text);
        var note = dlg.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Name == "VoiceNoteText");
        Assert.True(note.IsVisible);
        Assert.Contains("Too many words", note.Text);
        var silent = new EditCaptionDialogWindow(line, 0, 120, number: 2, speaks: false);
        Assert.False(silent.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Name == "VoiceNoteText").IsVisible);
        Assert.Contains("0:02.0", EditCaptionDialogWindow.Validate("1", "3", "hi", minSec: 2, maxSec: 60).Problem);
    }

    [Fact]
    public void CaptionNumbers_FollowTimeOrder()
    {
        var t = new CaptionTrack(Lines: new[] { Line(7, 10, 11, "b"), Line(3, 1, 2, "a") });
        Assert.Equal(1, GranularSpeedEditorWindow.CaptionNumber(t, 3));
        Assert.Equal(2, GranularSpeedEditorWindow.CaptionNumber(t, 7));
        Assert.Equal(0, GranularSpeedEditorWindow.CaptionNumber(t, 99));
    }

    [Fact]
    public void Lane_EditsTheCaptionsBeingChecked_AndWarnsAboutOverlaps()
    {
        string lane = Src("GranularSpeedEditorWindow.CaptionsLane.cs");
        Assert.Contains("var laneTrack = SpeakingTrack;", lane);
        Assert.Contains("_captionReview?.ApplyFromHost(next, message);", lane);
        Assert.Contains("NotifyError(OverlapNotice)", lane);
        Assert.DoesNotContain("_edit.CaptionTrack = track with { Lines = updatedLines }", lane);
        Assert.Contains("RedrawCaptionsLane();", Src("GranularSpeedEditorWindow.CaptionReview.cs"));
    }

    [Fact]
    public void Lane_Keyboard_Handles_LiveTime_AndThemeColors()
    {
        string lane = Src("GranularSpeedEditorWindow.CaptionsLane.cs");
        Assert.Contains("HandleCaptionKey(captionId, e.Key, e.KeyModifiers)", Src("GranularSpeedEditorWindow.axaml.cs"));
        Assert.Contains("\"12,*,12\" : \"10,*,10\"", lane);
        Assert.Contains("ShowCaptionDragTime();", lane);
        Assert.DoesNotContain("#f59e0b", lane);
        Assert.DoesNotContain("Color.FromArgb(", lane);
        Assert.Contains("\"AppWarningBrush\"", lane);
    }

    [Fact]
    public void Rewrite_ExplainsWhyItCannotRunNow()
    {
        string lane = Src("GranularSpeedEditorWindow.CaptionsLane.cs");
        Assert.Contains("Notify(WaitForAiNotice)", lane);
        Assert.Contains("Notify(FinishListFirstNotice)", Src("GranularSpeedEditorWindow.History.cs"));
    }

    [Fact]
    public void EditorVolume_IsUndoable_SavedAndSentToTheList()
    {
        string vol = Src("GranularSpeedEditorWindow.VoiceVolume.cs");
        Assert.Contains("PushUndo(\"AI voice volume\", VoiceVolumeUndoKey);", vol);
        Assert.Contains("ScheduleGranularRecoverySave();", vol);
        Assert.Contains("_captionReview?.SetVolumeFromHost(volume);", vol);
        Assert.Contains("WantNarrationPreview();", Src("GranularSpeedEditorWindow.History.cs"));
    }

    [Fact]
    public void OneNamePerAction_AcrossTheCaptionScreens()
    {
        string xaml = Src("GranularSpeedEditorWindow.axaml");
        Assert.Contains("Content=\"✔ KEEP\"", xaml);
        Assert.Contains("Content=\"✖ Throw away\"", xaml);
        Assert.Contains("Content=\"✏ Check captions\"", xaml);
        Assert.DoesNotContain("APPLY CAPTIONS", xaml);
        Assert.DoesNotContain("100% is the voice as made", xaml);
        Assert.Equal("Check captions", AiCaptionReviewWindow.WindowTitle);
        Assert.StartsWith("✔ KEEP", AiCaptionReviewWindow.KeepLabel);
        Assert.Equal("✖ Throw away", AiCaptionReviewWindow.DiscardLabel);
        string ai = Src("GranularSpeedEditorWindow.AiCommentary.cs");
        string lane = Src("GranularSpeedEditorWindow.CaptionsLane.cs");
        foreach (string old in new[] { "Commentary Still Running", "writing your commentary", "Check & Edit Lines", "\"Discard\"" })
            Assert.DoesNotContain(old, ai);
        foreach (string old in new[] { "regenerate with AI", "Regeneration Failed", "Cross-Clip Caption", "Caption #", "line #{lineId} deleted", "for this block" })
            Assert.DoesNotContain(old, lane);
        Assert.DoesNotContain("Commentary", Src("Controls", "EditCaptionDialogWindow.axaml"));
        Assert.DoesNotContain("(seconds)", Src("Controls", "EditCaptionDialogWindow.axaml"));
        Assert.DoesNotContain("generating commentary", Src("Controls", "AiCommentaryDialogWindow.axaml"));
    }

    [Fact]
    public void ListWording_IsShortAndPointsAtRealButtons()
    {
        Assert.True(AiCaptionReviewWindow.HelpLine.Length <= 60);
        Assert.DoesNotContain("(", AiCaptionReviewWindow.DuckLabel);
        Assert.DoesNotContain("EQ", AiCaptionReviewWindow.CarveLabel);
        Assert.Contains(AiCaptionReviewWindow.AddLabel, AiCaptionReviewWindow.CountText(0, 0));
        Assert.Contains("150%", AiCaptionReviewWindow.VolumeTip);
        Assert.DoesNotContain("\"Longer\"", AiCaptionReviewWindow.VoiceWarning("one two three four five six seven", 0, 1, true));
    }
}
