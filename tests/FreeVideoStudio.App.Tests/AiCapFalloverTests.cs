using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

[CollectionDefinition("AI fallback", DisableParallelization = true)]
public sealed class AiFallbackCollection
{
}

[Collection("AI fallback")]
public sealed class AiCapFalloverTests : IDisposable
{
    private const string Schema = "{\"type\":\"OBJECT\",\"properties\":{\"word\":{\"type\":\"STRING\"}},\"required\":[\"word\"]}";
    private static readonly DateTime Now = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "AiCapFallover", Guid.NewGuid().ToString("N"));

    public AiCapFalloverTests()
    {
        Directory.CreateDirectory(_dir);
        AiCliBridge.WorkRoot = Path.Combine(_dir, "cli");
        AiCliBridge.FindOverride = t => new AiCliLaunch(t, "C:\\fake\\" + AiCliBridge.BaseName(t) + ".exe", Array.Empty<string>(), "C:\\fake", false);
        AiLimitLedger.FilePath = null;
        AiLimitLedger.Reset();
        AiFallback.Reset();
        AiReadiness.Reset();
        AiJobSteps.Reset();
        AiFallback.WatchLimits = true;
        AiFallback.Delay = (t, ct) => Task.CompletedTask;
    }

    public void Dispose()
    {
        AiCliBridge.WorkRoot = null;
        AiCliBridge.FindOverride = null;
        AiCliBridge.ExecOverride = null;
        AiFallback.Asker = null;
        AiFallback.SettingsOverride = null;
        AiFallback.WatchLimits = false;
        AiFallback.Delay = (t, ct) => Task.Delay(t, ct);
        AiFallback.Reset();
        AiLimitLedger.FilePath = null;
        AiLimitLedger.Reset();
        AiReadiness.Enabled = false;
        AiReadiness.ProbeOverride = null;
        AiReadiness.SettingsOverride = null;
        AiReadiness.Reset();
        AiJobSteps.Root = null;
        AiJobSteps.Reset();
    }

    private static AiProviderException Quota(string text, AiVendor v = AiVendor.Anthropic) => new(v, AiProviderErrorKind.QuotaExhausted, "Claude Code: your plan has used up its AI allowance for now.", text);

    private static AppSettings TwoClaudeAccountsAndGoogleFlash()
    {
        var s = new AppSettings { AiMode = AiMode.OnlineOnly, GeminiApiKey = "AIza-not-a-real-key-000000000000000000" };
        s.SetUsesSubscription(AiVendor.Anthropic, true);
        s.AiDefaultUsage = new AiUsageConfig { Vendor = AiVendor.Google, Model = "gemini-2.5-flash" };
        s.AiExtraAccounts = new List<AiExtraAccount> { new("w1", "Anthropic", "Work", "C:\\fake\\claude-w1") };
        return s;
    }

    [Fact]
    public void ClaudeCode_FiveHourMessage_WithTimestamp_IsAFiveHourCap_WithTheExactResetTime()
    {
        long epoch = new DateTimeOffset(Now.AddHours(3)).ToUnixTimeSeconds();
        AiLimitHit? hit = AiLimits.Classify(Quota($"Claude AI usage limit reached|{epoch}"), Now, TimeZoneInfo.Utc);
        Assert.NotNull(hit);
        Assert.Equal(AiLimitKind.FiveHour, hit!.Kind);
        Assert.True(hit.ResetKnown);
        Assert.Equal(Now.AddHours(3), hit.ResetUtc);
        Assert.True(hit.IsCap);
    }

    [Fact]
    public void WeeklyMessage_WithWeekdayAndClock_ResetsOnThatDay()
    {
        AiLimitHit? hit = AiLimits.Classify(Quota("Weekly limit reached ∙ resets Mon 9am"), Now, TimeZoneInfo.Utc);
        Assert.Equal(AiLimitKind.Weekly, hit!.Kind);
        Assert.Equal(DayOfWeek.Monday, hit.ResetUtc.DayOfWeek);
        Assert.Equal(9, hit.ResetUtc.Hour);
        Assert.True(hit.ResetUtc > Now);
    }

    [Fact]
    public void CodexTryAgainInDays_IsTreatedAsAWeeklyCap()
    {
        AiLimitHit? hit = AiLimits.Classify(Quota("You've hit your usage limit. Try again in 2 days 3 hours.", AiVendor.OpenAI), Now, TimeZoneInfo.Utc);
        Assert.Equal(AiLimitKind.Weekly, hit!.Kind);
        Assert.Equal(Now.AddHours(51), hit.ResetUtc);
    }

    [Fact]
    public void FiveHourMessage_WithClockOnly_ResetsLaterToday()
    {
        AiLimitHit? hit = AiLimits.Classify(Quota("5-hour limit reached · resets 3pm"), Now, TimeZoneInfo.Utc);
        Assert.Equal(AiLimitKind.FiveHour, hit!.Kind);
        Assert.Equal(Now.Date.AddHours(15), hit.ResetUtc);
    }

    [Fact]
    public void GoogleDailyFreeLimit_IsADailyCap_AndOutOfCredits_IsACreditsCap()
    {
        var daily = new AiProviderException(AiVendor.Google, AiProviderErrorKind.QuotaExhausted, "Google: today's free limit is used up.", "RESOURCE_EXHAUSTED") { Problem = AiAccountProblem.DailyFreeLimit };
        Assert.Equal(AiLimitKind.Daily, AiLimits.Classify(daily, Now)!.Kind);
        var credits = new AiProviderException(AiVendor.OpenAI, AiProviderErrorKind.QuotaExhausted, "Out of credit.", "insufficient_quota: check your plan and billing details");
        AiLimitHit c = AiLimits.Classify(credits, Now)!;
        Assert.Equal(AiLimitKind.Credits, c.Kind);
        Assert.False(c.ResetKnown);
    }

    [Fact]
    public void ShortTooManyRequests_IsNotACap()
    {
        var ex = new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.RateLimited, "Too many requests.", "429 too many requests", retryAfter: TimeSpan.FromSeconds(20));
        AiLimitHit hit = AiLimits.Classify(ex, Now)!;
        Assert.Equal(AiLimitKind.ShortWait, hit.Kind);
        Assert.False(hit.IsCap);
        Assert.Null(AiLimits.Classify(new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.Network, "No internet."), Now));
    }

    [Fact]
    public void Ledger_KeepsACappedAccountOut_UntilItsReset_AndSurvivesARestart()
    {
        AiLimitLedger.FilePath = Path.Combine(_dir, "ai-limits.txt");
        AiLimitLedger.Reset();
        var hit = new AiLimitHit(AiLimitKind.FiveHour, DateTime.UtcNow.AddHours(2), true, "5-hour limit reached");
        AiLimitLedger.Record("anthropic", hit);
        Assert.NotNull(AiLimitLedger.Blocked("anthropic"));
        Assert.Null(AiLimitLedger.Blocked("anthropic:w1"));
        AiLimitLedger.Reset();
        Assert.NotNull(AiLimitLedger.Blocked("anthropic"));
        Assert.Null(AiLimitLedger.Blocked("anthropic", DateTime.UtcNow.AddHours(3)));
    }

    [Fact]
    public void Ranking_PutsFlashLast_AndTheUsersOrderWins()
    {
        AppSettings s = TwoClaudeAccountsAndGoogleFlash();
        var ids = AiConnections.All(s).Select(c => c.Id).ToList();
        Assert.Equal(new[] { "anthropic", "anthropic:w1", "google" }, ids);
        Assert.True(AiConnections.All(s).Single(c => c.Id == "google").IsWeak);
        s.AiBackupOrder = new List<string> { "anthropic:w1", "anthropic" };
        Assert.Equal(new[] { "anthropic:w1", "anthropic", "google" }, AiConnections.All(s).Select(c => c.Id));
        Assert.True(AiConnections.Score(AiVendor.Anthropic, "opus", true) > AiConnections.Score(AiVendor.Google, "gemini-2.5-pro", false));
    }

    [Fact]
    public async Task CapMidJob_AsksWithTheResetTime_ContinuesOnTheOtherClaudeAccount_AndNeverSendsToTheCappedOneAgain()
    {
        AppSettings s = TwoClaudeAccountsAndGoogleFlash();
        AiFallback.SettingsOverride = () => s;
        var folders = new List<string?>();
        AiCliBridge.ExecOverride = (l, a, stdin, d, w, ct) =>
        {
            folders.Add(AiCliBridge.ClaudeFolder);
            return Task.FromResult(new AiCliRunResult(0, "[{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"{\\\"word\\\":\\\"saved\\\"}\"}]", string.Empty, string.Empty));
        };
        AiFallbackQuestion? q = null;
        int asked = 0;
        AiFallback.Asker = (question, ct) => { asked++; q = question; return Task.FromResult(AiFallbackAnswer.Use(question.Choices[0].ConnectionId)); };
        var inner = new CappedProvider();
        var safe = new AiFallbackProvider(inner);
        using (AiUsageMeter.BeginTask("AI Captions", AiVendor.Anthropic))
        {
            for (int part = 1; part <= 3; part++)
                Assert.Contains("saved", await safe.GenerateJsonAsync(AiCliBridge.MarkerFor(AiVendor.Anthropic), "sonnet", $"part {part}", Array.Empty<AiImageInput>(), null, Schema));
        }
        Assert.Equal(1, inner.Calls);
        Assert.Equal(1, asked);
        Assert.Equal(AiLimitKind.FiveHour, q!.Limit!.Kind);
        Assert.Equal("anthropic:w1", q.Choices[0].ConnectionId);
        Assert.Contains(q.Status, x => x.Connection.Id == "anthropic" && x.State == AiConnectionState.Capped);
        Assert.Equal(new[] { "C:\\fake\\claude-w1", "C:\\fake\\claude-w1", "C:\\fake\\claude-w1" }, folders);

        using (AiUsageMeter.BeginTask("AI Captions", AiVendor.Anthropic))
            await safe.GenerateJsonAsync(AiCliBridge.MarkerFor(AiVendor.Anthropic), "sonnet", "next job", Array.Empty<AiImageInput>(), null, Schema);
        Assert.Equal(1, inner.Calls);
        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task EveryAccountOut_EachIsTriedOnce_ThenWaitOrStop_NoLoop()
    {
        AppSettings s = TwoClaudeAccountsAndGoogleFlash();
        s.GeminiApiKey = string.Empty;
        s.AiDefaultUsage = null;
        AiFallback.SettingsOverride = () => s;
        int sent = 0;
        AiCliBridge.ExecOverride = (l, a, stdin, d, w, ct) =>
        {
            sent++;
            return Task.FromResult(new AiCliRunResult(1, string.Empty, "You've hit your limit · resets 3pm", string.Empty));
        };
        var questions = new List<AiFallbackQuestion>();
        AiFallback.Asker = (question, ct) =>
        {
            questions.Add(question);
            return Task.FromResult(question.Choices.Count > 0 ? AiFallbackAnswer.Use(question.Choices[0].ConnectionId) : AiFallbackAnswer.Stop);
        };
        var safe = new AiFallbackProvider(new CappedProvider());
        using (AiUsageMeter.BeginTask("AI Captions", AiVendor.Anthropic))
            await Assert.ThrowsAsync<AiProviderException>(() => safe.GenerateJsonAsync(AiCliBridge.MarkerFor(AiVendor.Anthropic), "sonnet", "p", Array.Empty<AiImageInput>(), null, Schema));
        Assert.Equal(1, sent);
        Assert.Equal(2, questions.Count);
        Assert.Empty(questions[^1].Choices);
        Assert.NotNull(questions[^1].WaitUntilUtc);
    }

    [Fact]
    public async Task WaitUntilReset_WaitsOnce_ThenRetriesTheSameAccount()
    {
        var s = new AppSettings { AiMode = AiMode.OnlineOnly };
        s.SetUsesSubscription(AiVendor.Anthropic, true);
        AiFallback.SettingsOverride = () => s;
        int waits = 0;
        AiFallback.Delay = (t, ct) => { waits++; return Task.CompletedTask; };
        AiFallback.Asker = (question, ct) => Task.FromResult(question.WaitUntilUtc is { } u ? AiFallbackAnswer.Wait(u) : AiFallbackAnswer.Stop);
        var inner = new CappedProvider { SucceedFrom = 2 };
        var safe = new AiFallbackProvider(inner);
        using (AiUsageMeter.BeginTask("AI Captions", AiVendor.Anthropic))
        {
            AiLimitLedger.Reset();
            string answer = await safe.GenerateJsonAsync(AiCliBridge.MarkerFor(AiVendor.Anthropic), "sonnet", "p", Array.Empty<AiImageInput>(), null, Schema);
            Assert.Contains("ok", answer);
        }
        Assert.Equal(1, waits);
        Assert.Equal(2, inner.Calls);
    }

    [Fact]
    public async Task UnfinishedJob_KeepsFinalSteps_AndTheNextRunReusesThemWithoutAsking_ThenCleansUp()
    {
        AiJobSteps.Root = Path.Combine(_dir, "steps");
        var s = new AppSettings { AiMode = AiMode.OnlineOnly };
        s.SetUsesSubscription(AiVendor.Anthropic, true);
        AiFallback.SettingsOverride = () => s;
        AiFallback.Asker = (q, ct) => Task.FromResult(AiFallbackAnswer.Stop);
        var inner = new CappedProvider { SucceedFrom = 1, FailOn = "part 2" };
        var safe = new AiFallbackProvider(inner);
        using (AiUsageMeter.BeginTask("AI Captions", AiVendor.Anthropic))
        {
            await safe.GenerateJsonAsync("k", "sonnet", "part 1", Array.Empty<AiImageInput>(), null, Schema);
            await Assert.ThrowsAsync<AiProviderException>(() => safe.GenerateJsonAsync("k", "sonnet", "part 2", Array.Empty<AiImageInput>(), null, Schema));
        }
        string[] files = Directory.GetFiles(AiJobSteps.Root);
        Assert.Equal(2, files.Length);
        string text = string.Join("\n", files.Select(File.ReadAllText));
        foreach (string tag in new[] { "[VERBOSE]", "[RAW]", "[STAGING]", "[FINAL]" }) Assert.Contains(tag, text);
        var left = AiJobSteps.Leftovers();
        Assert.Equal("AI Captions", Assert.Single(left).TaskName);
        Assert.Equal(1, left[0].Finished);

        int before = inner.Calls;
        inner.FailOn = null;
        AiLimitLedger.Reset();
        AiFallback.Reset();
        using (AiUsageMeter.BeginTask("AI Captions", AiVendor.Anthropic))
        {
            await safe.GenerateJsonAsync("k", "sonnet", "part 1", Array.Empty<AiImageInput>(), null, Schema);
            Assert.Equal(before, inner.Calls);
            await safe.GenerateJsonAsync("k", "sonnet", "part 2", Array.Empty<AiImageInput>(), null, Schema);
            Assert.Equal(before + 1, inner.Calls);
        }
        Assert.Empty(Directory.GetFiles(AiJobSteps.Root));
    }

    [Fact]
    public async Task ReadinessCheck_RunsInTheBackground_OncePerHour_AndSkipsCappedAndStartingAccounts()
    {
        AppSettings s = TwoClaudeAccountsAndGoogleFlash();
        AiReadiness.SettingsOverride = () => s;
        AiFallback.SettingsOverride = () => s;
        var probed = new List<string>();
        AiReadiness.ProbeOverride = (c, ct) => { lock (probed) probed.Add(c.Id); return Task.CompletedTask; };
        AiReadiness.Enabled = true;
        AiLimitLedger.Record("google", new AiLimitHit(AiLimitKind.Daily, DateTime.UtcNow.AddHours(4), true, "today's limit reached"));
        using (AiUsageMeter.BeginTask("AI Captions", AiVendor.Anthropic)) { }
        await AiReadiness.LastRun!;
        Assert.Single(probed, id => id == "anthropic:w1");
        Assert.DoesNotContain("google", probed);
        Assert.Equal(AiConnectionState.Ready, AiReadiness.Known("anthropic:w1")!.Value.State);
        using (AiUsageMeter.BeginTask("AI Zoom", AiVendor.Anthropic)) { }
        if (AiReadiness.LastRun != null) await AiReadiness.LastRun;
        Assert.Single(probed, id => id == "anthropic:w1");
    }

    private sealed class CappedProvider : IAiVisionProvider
    {
        public int Calls;
        public int SucceedFrom = int.MaxValue;
        public string? FailOn;
        public AiVendor Vendor => AiVendor.Anthropic;
        public string DefaultModel => "sonnet";
        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images, AiVideoInput? video, string jsonSchema,
            AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null, Action<string>? userLog = null, CancellationToken ct = default)
        {
            Calls++;
            if (Calls >= SucceedFrom && (FailOn == null || !prompt.Contains(FailOn))) return Task.FromResult("{\"word\":\"ok\"}");
            throw new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.QuotaExhausted, "Claude Code: your plan has used up its AI allowance for now.", "5-hour limit reached · resets 3pm");
        }
    }
}
