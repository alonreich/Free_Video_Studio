using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

public static class AiReadiness
{
    internal const string Tag = "AIREADYCHECK_01";
    internal static readonly TimeSpan Fresh = TimeSpan.FromHours(1);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (AiConnectionState State, string Line, DateTime At)> Results = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, DateTime> Probed = new(StringComparer.Ordinal);
    private static int _running;

    public static bool Enabled { get; set; }
    internal static Func<AppSettings>? SettingsOverride { get; set; }
    internal static Func<AiConnection, CancellationToken, Task>? ProbeOverride { get; set; }
    internal static Task? LastRun { get; private set; }
    public static event Action? Changed;

    private static AppSettings Settings => SettingsOverride?.Invoke() ?? AiProviderSwitch.Store.Current;

    public static (AiConnectionState State, string Line)? Known(string id)
    {
        lock (Gate)
            return Results.TryGetValue(id, out var r) && DateTime.UtcNow - r.At < Fresh ? (r.State, r.Line) : null;
    }

    public static void Note(string id, AiConnectionState state, string line)
    {
        lock (Gate) Results[id] = (state, line, DateTime.UtcNow);
        Changed?.Invoke();
    }

    public static void Reset()
    {
        lock (Gate)
        {
            Results.Clear();
            Probed.Clear();
        }
        Interlocked.Exchange(ref _running, 0);
        LastRun = null;
    }

    public static void CheckSoon(AiVendor startingOn)
    {
        if (!Enabled) return;
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        string skip = AiConnections.MainId(startingOn);
        using (ExecutionContext.SuppressFlow())
            LastRun = Task.Run(async () =>
            {
                try { await RunAsync(skip, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { CoreLogger.Swallowed(ex); }
                finally { Interlocked.Exchange(ref _running, 0); }
            });
    }

    internal static async Task RunAsync(string skip, CancellationToken ct)
    {
        IReadOnlyList<AiConnection> all = AiConnections.All(Settings);
        DateTime now = DateTime.UtcNow;
        var due = new List<AiConnection>();
        lock (Gate)
            foreach (AiConnection c in all)
            {
                if (c.Id == skip || AiLimitLedger.Blocked(c.Id, now) != null) continue;
                if (Results.TryGetValue(c.Id, out var r) && now - r.At < Fresh) continue;
                if (Probed.TryGetValue(c.Id, out DateTime at) && now - at < Fresh) continue;
                Probed[c.Id] = now;
                due.Add(c);
            }
        if (due.Count == 0) return;
        RuntimeLog.Info("AI", $"{Tag}: checking {due.Count} connected AI(s) in the background: {string.Join(", ", due.Select(d => d.Id))}.");
        foreach (AiConnection c in due)
        {
            ct.ThrowIfCancellationRequested();
            await CheckOneAsync(c, ct).ConfigureAwait(false);
        }
    }

    internal static async Task CheckOneAsync(AiConnection c, CancellationToken ct)
    {
        try
        {
            if (ProbeOverride != null) await ProbeOverride(c, ct).ConfigureAwait(false);
            else await ProbeAsync(c, ct).ConfigureAwait(false);
            Note(c.Id, AiConnectionState.Ready, "ready");
        }
        catch (AiProviderException ex)
        {
            if (AiLimits.Classify(ex, DateTime.UtcNow) is { IsCap: true } hit)
            {
                AiLimitLedger.Record(c.Id, hit);
                Note(c.Id, AiConnectionState.Capped, $"{AiLimits.Describe(hit.Kind)} · {AiLimits.When(hit, DateTime.UtcNow)}");
            }
            else if (ex.Kind == AiProviderErrorKind.InvalidKey)
                Note(c.Id, AiConnectionState.NotSignedIn, c.Plan ? "not signed in" : "key not working");
            else if (ex.Kind is AiProviderErrorKind.RateLimited or AiProviderErrorKind.Overloaded or AiProviderErrorKind.Timeout or AiProviderErrorKind.Network)
                Note(c.Id, AiConnectionState.Unknown, "busy right now");
            else
                Note(c.Id, AiConnectionState.NotWorking, ex.Message);
            RuntimeLog.Info("AI", $"{Tag}: {c.Id} check: {ex.Kind}.");
        }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            CoreLogger.Swallowed(ex);
            Note(c.Id, AiConnectionState.Unknown, "could not check");
        }
    }

    private static async Task ProbeAsync(AiConnection c, CancellationToken ct)
    {
        AppSettings s = Settings;
        if (c.IsExtraAccount || AiCliBridge.IsMarker(s.GetApiKey(c.Vendor)))
        {
            string? before = AiCliBridge.ClaudeFolder;
            AiCliBridge.ClaudeFolder = c.ClaudeFolder;
            try
            {
                AiCliTool tool = AiCliBridge.ToolFor(c.Vendor);
                if (await AiCliBridge.IsSignedInAsync(tool, ct).ConfigureAwait(false) == false)
                    throw new AiProviderException(c.Vendor, AiProviderErrorKind.InvalidKey, $"{AiCliBridge.ToolName(tool)} is not signed in.");
                await AiCliBridge.ProbeAsync(c.Vendor, c.Model, ct).ConfigureAwait(false);
            }
            finally
            {
                AiCliBridge.ClaudeFolder = before;
            }
            return;
        }
        await AiVisionProviders.Raw(c.Vendor).ListModelsAsync(s.GetApiKey(c.Vendor), ct).ConfigureAwait(false);
    }
}
