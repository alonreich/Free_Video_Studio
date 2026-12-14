using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Editing;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Undo;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiAudit17Tests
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
    public void CaptionChanges_MakeTheEditorAskBeforeClosing()
    {
        var session = new GranularEditSession("C:\\test\\clip.mp4", 0, 10000, new GranularHistoryParking());
        session.CaptionTrack = Track();
        session.MarkOpened();
        Assert.False(session.IsDirty);
        session.CaptionTrack = CaptionReviewEdits.Move(Track(), 1, 1, 0, 15);
        Assert.True(session.CaptionsChanged);
        Assert.True(session.IsDirty);
        string code = Src("GranularSpeedEditorWindow.axaml.cs");
        Assert.Contains("(_edit.IsDirty || _isAiCommentaryPreviewing)", code);
        Assert.Contains("DiscardCaptionsOnCloseMessage", code);
    }

    [AvaloniaFact]
    public void EditorUndo_DuringTheCheck_GoesToTheList()
    {
        string history = Src("GranularSpeedEditorWindow.History.cs");
        Assert.Contains("if (RouteUndoToCaptionCheck(redo: false)) return;", history);
        Assert.Contains("if (RouteUndoToCaptionCheck(redo: true)) return;", history);
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track());
        w.UndoFromHost();
        Assert.Equal(3, w.Track.Lines!.Count);
        Click(Named<Button>(w, "Delete line 2"));
        Assert.Equal(2, w.Track.Lines!.Count);
        w.UndoFromHost();
        Assert.Equal(3, w.Track.Lines!.Count);
    }

    [AvaloniaFact]
    public void TypedWords_SurviveTimelineEdits_AndHostClose()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track());
        Named<TextBox>(w, "Words of line 3").Text = "Victory royale";
        w.ApplyFromHost(CaptionReviewEdits.Move(w.Track, 1, 1, 0, 15), "moved on the timeline");
        Assert.Equal("Victory royale", w.Track.Lines!.Single(l => l.Id == 3).Text);
        Assert.Equal(3, w.Track.Lines!.Single(l => l.Id == 1).SourceStartSec, 3);
        Assert.Equal("Victory royale", host.Previews[^1].Lines!.Single(l => l.Id == 3).Text);

        Named<TextBox>(w, "Words of line 2").Text = "My typing";
        w.ApplyFromHost(CaptionReviewEdits.SetText(w.Track, 2, "AI rewrite"), "rewritten");
        Assert.Equal("AI rewrite", w.Track.Lines!.Single(l => l.Id == 2).Text);

        Named<TextBox>(w, "Words of line 1").Text = "Typed before close";
        w.CloseFromHost();
        Assert.Equal("Typed before close", host.Previews[^1].Lines!.Single(l => l.Id == 1).Text);
    }

    [AvaloniaFact]
    public async Task BarKeep_RunsTheSameKeepAsTheList()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track(CaptionVoice.Female));
        Named<TextBox>(w, "Words of line 2").Text = "Zapotron got me";
        await w.KeepFromHostAsync();
        Assert.Single(host.Asked);
        Assert.True(host.Finished!.Value.Accept);
        Assert.Equal("Zapotron got me", host.Finished!.Value.Track.Lines!.Single(l => l.Id == 2).Text);

        var emptyHost = new AiCaptionReviewTests.FakeHost();
        var empty = new AiCaptionReviewWindow(emptyHost, new CaptionTrack(Lines: Array.Empty<CaptionLine>()));
        await empty.KeepFromHostAsync();
        Assert.Null(emptyHost.Finished);
        Assert.Contains("KeepFromBarAsync", Src("GranularSpeedEditorWindow.AiCommentary.cs"));
    }

    [AvaloniaFact]
    public void ReopenedList_CancelMyChanges_AsksWhenEarlierEditsExist()
    {
        var host = new AiCaptionReviewTests.FakeHost { ConfirmAnswer = false };
        var kept = Track();
        var edited = CaptionReviewEdits.SetText(kept, 2, "Edited before");
        var w = new AiCaptionReviewWindow(host, edited, writeNew: () => { }, baseline: kept);
        Click(Btn(w, AiCaptionReviewWindow.CancelEditLabel));
        Assert.Equal(1, host.Confirms);
        Assert.Null(host.Finished);
    }

    [AvaloniaFact]
    public void Undo_KeepsTheVoiceMixChoices()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track(CaptionVoice.Male));
        Click(Named<Button>(w, "Delete line 3"));
        var duck = w.GetLogicalDescendants().OfType<CheckBox>().First(c => (c.Content as string) == AiCaptionReviewWindow.DuckLabel);
        bool was = duck.IsChecked == true;
        duck.IsChecked = !was;
        w.SetVolumeFromHost(2.0);
        Click(Btn(w, AiCaptionReviewWindow.UndoLabel));
        Assert.Equal(3, w.Track.Lines!.Count);
        Assert.Equal(!was, w.Track.DuckUnderVoice);
        Assert.Equal(!was, duck.IsChecked == true);
        Assert.Equal(2.0, w.Track.VoiceVolume, 3);
        duck.IsChecked = was;
    }

    [AvaloniaFact]
    public void Nudge_KeepsTheEditedRowAndItsButton()
    {
        var host = new AiCaptionReviewTests.FakeHost { Playhead = 2.5 };
        var w = new AiCaptionReviewWindow(host, Track());
        Click(Named<Button>(w, "Make line 2 longer"));
        Assert.Equal("2:longer", w.LastFocusKey);
        Assert.Equal(8.5, w.Track.Lines!.Single(l => l.Id == 2).SourceEndSec, 3);
        Assert.Contains("FollowPlayhead(scroll: false);", Src("Controls", "AiCaptionReviewWindow.cs"));
    }

    [AvaloniaFact]
    public void Rewrite_IsOfferedOnEveryRow_AndWorksDuringTheCheck()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track());
        Click(Named<Button>(w, "Rewrite line 2 with AI"));
        Assert.Equal(new[] { 2 }, host.Rewrites);
        string lane = Src("GranularSpeedEditorWindow.CaptionsLane.cs");
        Assert.DoesNotContain("if (_isAiCommentaryPreviewing) { Notify(FinishListFirstNotice); return; }", lane);
        Assert.Contains("RewriteInListTag", lane);
    }

    [AvaloniaFact]
    public void VoicePreview_MutesOldWords_AndSaysWhenReady()
    {
        var t = Track(CaptionVoice.Female);
        Assert.False(NarrationPreview.SpeechChanged(t, t with { VoiceVolume = 2.0, DuckUnderVoice = true }));
        Assert.True(NarrationPreview.SpeechChanged(t, CaptionReviewEdits.SetText(t, 1, "New words")));
        var w = new AiCaptionReviewWindow(new AiCaptionReviewTests.FakeHost(), t);
        w.VoiceStatus(true);
        Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), b => b.Text == AiCaptionReviewWindow.VoiceReadyText);
        w.VoiceStatus(false);
        Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), b => b.Text == AiCaptionReviewWindow.VoiceFailedText);
    }

    [AvaloniaFact]
    public void Lane_ShowsTheLineInTheOpenList()
    {
        var w = new AiCaptionReviewWindow(new AiCaptionReviewTests.FakeHost(), Track());
        w.ShowLine(3, focusWords: false);
        w.ShowLine(99, focusWords: true);
        string lane = Src("GranularSpeedEditorWindow.CaptionsLane.cs");
        Assert.Contains("_captionReview?.ShowLine(lineId, focusWords: false);", lane);
        Assert.Contains("await OpenCaptionLineAsync(lineId);", lane);
        Assert.Contains("OpenCaptionLineAsync(lineId).Forget()", lane);
    }

    [AvaloniaFact]
    public void PlayAndMove_UseDifferentSymbols()
    {
        var w = new AiCaptionReviewWindow(new AiCaptionReviewTests.FakeHost(), Track());
        Assert.Equal(AiCaptionReviewWindow.LaterLabel, Named<Button>(w, "Move line 1 later").Content);
        Assert.Equal(AiCaptionReviewWindow.EarlierLabel, Named<Button>(w, "Move line 1 earlier").Content);
        Assert.DoesNotContain(w.GetLogicalDescendants().OfType<Button>(), b => (b.Content as string) is "▶" or "◀");
    }

    [AvaloniaFact]
    public void OneShortestLength_AndClearResizeMessages()
    {
        Assert.Equal(CaptionReviewEdits.MinLineSec, EditCaptionDialogWindow.MinimumLineSeconds);
        Assert.Contains("at least 0.5", EditCaptionDialogWindow.Validate("0:01", "0:01.2", "hi").Problem);
        Assert.Null(EditCaptionDialogWindow.Validate("0:01", "0:01.5", "hi").Problem);
        string lane = Src("GranularSpeedEditorWindow.CaptionsLane.cs");
        Assert.DoesNotContain("- 0.2)", lane);
        Assert.DoesNotContain("+ 0.2,", lane);
        var w = new AiCaptionReviewWindow(new AiCaptionReviewTests.FakeHost(), new CaptionTrack(Lines: new[] { Line(1, 2, 2.5, "Hi") }));
        Click(Named<Button>(w, "Make line 1 shorter"));
        Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), b => b.Text == "That line cannot get any shorter.");
    }

    [AvaloniaFact]
    public void ListMessages_AreAnnounced()
    {
        var w = new AiCaptionReviewWindow(new AiCaptionReviewTests.FakeHost(), Track());
        Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), b => AutomationProperties.GetLiveSetting(b) == AutomationLiveSetting.Polite);
    }

    [Fact]
    public void SelectedBlockOnly_ExplainsWhyItIsGrey()
    {
        string xaml = Src("Controls", "AiCommentaryDialogWindow.axaml");
        Assert.Contains("ToolTip.ShowOnDisabled=\"True\"", xaml);
        Assert.Contains("Select a block on the timeline first.", Src("ViewModels", "AiCommentaryOptionsViewModel.cs"));
        Assert.DoesNotContain("Generate AI Captions", xaml);
    }

    [Fact]
    public void EditWindow_UsesTheListWording()
    {
        string xaml = Src("Controls", "EditCaptionDialogWindow.axaml");
        Assert.Contains("Content=\"🗑 DELETE LINE\"", xaml);
        Assert.False(xaml.Contains("\uFE0F", StringComparison.Ordinal));
        Assert.Contains("Content=\"REWRITE THIS LINE\"", xaml);
    }

    [AvaloniaFact]
    public void MakeItFit_LengthensJustEnough_OrSaysThereIsNoRoom()
    {
        const string longText = "one two three four five six seven eight nine ten eleven";
        var roomy = new CaptionTrack(Lines: new[] { Line(1, 2, 3, longText), Line(2, 12, 14, "Next") }, Voice: CaptionVoice.Female);
        double end = AiCaptionReviewWindow.FitEnd(roomy, 1, 20)!.Value;
        Assert.True(end > 3 && end <= 12 - CaptionReviewEdits.Gap + 1e-6);
        Assert.False(VoiceLineShortener.TooLongToSay(longText, end - 2));
        Assert.True(VoiceLineShortener.TooLongToSay(longText, end - 2 - AiCaptionReviewWindow.FineStepSec));
        var tight = roomy with { Lines = new[] { Line(1, 2, 3, longText), Line(2, 3.2, 5, "Next") } };
        Assert.Null(AiCaptionReviewWindow.FitEnd(tight, 1, 20));

        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, roomy);
        var fit = Named<Button>(w, "Make line 1 fit the voice");
        Assert.True(fit.IsVisible);
        Click(fit);
        Assert.Equal(end, w.Track.Lines!.Single(l => l.Id == 1).SourceEndSec, 3);
    }
}
