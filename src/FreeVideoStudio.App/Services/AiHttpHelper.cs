using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

internal static class AiHttpHelper
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);

    public static TimeSpan? ParseRetryAfter(HttpResponseMessage response)
    {
        var ra = response?.Headers?.RetryAfter;
        if (ra == null) return null;
        if (ra.Delta is TimeSpan delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (ra.Date is DateTimeOffset date)
        {
            TimeSpan remaining = date - DateTimeOffset.UtcNow;
            return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
        }
        return null;
    }

    public static async Task<T> SendWithProgressAsync<T>(
        string vendorDisplay,
        string model,
        int payloadBytes,
        int attemptIndex,
        int maxRetries,
        TimeSpan timeout,
        Action<string>? userLog,
        Func<Task<T>> sendAsync,
        CancellationToken ct)
    {
        double kb = Math.Max(0.1, payloadBytes / 1024.0);
        int totalAttempts = Math.Max(1, maxRetries + 1);
        string attemptTag = totalAttempts > 1 ? $"attempt {attemptIndex + 1}/{totalAttempts}, " : "";
        userLog?.Invoke($"Sending {kb:0.#} KB to {vendorDisplay} ({model})…");
        userLog?.Invoke($"Sent. {vendorDisplay} ({model}) is now looking at it and writing its answer ({attemptTag}gives up after {(int)Math.Ceiling(timeout.TotalSeconds)}s)…");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var stopHeartbeat = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task? heartbeat = userLog == null ? null : RunHeartbeatAsync(vendorDisplay, model, sw, userLog, stopHeartbeat.Token);
        try
        {
            T result = await sendAsync().ConfigureAwait(false);
            AiRequestTiming.Observe(vendorDisplay, sw.Elapsed);
            userLog?.Invoke(AnsweredLine($"{vendorDisplay} ({model})", sw.Elapsed));
            return result;
        }
        finally
        {
            try { stopHeartbeat.Cancel(); } catch (Exception ex) { CoreLogger.Swallowed(ex); }
            if (heartbeat != null)
            {
                try { await heartbeat.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
        }
    }

    internal const string TimingTag = "AITIMEFMT_01";

    internal static string AnsweredLine(string who, TimeSpan took)
        => $"{who} answered in {took.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}s.";

    internal static async Task<T> WithHeartbeatAsync<T>(string who, System.Diagnostics.Stopwatch sw, Action<string>? userLog, Func<Task<T>> work, CancellationToken ct)
    {
        using var stopHeartbeat = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task? heartbeat = userLog == null ? null : RunHeartbeatAsync(who, string.Empty, sw, userLog, stopHeartbeat.Token);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            try { stopHeartbeat.Cancel(); } catch (Exception ex) { CoreLogger.Swallowed(ex); }
            if (heartbeat != null)
            {
                try { await heartbeat.ConfigureAwait(false); }
                catch (OperationCanceledException ex) { CoreLogger.Swallowed(ex); }
            }
        }
    }

    private static async Task RunHeartbeatAsync(
        string vendorDisplay,
        string model,
        System.Diagnostics.Stopwatch sw,
        Action<string> userLog,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(HeartbeatInterval, ct).ConfigureAwait(false);
            if (!ct.IsCancellationRequested)
                userLog($"{vendorDisplay} is still working on its answer… {sw.Elapsed.TotalSeconds:0}s so far (nothing is stuck; the AI company is thinking).");
        }
    }
}
