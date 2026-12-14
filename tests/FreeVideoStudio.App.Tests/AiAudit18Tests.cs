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
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiAudit18Tests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(RepoRoot.SourcePath(new[] { "src", "FreeVideoStudio.App" }.Concat(parts).ToArray()));

    private static CaptionLine Line(int id, double s, double e, string text)
        => new(id, s, e, text, Words: CaptionTimeline.DistributeWords(text, s, e));

    private static CaptionTrack Track(CaptionVoice voice = CaptionVoice.Off) => new(
        Lines: new[] { Line(1, 2, 4, "Storm is closing"), Line(2, 6, 8, "Clean shot"), Line(3, 12, 14, "Victory") },
        Voice: voice);

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static T Named<T>(Window w, string name) where T : Control
        => w.GetLogicalDescendants().OfType<T>().First(c => AutomationProperties.GetName(c) == name);

    private static void Enter(TextBox box) => box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

    private static OutputTimeline ThreeSpeeds() => OutputTimeline.Create(30000, new[]
    {
        new SpeedSegment(10000, 20000, 4.0),
        new SpeedSegment(20000, 30000, 0.5),
    });

    [Fact]
    public void Lane_And_List_UseTheTimelineClock_AcrossSpeedBlocks()
    {
        var tl = ThreeSpeeds();
        Assert.Equal(5.0, GranularSpeedEditorWindow.ShownSecFor(tl, 0, 5), 3);
        Assert.Equal(10.5, GranularSpeedEditorWindow.ShownSecFor(tl, 0, 12), 3);
        Assert.Equal(16.5, GranularSpeedEditorWindow.ShownSecFor(tl, 0, 22), 3);
        foreach (double src in new[] { 1.0, 9.9, 10.0, 13.3, 19.9, 20.0, 24.7, 29.5 })
            Assert.Equal(src, GranularSpeedEditorWindow.SourceSecFor(tl, 0, GranularSpeedEditorWindow.ShownSecFor(tl, 0, src)), 3);
        Assert.Equal(10.5, GranularSpeedEditorWindow.ShownSecFor(tl, 5, 17), 3);
        Assert.Equal(17.0, GranularSpeedEditorWindow.SourceSecFor(tl, 5, 10.5), 3);
    }

    [Fact]
    public void RightEdgeDrag_FollowsTheMouse_InAFasterBlock()
    {
        var tl = ThreeSpeeds();
        const double w = 1000;
        double outDur = tl.TotalOutputSeconds;
        double ToX(double relMs) => tl.SourceToOutput(relMs / 1000.0) / outDur * w;
        double ToSrc(double x) => tl.OutputToSourceRelative(x / w * outDur) * 1000.0;
        double oneOutputSecond = w / outDur;
        double delta = GranularSpeedEditorWindow.DragDeltaSec(ToX, ToSrc, 0, anchorSec: 12, dx: oneOutputSecond);
        Assert.Equal(4.0, delta, 2);
        double startDelta = GranularSpeedEditorWindow.DragDeltaSec(ToX, ToSrc, 0, anchorSec: 5, dx: oneOutputSecond);
        Assert.Equal(1.0, startDelta, 2);
        Assert.Contains("_captionDragTarget == CaptionDragTarget.RightEdge ? _captionDragOriginalEndSec", Src("GranularSpeedEditorWindow.CaptionsLane.cs"));
    }

    [AvaloniaFact]
    public void ListTimes_AreTimelineTimes_WhenTheVideoIsFaster()
    {
        var host = new AiCaptionReviewTests.FakeHost { ToShown = x => x / 2, FromShown = x => x * 2 };
        var w = new AiCaptionReviewWindow(host, Track());
        var start = Named<TextBox>(w, "Start time of line 2");
        Assert.Equal("0:03.0", start.Text);
        start.Text = "4";
        Enter(start);
        var moved = host.Previews[^1].Lines!.Single(l => l.Id == 2);
        Assert.Equal(8, moved.SourceStartSec, 3);
        Assert.Equal(10, moved.SourceEndSec, 3);
    }

    [AvaloniaFact]
    public void OnlyAStartTime_EndFollowsTheWords()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track(CaptionVoice.Female));
        Assert.Empty(w.GetLogicalDescendants().OfType<TextBox>().Where(b => (AutomationProperties.GetName(b) ?? "").StartsWith("End time", StringComparison.Ordinal)));
        var words = Named<TextBox>(w, "Words of line 1");
        words.Text = "one two three four five six seven eight";
        Enter(words);
        var line = host.Previews[^1].Lines!.Single(l => l.Id == 1);
        Assert.Equal(2 + AiCaptionReviewWindow.NeededShownSec(line.Text), line.SourceEndSec, 3);
        Assert.False(VoiceLineShortener.TooLongToSay(line.Text, line.SourceEndSec - line.SourceStartSec));
        words.Text = "Hi";
        Enter(words);
        Assert.Equal(2 + AiCaptionReviewWindow.AutoMinShownSec, host.Previews[^1].Lines!.Single(l => l.Id == 1).SourceEndSec, 3);
        double capped = AiCaptionReviewWindow.AutoEnd(CaptionReviewEdits.SetText(Track(), 1, string.Join(' ', Enumerable.Repeat("word", 30))), 1, 15);
        Assert.Equal(6 - CaptionReviewEdits.Gap, capped, 3);
    }

    [Fact]
    public void AnyTimeTyping_Works()
    {
        Assert.True(AiCaptionReviewWindow.TryParseTime("1 05", out double a));
        Assert.Equal(65, a, 3);
        Assert.True(AiCaptionReviewWindow.TryParseTime("65.5", out double b));
        Assert.Equal(65.5, b, 3);
        Assert.False(AiCaptionReviewWindow.TryParseTime("1:75", out _));
        Assert.Contains("box.SelectAll()", Src("Controls", "AiCaptionReviewWindow.cs"));
    }

    [AvaloniaFact]
    public void StartHere_StartsTheLineAtThePlayhead()
    {
        var host = new AiCaptionReviewTests.FakeHost { Playhead = 9 };
        var w = new AiCaptionReviewWindow(host, Track());
        Click(Named<Button>(w, "Start line 2 here"));
        var line = host.Previews[^1].Lines!.Single(l => l.Id == 2);
        Assert.Equal(9, line.SourceStartSec, 3);
        Assert.Equal(11, line.SourceEndSec, 3);
    }

    [AvaloniaFact]
    public void Words_SaveWhenYouStopTyping_AndEmptyNeverDeletesMidTyping()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track());
        var words = Named<TextBox>(w, "Words of line 2");
        words.Text = "Nice one";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.TypingPaused();
        Assert.Equal("Nice one", host.Previews[^1].Lines!.Single(l => l.Id == 2).Text);
        words.Text = "";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.TypingPaused();
        Assert.Contains(w.Track.Lines!, l => l.Id == 2);
    }

    [AvaloniaFact]
    public void NeighboursMakeRoom()
    {
        var pushed = CaptionReviewEdits.MakeRoom(CaptionReviewEdits.SetTimes(Track(), 1, 2, 7, 0, 15), 15);
        var two = pushed.Lines!.Single(l => l.Id == 2);
        Assert.Equal(7 + CaptionReviewEdits.Gap, two.SourceStartSec, 3);
        Assert.Equal(9 + CaptionReviewEdits.Gap, two.SourceEndSec, 3);
        Assert.Empty(CaptionReviewEdits.Overlapping(pushed));
        var host = new AiCaptionReviewTests.FakeHost { Playhead = 5 };
        var w = new AiCaptionReviewWindow(host, Track());
        Click(Named<Button>(w, "Start line 1 here"));
        Assert.Empty(CaptionReviewEdits.Overlapping(host.Previews[^1]));
        Assert.Contains("next = CaptionReviewEdits.MakeRoom(next, CaptionTimeBounds().MaxSec);", Src("GranularSpeedEditorWindow.CaptionsLane.cs"));
    }

    [AvaloniaFact]
    public void Rows_AreCalm_UntilSelected()
    {
        var w = new AiCaptionReviewWindow(new AiCaptionReviewTests.FakeHost(), Track());
        static bool Shown(Control c) => c.IsVisible && (c.GetLogicalParent() as Control)?.IsVisible != false;
        Assert.False(Shown(Named<Button>(w, "Move line 2 later")));
        Assert.True(Shown(Named<Button>(w, "Delete line 2")));
        w.ShowLine(2, focusWords: false);
        Assert.Equal(2, w.SelectedLine);
        Assert.True(Shown(Named<Button>(w, "Move line 2 later")));
        Assert.False(Shown(Named<Button>(w, "Move line 1 later")));
    }

    [Fact]
    public void OnePlaceToEdit_TheListOpensFromTheTimeline()
    {
        Assert.False(File.Exists(RepoRoot.SourcePath("src", "FreeVideoStudio.App", "Controls", "EditCaptionDialogWindow.axaml.cs")));
        string lane = Src("GranularSpeedEditorWindow.CaptionsLane.cs");
        Assert.Contains("private bool EnsureCaptionListOpen()", lane);
        Assert.Contains("edit.Click += async (_, _) => await OpenCaptionLineAsync(lineId);", lane);
        Assert.DoesNotContain("EditCaptionDialogWindow", lane);
    }

    [AvaloniaFact]
    public void Add_IsAnEmptyBox_ThatDisappearsWhenLeftEmpty()
    {
        var host = new AiCaptionReviewTests.FakeHost();
        var w = new AiCaptionReviewWindow(host, Track());
        w.AddAt(9);
        Assert.Equal(4, w.Track.Lines!.Count);
        var box = w.GetLogicalDescendants().OfType<TextBox>().Single(b => (AutomationProperties.GetName(b) ?? "").StartsWith("Words of line", StringComparison.Ordinal) && b.Text == "");
        Assert.Equal(AiCaptionReviewWindow.WordsHint, box.Watermark);
        box.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent));
        Assert.Equal(3, w.Track.Lines!.Count);
        w.AddAt(9);
        box = w.GetLogicalDescendants().OfType<TextBox>().Single(b => (AutomationProperties.GetName(b) ?? "").StartsWith("Words of line", StringComparison.Ordinal) && b.Text == "");
        box.Text = "Boom";
        Enter(box);
        Assert.Contains(w.Track.Lines!, l => l.Text == "Boom" && Math.Abs(l.SourceStartSec - 9) < 0.001);
        w.UndoFromHost();
        Assert.Equal(3, w.Track.Lines!.Count);
    }

    [Fact]
    public void Timeline_DoubleClickOnEmptySpot_AddsALine()
    {
        string lane = Src("GranularSpeedEditorWindow.CaptionsLane.cs");
        Assert.Contains("canvas.DoubleTapped +=", lane);
        Assert.Contains("AddCaptionLineAt(srcSec);", lane);
    }

    [AvaloniaFact]
    public void ChangedLine_PlaysOnceWhenItsVoiceIsReady()
    {
        bool was = SettingsManager.Instance.AiCaptionPlayAfterEdit;
        SettingsManager.ReplaceInstanceForTests(s => s.AiCaptionPlayAfterEdit = true);
        try
        {
            var host = new AiCaptionReviewTests.FakeHost();
            var w = new AiCaptionReviewWindow(host, Track(CaptionVoice.Male));
            var words = Named<TextBox>(w, "Words of line 3");
            words.Text = "Victory royale";
            Enter(words);
            host.PlayedFrom = null;
            w.VoiceStatus(true);
            Assert.Equal(12, host.PlayedFrom);
            host.PlayedFrom = null;
            w.VoiceStatus(true);
            Assert.Null(host.PlayedFrom);
        }
        finally { SettingsManager.ReplaceInstanceForTests(s => s.AiCaptionPlayAfterEdit = was); }
    }

    [Fact]
    public void OneKeepOnScreen_WhileTheListIsOpen()
    {
        string host = Src("GranularSpeedEditorWindow.CaptionReview.cs");
        Assert.Contains("SetBarKeepVisible(false);", host);
        Assert.Contains("review.Closed += (_, _) => SetBarKeepVisible(true);", host);
    }
}
