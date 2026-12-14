using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiCaptionReviewTests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(RepoRoot.SourcePath(new[] { "src", "FreeVideoStudio.App" }.Concat(parts).ToArray()));

    private static CaptionLine Line(int id, double s, double e, string text, params CaptionPronunciation[] pron)
        => new(id, s, e, text, Words: CaptionTimeline.DistributeWords(text, s, e), Pronunciations: pron.Length == 0 ? null : pron);

    private static CaptionTrack Track(CaptionVoice voice = CaptionVoice.Off) => new(
        Lines: new[]
        {
            Line(1, 2, 4, "Fortnite storm is closing", new CaptionPronunciation("Fortnite", "fˈɔɹtnaɪt")),
            Line(2, 6, 8, "Clean shot on the left"),
            Line(3, 12, 14, "Victory royale baby"),
        },
        Voice: voice);

    [Fact]
    public void Edits_ChangeWordsAndKeepOnlyMatchingHints()
    {
        var t = CaptionReviewEdits.SetText(Track(), 1, "Storm is closing in");
        var l = t.Lines!.Single(x => x.Id == 1);
        Assert.Equal("Storm is closing in", l.Text);
        Assert.Null(l.Pronunciations);
        Assert.Equal(4, l.Words!.Count);
        Assert.Equal(2, l.Words![0].StartSec, 3);
        Assert.Equal(4, l.Words![^1].EndSec, 3);
        var kept = CaptionReviewEdits.SetText(Track(), 1, "Fortnite storm now");
        Assert.Single(kept.Lines!.Single(x => x.Id == 1).Pronunciations!);
        Assert.DoesNotContain(CaptionReviewEdits.SetText(Track(), 2, "   ").Lines!, x => x.Id == 2);
    }

    [Fact]
    public void Edits_MoveResizeAndAddStayInsideTheVideo_AndDoNotOverlapTheNextLine()
    {
        var moved = CaptionReviewEdits.Move(Track(), 3, 100, 0, 15);
        var m = moved.Lines!.Single(x => x.Id == 3);
        Assert.Equal(13, m.SourceStartSec, 3);
        Assert.Equal(15, m.SourceEndSec, 3);
        var early = CaptionReviewEdits.Move(Track(), 1, -100, 0, 15).Lines!.Single(x => x.Id == 1);
        Assert.Equal(0, early.SourceStartSec, 3);
        Assert.Equal(2, early.SourceEndSec, 3);
        var at = CaptionReviewEdits.MoveTo(Track(), 3, 9, 0, 15);
        Assert.Equal(new[] { 1, 2, 3 }, at.Lines!.Select(l => l.Id));
        Assert.Equal(9, at.Lines!.Single(x => x.Id == 3).SourceStartSec, 3);
        var shorter = CaptionReviewEdits.Resize(Track(), 2, -10, 0, 15).Lines!.Single(x => x.Id == 2);
        Assert.Equal(CaptionReviewEdits.MinLineSec, shorter.SourceEndSec - shorter.SourceStartSec, 3);
        var (added, id) = CaptionReviewEdits.Add(Track(), 4.5, "", 0, 15);
        var a = added.Lines!.Single(x => x.Id == id);
        Assert.Equal(4, id);
        Assert.Equal("New line", a.Text);
        Assert.True(a.SourceEndSec <= 6 - CaptionReviewEdits.Gap + 1e-6);
        Assert.Empty(CaptionReviewEdits.Overlapping(added));
        Assert.Equal(new[] { 1, 4, 2, 3 }, added.Lines!.Select(l => l.Id));
        Assert.Equal(new[] { 2, 3 }, CaptionReviewEdits.Overlapping(CaptionReviewEdits.MoveTo(Track(), 3, 7, 0, 15)));
    }

    [Fact]
    public void Edits_FindChangedLinesAndTheLineAtThePlayhead()
    {
        var before = Track();
        var (after, id) = CaptionReviewEdits.Add(CaptionReviewEdits.SetText(before, 2, "Nice shot"), 9, "Rotate now", 0, 15);
        Assert.Equal(new[] { 2, id }, CaptionReviewEdits.ChangedText(before, after));
        Assert.Empty(CaptionReviewEdits.ChangedText(before, CaptionReviewEdits.Move(before, 1, 0.5, 0, 15)));
        Assert.Equal(2, CaptionReviewEdits.LineAt(before, 7));
        Assert.Null(CaptionReviewEdits.LineAt(before, 5));
    }

    [Fact]
    public void Pronunciation_SendsOnlyEditedText_AndKeepsOnlyHintsForWordsInTheLine()
    {
        var lines = new[] { Line(2, 6, 8, "Ninja hit the Zapotron") };
        string prompt = VoicePronunciationHints.BuildPrompt(lines);
        Assert.Contains("Do NOT change", prompt);
        Assert.Contains("- id 2: Ninja hit the Zapotron", prompt);
        Assert.DoesNotContain("Victory", prompt);
        var parsed = VoicePronunciationHints.Parse(
            "{\"lines\":[{\"id\":2,\"pron\":[{\"word\":\"Zapotron\",\"ipa\":\"zˈæpətɹɑn\"},{\"word\":\"Banana\",\"ipa\":\"bə\"}]},{\"id\":9,\"pron\":[{\"word\":\"x\",\"ipa\":\"y\"}]}]}", lines);
        Assert.Equal(new[] { 2 }, parsed.Keys);
        Assert.Equal("Zapotron", Assert.Single(parsed[2]).Word);
        Assert.Empty(VoicePronunciationHints.Parse("not json", lines));
        var applied = CaptionReviewEdits.ApplyPronunciations(Track(), parsed);
        Assert.Null(applied.Lines!.Single(l => l.Id == 2).Pronunciations);
        var withWord = CaptionReviewEdits.ApplyPronunciations(CaptionReviewEdits.SetText(Track(), 2, "Ninja hit the Zapotron"), parsed);
        Assert.Equal("zˈæpətɹɑn", Assert.Single(withWord.Lines!.Single(l => l.Id == 2).Pronunciations!).Ipa);
    }

    [Fact]
    public void Window_WarnsAboutOverlapsAndLinesTooLongToSay()
    {
        var overlap = new[] { 1, 2 };
        Assert.Contains("Overlaps", AiCaptionReviewWindow.Warning(Line(1, 0, 2, "Hi"), false, overlap));
        Assert.Contains("Too many words", AiCaptionReviewWindow.Warning(Line(3, 0, 1, "one two three four five six seven"), true, Array.Empty<int>()));
        Assert.Null(AiCaptionReviewWindow.Warning(Line(3, 0, 1, "one two three four five six seven"), false, Array.Empty<int>()));
        Assert.Equal("3 caption lines · 1 changed by you", AiCaptionReviewWindow.CountText(3, 1));
    }

    internal sealed class FakeHost : ICaptionReviewHost
    {
        public double Playhead = 9;
        public readonly List<CaptionTrack> Previews = new();
        public readonly List<IReadOnlyList<int>> Asked = new();
        public double? PlayedFrom;
        public (bool Accept, CaptionTrack Track)? Finished;
        public (double Min, double Max) ReviewBounds => (0, 15);
        public double ReviewPlayheadSec => Playhead;
        public bool VoiceReady = true;
        public bool ConfirmAnswer = true;
        public int Confirms;
        public int Pauses;
        public int Toggles;
        public bool ReviewVoiceReady => VoiceReady;
        public void ReviewPlayFrom(double sec) => PlayedFrom = sec;
        public void ReviewPause() => Pauses++;
        public void ReviewTogglePlay() => Toggles++;
        public Task<bool> ReviewConfirmThrowAwayAsync(Window owner, string message) { Confirms++; return Task.FromResult(ConfirmAnswer); }
        public void ReviewPreview(CaptionTrack track) => Previews.Add(track);
        public Task<(CaptionTrack Track, string Message)> ReviewAskHowToSayAsync(CaptionTrack track, IReadOnlyList<int> lineIds, CancellationToken ct)
        {
            Asked.Add(lineIds);
            var hints = lineIds.ToDictionary(i => i, i => (IReadOnlyList<CaptionPronunciation>)new[] { new CaptionPronunciation("Zapotron", "zˈæpətɹɑn") });
            return Task.FromResult((CaptionReviewEdits.ApplyPronunciations(track, hints), "checked"));
        }
        public void ReviewFinish(bool accept, CaptionTrack track) => Finished = (accept, track);
        public readonly List<int> Rewrites = new();
        public void ReviewRewriteLine(int lineId) => Rewrites.Add(lineId);
        public Func<double, double> ToShown = x => x;
        public Func<double, double> FromShown = x => x;
        public double ToShownSec(double sourceSec) => ToShown(sourceSec);
        public double FromShownSec(double shownSec) => FromShown(shownSec);
    }

    private static Button Btn(Window w, string startsWith)
        => w.GetLogicalDescendants().OfType<Button>().First(b => (b.Content as string ?? "").StartsWith(startsWith, StringComparison.Ordinal));

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static TextBox[] Boxes(Window w, string name)
        => w.GetLogicalDescendants().OfType<TextBox>().Where(b => (Avalonia.Automation.AutomationProperties.GetName(b) ?? "").StartsWith(name, StringComparison.Ordinal)).ToArray();

    private static TextBox[] Words(Window w) => Boxes(w, "Words of line");

    [AvaloniaFact]
    public void Window_ListsEveryLine_PlaysDeletesUndoesAddsAndMoves()
    {
        var host = new FakeHost();
        var w = new AiCaptionReviewWindow(host, Track());
        Assert.Equal(3, Words(w).Length);
        Assert.Equal(3, Boxes(w, "Start time of line").Length);
        Click(Btn(w, "▶ 2"));
        Assert.Equal(6, host.PlayedFrom);
        Click(w.GetLogicalDescendants().OfType<Button>().First(b => (b.Content as string) == "🗑 Delete"));
        Assert.DoesNotContain(host.Previews[^1].Lines!, l => l.Id == 1);
        Assert.Equal(2, Words(w).Length);
        Click(Btn(w, AiCaptionReviewWindow.UndoLabel));
        Assert.Contains(host.Previews[^1].Lines!, l => l.Id == 1);
        Click(Btn(w, AiCaptionReviewWindow.AddLabel));
        Assert.Contains(host.Previews[^1].Lines!, l => l.SourceStartSec == 9 && l.Text == "New line");
        Click(w.GetLogicalDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Move line 1 later"));
        Assert.Equal(2.5, host.Previews[^1].Lines!.Single(l => l.Id == 1).SourceStartSec, 3);
        var start = Boxes(w, "Start time of line").Last();
        start.Text = "0:11.5";
        start.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        var typed = host.Previews[^1].Lines!.Single(l => l.Id == 3);
        Assert.Equal(11.5, typed.SourceStartSec, 3);
        Assert.Equal(13.5, typed.SourceEndSec, 3);
        Click(w.GetLogicalDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Make line 4 longer"));
        Assert.Equal(14, host.Previews[^1].Lines!.Single(l => l.Id == 3).SourceEndSec, 3);
    }

    [AvaloniaFact]
    public void Window_Keep_SendsOnlyEditedLinesBackForTheVoice_ThenApplies()
    {
        var host = new FakeHost();
        var w = new AiCaptionReviewWindow(host, Track(CaptionVoice.Male));
        var box = Words(w)[1];
        box.Text = "Ninja hit the Zapotron";
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Assert.Equal("Ninja hit the Zapotron", host.Previews[^1].Lines!.Single(l => l.Id == 2).Text);
        Click(Btn(w, AiCaptionReviewWindow.KeepLabel));
        Assert.Equal(new[] { 2 }, Assert.Single(host.Asked));
        Assert.True(host.Finished!.Value.Accept);
        var kept = host.Finished!.Value.Track.Lines!.Single(l => l.Id == 2);
        Assert.Equal("Zapotron", Assert.Single(kept.Pronunciations!).Word);
        Assert.Equal("Victory royale baby", host.Finished!.Value.Track.Lines!.Single(l => l.Id == 3).Text);
    }

    [AvaloniaFact]
    public void Window_WithoutVoice_NeverCallsTheCloud_AndThrowAwayDiscards()
    {
        var host = new FakeHost();
        var w = new AiCaptionReviewWindow(host, Track());
        var box = Words(w)[0];
        box.Text = "Changed";
        box.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent));
        Assert.False(Btn(w, AiCaptionReviewWindow.AskVoiceLabel).IsVisible);
        Click(Btn(w, AiCaptionReviewWindow.KeepLabel));
        Assert.Empty(host.Asked);
        Assert.Equal("Changed", host.Finished!.Value.Track.Lines!.Single(l => l.Id == 1).Text);
        var other = new FakeHost();
        Click(Btn(new AiCaptionReviewWindow(other, Track()), AiCaptionReviewWindow.DiscardLabel));
        Assert.False(other.Finished!.Value.Accept);
    }

    [Fact]
    public void Editor_OpensTheListAfterARun_UpdatesThePreviewLive_AndKeepsAcceptUndo()
    {
        string run = Src("GranularSpeedEditorWindow.AiCommentary.cs");
        Assert.Contains("BeginAiCommentaryPreview(candidate, startSec, openReview: true);", run);
        Assert.Contains("CloseCaptionReview();", run);
        Assert.Contains("PushUndo(editedKept ? \"edit captions\" : \"apply AI captions\");", run);
        string host = Src("GranularSpeedEditorWindow.CaptionReview.cs");
        Assert.Contains("MountPreviewCaptions(track);", host);
        Assert.Contains("WantNarrationPreview();", host);
        Assert.DoesNotContain("Duck", host);
        Assert.Contains("EndAiCommentaryPreview(accept && track.Lines is { Count: > 0 });", host);
        Assert.Contains("Name=\"AiCommentaryEditLinesBtn\"", Src("GranularSpeedEditorWindow.axaml"));
    }
}
