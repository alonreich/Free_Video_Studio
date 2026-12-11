using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FreeVideoStudio.App;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiProgressAndAiButtonsTests
{
    private static string Src(string file) =>
        File.ReadAllText(RepoRoot.SourcePath("src", "FreeVideoStudio.App", file));

    private sealed class Clock
    {
        public DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
        public void Add(double seconds) => Now = Now.AddSeconds(seconds);
    }

    [Fact]
    public void Tracker_MovesThroughStages_NeverGoesBack_AndStopsShortOfDoneUntilFinished()
    {
        var clock = new Clock();
        var t = new AiProgressTracker("Getting ready…", () => clock.Now);
        t.Plan(new[] { new AiProgressStage("a", "First", 10), new AiProgressStage("b", "Second", 30) });
        t.Enter("a");
        clock.Add(5);
        var first = t.Snapshot();
        Assert.True(first.Fraction > 0 && first.Fraction < 0.25);
        Assert.Equal("Step 1 of 2: ", first.StepText);
        clock.Add(1000);
        Assert.True(t.Snapshot().Fraction <= 0.25);
        t.Enter("b");
        double atB = t.Snapshot().Fraction;
        Assert.True(atB >= first.Fraction);
        t.Enter("a");
        Assert.Equal("Second", t.Snapshot().Phase);
        clock.Add(100000);
        Assert.True(t.Snapshot().Fraction <= 0.99);
        t.Finish();
        var done = t.Snapshot();
        Assert.Equal(1, done.Fraction);
        Assert.Equal(100, done.Percent);
        Assert.True(done.Finished);
    }

    [Fact]
    public void Tracker_Units_FillTheStageInEvenSteps()
    {
        var clock = new Clock();
        var t = new AiProgressTracker(now: () => clock.Now);
        t.Plan(new[] { new AiProgressStage("ask", "Asking", 40) });
        t.Enter("ask");
        t.Units(2, 4);
        Assert.InRange(t.Snapshot().Fraction, 0.5, 0.51);
        t.Units(4, 4);
        Assert.InRange(t.Snapshot().Fraction, 0.98, 0.99);
    }

    [Fact]
    public void Tracker_Nest_UsesTheInnerJobForTheCurrentStage()
    {
        var clock = new Clock();
        var outer = new AiProgressTracker(now: () => clock.Now);
        outer.Plan(new[] { new AiProgressStage("clip0", "Clip 1 of 2", 10), new AiProgressStage("clip1", "Clip 2 of 2", 10) });
        outer.Enter("clip0");
        var inner = new AiProgressTracker("Asking", () => clock.Now);
        inner.Fraction(0.5);
        outer.Nest(inner);
        var s = outer.Snapshot();
        Assert.InRange(s.Fraction, 0.24, 0.26);
        Assert.Equal("Clip 1 of 2 — Asking", s.Phase);
    }

    [Fact]
    public void TimeLeft_And_Clock_ArePlainWords()
    {
        Assert.Equal(string.Empty, AiProgressTracker.LeftText(null));
        Assert.Equal("almost done", AiProgressTracker.LeftText(TimeSpan.FromSeconds(4)));
        Assert.Equal("about 30 s left (estimate)", AiProgressTracker.LeftText(TimeSpan.FromSeconds(31)));
        Assert.Equal("about 3 min left (estimate)", AiProgressTracker.LeftText(TimeSpan.FromSeconds(185)));
        Assert.Equal("2:05", AiProgressTracker.Clock(TimeSpan.FromSeconds(125)));
    }

    [Fact]
    public async Task AmbientTracker_FlowsIntoBackgroundWork()
    {
        var t = new AiProgressTracker();
        using (AiProgress.Use(t))
            await Task.Run(() => AiProgress.Plan(new AiProgressStage("x", "Working", 5)));
        Assert.Null(AiProgress.Current);
        t.Enter("x");
        Assert.Equal("Working", t.Snapshot().Phase);
    }

    [Fact]
    public void AnsweredLine_ShowsSecondsWithOneDecimal()
    {
        Assert.Equal("Claude answered in 121.4s.", AiHttpHelper.AnsweredLine("Claude", TimeSpan.FromSeconds(121.4)));
    }

    [Theory]
    [InlineData("success")]
    [InlineData("cancelled")]
    [InlineData("timeout")]
    public async Task WaitingMessages_StopQuietly_AndTheRealOutcomeStillReachesTheCaller(string outcome)
    {
        TimeSpan interval = AiHttpHelper.HeartbeatInterval;
        var stops = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        void Count(object? _, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (e.Exception is OperationCanceledException) stops.Enqueue(e.Exception);
        }
        using var user = new CancellationTokenSource();
        using var limit = new CancellationTokenSource();
        var messages = new List<string>();
        var waited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Log(string m) { lock (messages) messages.Add(m); waited.TrySetResult(); }
        async Task<string> Work()
        {
            await waited.Task.WaitAsync(TimeSpan.FromSeconds(20));
            if (outcome == "cancelled") user.Cancel();
            if (outcome == "timeout") limit.Cancel();
            user.Token.ThrowIfCancellationRequested();
            limit.Token.ThrowIfCancellationRequested();
            return "answer";
        }
        try
        {
            AiHttpHelper.HeartbeatInterval = TimeSpan.FromMilliseconds(20);
            AppDomain.CurrentDomain.FirstChanceException += Count;
            var run = AiHttpHelper.WithHeartbeatAsync("Claude Code", System.Diagnostics.Stopwatch.StartNew(), Log, Work, user.Token);
            if (outcome == "success") Assert.Equal("answer", await run);
            else
            {
                var stopped = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
                Assert.Equal(outcome == "cancelled" ? user.Token : limit.Token, stopped.CancellationToken);
                Assert.Equal(outcome == "cancelled", user.IsCancellationRequested);
            }
            Assert.Contains(messages, m => m.StartsWith("Claude Code is still working", StringComparison.Ordinal));
            int said = messages.Count;
            await Task.Delay(80);
            Assert.Equal(said, messages.Count);
            Assert.DoesNotContain(stops, x => x.StackTrace?.Contains("RunHeartbeatAsync", StringComparison.Ordinal) == true);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
            AiHttpHelper.HeartbeatInterval = interval;
        }
    }

    [Fact]
    public void RequestTiming_StartsFromDefaults_ThenUsesWhatThisSessionMeasured()
    {
        AiRequestTiming.Reset();
        string plan = AiCliBridge.ToolName(AiCliBridge.AllTools.First());
        Assert.Equal(AiRequestTiming.DefaultPlanSeconds, AiRequestTiming.TypicalSeconds(plan));
        Assert.Equal(AiRequestTiming.DefaultKeySeconds, AiRequestTiming.TypicalSeconds("Google Gemini"));
        AiRequestTiming.Observe("Google Gemini", TimeSpan.FromSeconds(10));
        AiRequestTiming.Observe("Google Gemini", TimeSpan.FromSeconds(20));
        Assert.Equal(15, AiRequestTiming.TypicalSeconds("Google Gemini"), 3);
        AiRequestTiming.Reset();
    }

    [Fact]
    public void ConnectChooser_StartsOnTheCompanyAsked_OrAwayFromTheBrokenOne()
    {
        var options = new List<AiConnectionOption>
        {
            new(AiVendor.Anthropic, true, "Claude plan", "", true, false),
            new(AiVendor.Google, false, "Gemini key", "", true, true),
            new(AiVendor.OpenAI, false, "OpenAI key", "", false, false),
        };
        Assert.Equal(AiVendor.OpenAI, AiConnectWindow.StartOption(options, false, AiVendor.OpenAI, null)!.Vendor);
        Assert.NotEqual(AiVendor.Google, AiConnectWindow.StartOption(options, false, null, AiVendor.Google)!.Vendor);
    }

    [Fact]
    public void MagicWand_ReusesTheAnswerPerVideo_AndCanForgetIt()
    {
        var a = new AiHudFrame(new byte[] { 1 }, 1920, 1080, "video-1", "frame-10s");
        var b = new AiHudFrame(new byte[] { 2 }, 1920, 1080, "video-1", "frame-42s");
        Assert.Equal(GeminiHudDetectionService.CacheFrameKey(a), GeminiHudDetectionService.CacheFrameKey(b));
        Assert.Equal(1568, AiHudFrameBuilder.MaxLongEdge);
        Assert.True(GeminiHudDetectionService.PlanTimeout > GeminiHudDetectionService.DefaultTimeout);

        var cache = new AiHudResultCache();
        var ok = new AiHudDetectionResult(AiHudOutcome.Success, Array.Empty<AiHudCandidate>(), null);
        cache.Store(new AiHudCacheKey("video-1", "1920x1080", "Google:m"), ok);
        cache.Store(new AiHudCacheKey("video-2", "1920x1080", "Google:m"), ok);
        Assert.Equal(1, cache.RemoveSource("video-1"));
        Assert.Equal(1, cache.Count);
        Assert.Contains("Ask AI again", Src("CropToolWindow.axaml"));
    }

    [Theory]
    [InlineData(AiHudOutcome.Timeout)]
    [InlineData(AiHudOutcome.RateLimited)]
    [InlineData(AiHudOutcome.NetworkError)]
    [InlineData(AiHudOutcome.MalformedResponse)]
    [InlineData(AiHudOutcome.AccountProblem)]
    [InlineData(AiHudOutcome.ModelError)]
    public void MagicWand_FailureSaysWhatHappenedAndWhatToDo(AiHudOutcome outcome)
    {
        string? message = HudDetectionCoordinator.AiOutcomeMessage(AiHudDetectionResult.Failed(outcome, "detail"));
        Assert.NotNull(message);
        Assert.Contains("Press", message);
        Assert.Contains("offline Magic Wand results are still shown", message);
        Assert.Contains("result.AiMessage", Src("CropToolWindow.MagicWand.cs"));
    }

    [Fact]
    public void ViralPost_IsWrittenForTheClickedPlatform_AndSavedPerFile()
    {
        Assert.Equal(string.Empty, AiViralPostService.PlatformLine(null));
        Assert.Contains("TikTok", AiViralPostService.PlatformLine("TikTok"));
        string path = Path.GetTempFileName();
        try
        {
            Assert.NotEqual(AiViralPostService.AnswerKey(path, AiVendor.Google, "m", "TikTok"), AiViralPostService.AnswerKey(path, AiVendor.Google, "m", "YouTube"));
            Assert.Equal(AiViralPostService.AnswerKey(path, AiVendor.Google, "m", null), AiViralPostService.AnswerKey(path, AiVendor.Google, "m", null));
        }
        finally { File.Delete(path); }
        Assert.Contains("Written for {Platform}.", Src(Path.Combine("ViewModels", "ViralPostViewModel.cs")));
    }

    [Fact]
    public void MusicSuggestion_SaysItReplacesYourSongs_AndOffersListenAndAdd()
    {
        Assert.Contains("Listen first", MusicWizardWindow.SuggestionReplaceNote(0));
        Assert.Contains("3 songs", MusicWizardWindow.SuggestionReplaceNote(3));
        string src = Src("MusicWizardWindow.AiAutoFit.cs");
        Assert.Contains("\"▶ Listen first\"", src);
        Assert.Contains("\"Add at the end\"", src);
    }

    [Fact]
    public void AiChooser_LivesInsideTheAiDialogs_NotInTheSpeedEditorToolbar()
    {
        Assert.DoesNotContain("AiProviderBtn", Src("GranularSpeedEditorWindow.axaml"));
        Assert.Contains("new AiChooserButton", Src(Path.Combine("Controls", "AiZoomStartWindow.cs")));
        Assert.Contains("<local:AiChooserButton", Src(Path.Combine("Controls", "AiCommentaryDialogWindow.axaml")));
        Assert.Contains("MenuAiProvider", Src("MainWindow.axaml"));
    }

    [Fact]
    public void AiButtons_ShowTheComputerIcon()
    {
        Assert.Contains("AppAiComputerIconGeometry", Src("AvaloniaApp.axaml"));
        Assert.Contains("Button.AiFeature", Src("AvaloniaApp.axaml"));
        string editor = Src("GranularSpeedEditorWindow.axaml");
        Assert.Contains("Name=\"AiCommentaryBtn\" Classes=\"Primary AiFeature\"", editor);
        Assert.Contains("Name=\"AiSmartZoomBtn\" Classes=\"Primary AiFeature\"", editor);
        Assert.Contains("Classes=\"Secondary AiFeature\"", Src("MusicWizardWindow.axaml"));
        Assert.Contains("Name=\"MagicWandButton\" Classes=\"Secondary AiFeature\"", Src("CropToolWindow.axaml"));
        Assert.Contains("Name=\"KillTrackerQuickToggle\" Classes=\"Secondary AiFeature\"", Src("MainWindow.axaml"));
    }

    [Fact]
    public void EveryLongAiJob_ShowsTheBigProgressBar()
    {
        Assert.Contains("AiCommentaryProgressPanel", Src("GranularSpeedEditorWindow.axaml"));
        Assert.Contains("AiTrackingProgressPanel", Src("GranularSpeedEditorWindow.axaml"));
        Assert.Contains("WandProgressPanel", Src("CropToolWindow.axaml"));
        Assert.Contains("AiAutoFitProgressPanel", Src("MusicWizardWindow.axaml"));
        Assert.Contains("ViralProgressPanel", Src(Path.Combine("Controls", "FinishedDialogWindow.axaml")));
        Assert.Contains("SetKillScanProgress(progress)", Src("VideoMergerWindow.Effects.cs"));
        Assert.Contains("AiProgress.Use(progress)", Src("MainWindow.AiElimination.cs"));
        Assert.Contains("AiProgress.Units(doneBatches, batches)", Src(Path.Combine("Services", "AiEliminationTrackerService.cs")));
    }

    [Fact]
    public void MergerKillScan_OffersToConnectAi_InsteadOfOnlyComplaining()
    {
        string src = Src("VideoMergerWindow.Effects.cs");
        Assert.Contains("AiAccountFix.IsUsable(settings, config.Vendor)", src);
        Assert.Contains("\"Connect AI…\"", src);
        Assert.Contains("ConnectAiThenScanAsync", src);
    }
}
