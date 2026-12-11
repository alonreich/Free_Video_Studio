using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Infrastructure;

namespace FreeVideoStudio.App.Services;

public sealed record AiFallbackChoice(AiVendor Vendor, string Title, string Detail, string ConnectionId = "");

public sealed record AiFallbackQuestion(AiVendor Failed, string Reason, IReadOnlyList<AiFallbackChoice> Choices)
{
    public string FailedId { get; init; } = string.Empty;
    public AiLimitHit? Limit { get; init; }
    public IReadOnlyList<AiConnectionStatus> Status { get; init; } = Array.Empty<AiConnectionStatus>();
    public DateTime? WaitUntilUtc { get; init; }
}

public sealed record AiFallbackAnswer(string? ConnectionId, DateTime? WaitUntilUtc)
{
    public static readonly AiFallbackAnswer Stop = new(null, null);
    public static AiFallbackAnswer Use(string connectionId) => new(connectionId, null);
    public static AiFallbackAnswer Wait(DateTime utc) => new(null, utc);
    public bool IsStop => ConnectionId == null && WaitUntilUtc == null;
}

public static class AiFallback
{
    internal const string Tag = "AIFALLBACK_01";
    internal const string CapTag = "AICAPFALLOVER_01";
    internal static readonly TimeSpan DeclineHolds = TimeSpan.FromSeconds(45);
    internal const string JobOnlyTag = "AIFALLBACKJOB_01";
    private const int MaxJobs = 32;
    private static readonly SemaphoreSlim AskGate = new(1, 1);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, JobState> Jobs = new(StringComparer.Ordinal);
    private static readonly Queue<string> JobOrder = new();
    private static readonly Dictionary<string, DateTime> Declined = new(StringComparer.Ordinal);

    private sealed class JobState
    {
        public readonly Dictionary<string, string> Switch = new(StringComparer.Ordinal);
        public readonly HashSet<string> Tried = new(StringComparer.Ordinal);
        public readonly HashSet<string> Waited = new(StringComparer.Ordinal);
    }

    public static Func<AiFallbackQuestion, CancellationToken, Task<AiFallbackAnswer>>? Asker { get; set; }
    internal static Func<AppSettings>? SettingsOverride { get; set; }
    public static bool WatchLimits { get; set; }
    internal static Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = (t, ct) => Task.Delay(t, ct);

    internal static AppSettings Settings => SettingsOverride?.Invoke() ?? AiProviderSwitch.Store.Current;

    public static bool ShouldOffer(AiProviderException ex) => ex.Kind is AiProviderErrorKind.QuotaExhausted
        or AiProviderErrorKind.RateLimited
        or AiProviderErrorKind.Overloaded
        or AiProviderErrorKind.Timeout
        or AiProviderErrorKind.InvalidKey
        or AiProviderErrorKind.PermissionDenied;

    public static AiVendor? SwitchedFrom(AiVendor vendor)
        => CurrentFor(AiConnections.MainId(vendor)) is { } id && id != AiConnections.MainId(vendor)
            ? AiConnections.Find(Settings, id)?.Vendor ?? VendorOfId(id) : null;

    internal static string? CurrentFor(string mainId)
    {
        string? job = AiUsageMeter.RootTaskId;
        if (job == null) return null;
        lock (Gate)
        {
            if (!Jobs.TryGetValue(job, out JobState? j)) return null;
            string at = mainId;
            for (int hops = 0; hops < 16 && j.Switch.TryGetValue(at, out string? next); hops++) at = next;
            return at == mainId ? null : at;
        }
    }

    private static AiVendor? VendorOfId(string id)
        => id.StartsWith("anthropic", StringComparison.Ordinal) ? AiVendor.Anthropic
            : id == "openai" ? AiVendor.OpenAI : id == "google" ? AiVendor.Google : null;

    private static JobState? Job(bool create)
    {
        string? job = AiUsageMeter.RootTaskId;
        if (job == null) return null;
        if (Jobs.TryGetValue(job, out JobState? j) || !create) return j;
        JobOrder.Enqueue(job);
        while (JobOrder.Count > MaxJobs) Jobs.Remove(JobOrder.Dequeue());
        return Jobs[job] = new JobState();
    }

    public static void Reset()
    {
        lock (Gate)
        {
            Jobs.Clear();
            JobOrder.Clear();
            Declined.Clear();
        }
    }

    public static string ConnectionName(AppSettings settings, AiVendor vendor)
        => settings.UsesSubscription(vendor)
            ? $"{AiCliBridge.ToolName(AiCliBridge.ToolFor(vendor))} ({AiCliBridge.PlanName(AiCliBridge.ToolFor(vendor))})"
            : vendor == AiVendor.OpenAI && ChatGptAuth.IsSignedIn ? "ChatGPT plan"
            : $"{AiVisionProviders.DisplayName(vendor)} key";

    public static IReadOnlyList<AiFallbackChoice> Choices(AppSettings settings, AiVendor failed, bool needsVideo)
        => Choices(settings, AiConnections.MainId(failed), needsVideo, null, DateTime.UtcNow);

    internal static IReadOnlyList<AiFallbackChoice> Choices(AppSettings settings, string failedId, bool needsVideo, IReadOnlyCollection<string>? tried, DateTime utcNow)
    {
        var list = new List<AiFallbackChoice>();
        foreach (AiConnection c in AiConnections.All(settings))
        {
            if (c.Id == failedId || (tried != null && tried.Contains(c.Id))) continue;
            if (needsVideo && c.Vendor != AiVendor.Google) continue;
            if (AiLimitLedger.Blocked(c.Id, utcNow) != null) continue;
            if (AiReadiness.Known(c.Id) is { State: AiConnectionState.NotSignedIn or AiConnectionState.NotWorking }) continue;
            if (c.Plan && !ChatGptAuth.IsMarker(settings.GetApiKey(c.Vendor)) && AiCliBridge.Find(AiCliBridge.ToolFor(c.Vendor)) == null) continue;
            if (!c.IsExtraAccount && AiKeyHealth.Shared.Check(c.Vendor, settings.GetApiKey(c.Vendor)) != null) continue;
            string detail = c.Name + (c.IsWeak ? " · weaker model" : string.Empty);
            string title = c.IsExtraAccount ? $"Continue with {c.Name}" : $"Continue with {AiVisionProviders.DisplayName(c.Vendor)}";
            list.Add(new AiFallbackChoice(c.Vendor, title, detail, c.Id));
        }
        return list;
    }

    internal static string ModelFor(AppSettings settings, AiVendor vendor)
    {
        if (settings.UsesSubscription(vendor)) return AiCliBridge.DefaultModel(AiCliBridge.ToolFor(vendor));
        AiUsageConfig? d = settings.AiDefaultUsage;
        return d != null && d.Vendor == vendor && !string.IsNullOrWhiteSpace(d.Model) ? d.Model : AiVisionProviders.GetDefaultModel(vendor);
    }

    internal static AiLimitHit? NoteFailure(string connectionId, AiProviderException ex)
    {
        if (!WatchLimits) return null;
        AiLimitHit? hit = AiLimits.Classify(ex, DateTime.UtcNow);
        if (hit is { IsCap: true }) AiLimitLedger.Record(connectionId, hit);
        else if (hit != null) AiReadiness.Note(connectionId, AiConnectionState.Unknown, AiLimits.Describe(hit.Kind));
        else if (ex.Kind == AiProviderErrorKind.InvalidKey) AiReadiness.Note(connectionId, AiConnectionState.NotSignedIn, "not signed in");
        return hit;
    }

    public static async Task<AiFallbackAnswer> PickAsync(AiProviderException ex, string failedId, bool needsVideo, AiLimitHit? limit, CancellationToken ct)
    {
        await AskGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            List<string> tried;
            bool waitedAlready;
            lock (Gate)
            {
                JobState? j = Job(create: true);
                if (j != null && j.Switch.TryGetValue(failedId, out string? already) && !j.Tried.Contains(already)) return AiFallbackAnswer.Use(already);
                if (Declined.TryGetValue(failedId, out DateTime at) && DateTime.UtcNow - at < DeclineHolds) return AiFallbackAnswer.Stop;
                j?.Tried.Add(failedId);
                tried = j?.Tried.ToList() ?? new List<string> { failedId };
                waitedAlready = j != null && j.Waited.Contains(failedId);
            }
            var asker = Asker;
            if (asker == null) return AiFallbackAnswer.Stop;
            AppSettings s = Settings;
            DateTime now = DateTime.UtcNow;
            var choices = Choices(s, failedId, needsVideo, tried, now);
            DateTime? waitUntil = null;
            if (WatchLimits && !waitedAlready)
            {
                if (limit != null) waitUntil = limit.ResetUtc;
                else if (choices.Count == 0)
                    waitUntil = AiLimitLedger.Snapshot().Values.Select(h => (DateTime?)h.ResetUtc).Min();
            }
            if (choices.Count == 0 && waitUntil == null) return AiFallbackAnswer.Stop;
            string failedName = AiConnections.Find(s, failedId)?.Name ?? ConnectionName(s, ex.Vendor);
            string reason = limit != null ? $"{failedName}: {AiLimits.Describe(limit.Kind)} · {AiLimits.When(limit, now)}" : $"{failedName}: {ex.Message}";
            var question = new AiFallbackQuestion(ex.Vendor, reason, choices)
            {
                FailedId = failedId,
                Limit = limit,
                Status = AiConnections.Statuses(s),
                WaitUntilUtc = waitUntil,
            };
            AiFallbackAnswer answer = await asker(question, ct).ConfigureAwait(false);
            lock (Gate)
            {
                JobState? j = Job(create: true);
                if (answer.ConnectionId is { } to && j != null) j.Switch[failedId] = to;
                else if (answer.WaitUntilUtc != null) j?.Waited.Add(failedId);
                else Declined[failedId] = DateTime.UtcNow;
            }
            RuntimeLog.Info("AI", $"{Tag}/{CapTag}: {failedId} failed ({ex.Kind}{(limit != null ? ", " + limit.Kind : string.Empty)}); user picked {(answer.ConnectionId ?? (answer.WaitUntilUtc is { } w ? $"wait until {w:u}" : "stop"))}.");
            return answer;
        }
        finally
        {
            AskGate.Release();
        }
    }

    public static async Task<AiVendor?> PickAsync(AiProviderException ex, bool needsVideo, CancellationToken ct)
    {
        AiFallbackAnswer a = await PickAsync(ex, AiConnections.MainId(ex.Vendor), needsVideo, null, ct).ConfigureAwait(false);
        return a.ConnectionId is { } id ? AiConnections.Find(Settings, id)?.Vendor ?? VendorOfId(id) : null;
    }

    internal static async Task<string> RunOnAsync(string connectionId, string prompt, IReadOnlyList<AiImageInput> images, AiVideoInput? video, string jsonSchema,
        AiReasoningConfig? reasoning, GeminiCallOptions? options, Action<string>? userLog, CancellationToken ct)
    {
        AppSettings s = Settings;
        AiConnection c = AiConnections.Find(s, connectionId)
            ?? throw new AiProviderException(VendorOfId(connectionId) ?? AiVendor.Anthropic, AiProviderErrorKind.InvalidKey, "That AI is no longer connected.");
        userLog?.Invoke($"Continuing this job with {c.Name}.");
        string key = c.IsExtraAccount ? AiCliBridge.MarkerFor(AiVendor.Anthropic) : s.GetApiKey(c.Vendor);
        string? before = AiCliBridge.ClaudeFolder;
        AiCliBridge.ClaudeFolder = c.ClaudeFolder;
        try
        {
            return await AiVisionProviders.Raw(c.Vendor).GenerateJsonAsync(key, c.Model, prompt, images, video, jsonSchema,
                c.Vendor == AiVendor.Google ? reasoning : null, options, userLog, ct).ConfigureAwait(false);
        }
        finally
        {
            AiCliBridge.ClaudeFolder = before;
        }
    }
}

public sealed class AiFallbackProvider : IAiVisionProvider
{
    private readonly IAiVisionProvider _inner;

    public AiFallbackProvider(IAiVisionProvider inner) => _inner = inner;

    public AiVendor Vendor => _inner.Vendor;
    public string DefaultModel => _inner.DefaultModel;

    public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default) => _inner.ListModelsAsync(apiKey, ct);

    public async Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images, AiVideoInput? video,
        string jsonSchema, AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null, Action<string>? userLog = null, CancellationToken ct = default)
    {
        images ??= Array.Empty<AiImageInput>();
        string? step = AiJobSteps.StepKey(prompt, images, video, jsonSchema);
        if (AiJobSteps.TryFinal(step) is { } saved)
        {
            userLog?.Invoke("Using the part already saved from your unfinished run — no new AI request for it.");
            return saved;
        }
        string mainId = AiConnections.MainId(Vendor);
        string current = AiFallback.CurrentFor(mainId) ?? mainId;
        if (video != null && current != mainId && AiFallback.SwitchedFrom(Vendor) != AiVendor.Google) current = mainId;
        var triedHere = new HashSet<string>(StringComparer.Ordinal);
        string? notes = AiJobSteps.Notes(step);
        for (int round = 0; round < 32; round++)
        {
            string name = AiConnections.Find(AiFallback.Settings, current)?.Name ?? current;
            AiProviderException? failure = null;
            AiLimitHit? limit = AiFallback.WatchLimits ? AiLimitLedger.Blocked(current) : null;
            if (limit != null)
            {
                failure = new AiProviderException(VendorOf(current), AiProviderErrorKind.QuotaExhausted,
                    $"{name} is still out of its limit ({AiLimits.Describe(limit.Kind)}, {AiLimits.When(limit, DateTime.UtcNow)}). Nothing was sent to it.");
                userLog?.Invoke(failure.Message);
            }
            else
            {
                string sendPrompt = notes != null && current != mainId ? notes + prompt : prompt;
                AiJobSteps.Started(step, name, prompt);
                try
                {
                    string answer = current == mainId
                        ? await _inner.GenerateJsonAsync(apiKey, model, sendPrompt, images, video, jsonSchema, reasoning, options, userLog, ct).ConfigureAwait(false)
                        : await AiFallback.RunOnAsync(current, sendPrompt, images, video, jsonSchema, reasoning, options, userLog, ct).ConfigureAwait(false);
                    AiJobSteps.Answered(step, name, answer);
                    if (AiFallback.WatchLimits) AiReadiness.Note(current, AiConnectionState.Ready, "ready");
                    return answer;
                }
                catch (OperationCanceledException)
                {
                    AiJobSteps.Stopped(step, name, "cancelled");
                    AiJobSteps.JobFailed();
                    throw;
                }
                catch (AiProviderException ex)
                {
                    AiJobSteps.Stopped(step, name, $"{ex.Kind}: {ex.Message}");
                    if (ct.IsCancellationRequested || !AiFallback.ShouldOffer(ex))
                    {
                        AiJobSteps.JobFailed();
                        throw;
                    }
                    failure = ex;
                    limit = AiFallback.NoteFailure(current, ex);
                    if (limit is { IsCap: false }) limit = null;
                }
            }
            triedHere.Add(current);
            AiFallbackAnswer pick;
            try
            {
                pick = await AiFallback.PickAsync(failure, current, video != null, limit, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                AiJobSteps.JobFailed();
                throw;
            }
            if (pick.ConnectionId is { } to && !triedHere.Contains(to))
            {
                current = to;
                notes = AiJobSteps.Notes(step);
                continue;
            }
            if (pick.WaitUntilUtc is { } until && until > DateTime.UtcNow)
            {
                TimeSpan wait = until - DateTime.UtcNow + TimeSpan.FromSeconds(30);
                userLog?.Invoke($"Waiting until {until.ToLocalTime():t} for {name} to be ready again, then this job continues by itself. Cancel stops it; finished parts stay saved.");
                try
                {
                    await AiFallback.Delay(wait, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    AiJobSteps.JobFailed();
                    throw;
                }
                AiLimitLedger.Clear(current);
                triedHere.Remove(current);
                continue;
            }
            AiJobSteps.JobFailed();
            throw failure;
        }
        AiJobSteps.JobFailed();
        throw new AiProviderException(Vendor, AiProviderErrorKind.QuotaExhausted, "Every connected AI was tried for this step.");
    }

    private AiVendor VendorOf(string id)
        => id.StartsWith("anthropic", StringComparison.Ordinal) ? AiVendor.Anthropic : id == "openai" ? AiVendor.OpenAI : id == "google" ? AiVendor.Google : Vendor;
}
