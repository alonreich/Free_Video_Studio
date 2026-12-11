using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

public sealed record AiConnection(string Id, AiVendor Vendor, string Name, string Model, string? ClaudeFolder, bool Plan, int Score)
{
    public bool IsExtraAccount => ClaudeFolder != null;
    public bool IsWeak => Score < 50;
}

public enum AiConnectionState
{
    Ready,
    Unknown,
    Capped,
    NotSignedIn,
    NotWorking,
}

public sealed record AiConnectionStatus(AiConnection Connection, AiConnectionState State, string Line);

public static class AiConnections
{
    internal const string Tag = "AIACCOUNTS_01";
    internal const string RankTag = "AIRANK_01";
    private static readonly AiVendor[] Order = { AiVendor.Anthropic, AiVendor.OpenAI, AiVendor.Google };

    public static string? AccountsRoot { get; set; }

    public static string MainId(AiVendor vendor) => vendor.ToString().ToLowerInvariant();

    public static string ExtraId(string accountId) => "anthropic:" + accountId;

    public static IReadOnlyList<AiConnection> All(AppSettings s)
    {
        var list = new List<AiConnection>();
        if (s.AiMode == AiMode.LocalOnly) return list;
        foreach (AiVendor v in Order)
        {
            if (!s.HasAiCredential(v)) continue;
            string key = s.GetApiKey(v);
            if (key.Length == 0) continue;
            string model = AiFallback.ModelFor(s, v);
            bool plan = AiCliBridge.IsMarker(key) || ChatGptAuth.IsMarker(key);
            list.Add(new AiConnection(MainId(v), v, AiFallback.ConnectionName(s, v), model, null, plan, Score(v, model, plan)));
        }
        foreach (AiExtraAccount a in s.AiExtraAccounts ?? new List<AiExtraAccount>())
        {
            if (!string.Equals(a.Vendor, nameof(AiVendor.Anthropic), StringComparison.OrdinalIgnoreCase) || a.Folder.Length == 0) continue;
            string model = AiCliBridge.DefaultModel(AiCliTool.ClaudeCode);
            list.Add(new AiConnection(ExtraId(a.Id), AiVendor.Anthropic, $"Claude Code ({a.Name})", model, a.Folder, true, Score(AiVendor.Anthropic, model, true)));
        }
        return Ranked(list, s.AiBackupOrder);
    }

    public static AiConnection? Find(AppSettings s, string id) => All(s).FirstOrDefault(c => c.Id == id);

    public static IReadOnlyList<AiConnection> Ranked(IReadOnlyList<AiConnection> list, IReadOnlyList<string>? userOrder)
    {
        var byScore = list.Select((c, i) => (c, i)).OrderByDescending(x => x.c.Score).ThenBy(x => x.i).Select(x => x.c).ToList();
        if (userOrder == null || userOrder.Count == 0) return byScore;
        var placed = new List<AiConnection>();
        foreach (string id in userOrder)
            if (byScore.FirstOrDefault(c => c.Id == id) is { } c && !placed.Contains(c)) placed.Add(c);
        foreach (AiConnection c in byScore)
            if (!placed.Contains(c))
            {
                int at = placed.FindIndex(p => p.Score < c.Score);
                if (at < 0) placed.Add(c); else placed.Insert(at, c);
            }
        return placed;
    }

    public static int Score(AiVendor vendor, string? model, bool plan)
    {
        string m = (model ?? string.Empty).ToLowerInvariant();
        bool cliDefault = m.Length == 0 || m == AiCliBridge.DefaultModelChoice;
        return vendor switch
        {
            AiVendor.Anthropic when m.Contains("opus") => 100,
            AiVendor.Anthropic when m.Contains("haiku") => 60,
            AiVendor.Anthropic => 90,
            AiVendor.OpenAI when m.Contains("nano") => 45,
            AiVendor.OpenAI when m.Contains("mini") => 65,
            AiVendor.OpenAI when cliDefault || m.Contains("pro") || m.Contains("codex") => 92,
            AiVendor.OpenAI => 85,
            AiVendor.Google when m.Contains("flash-lite") || m.Contains("flash-8b") => 25,
            AiVendor.Google when m.Contains("flash") => 40,
            AiVendor.Google when cliDefault => 80,
            AiVendor.Google when m.Contains("pro") => 88,
            AiVendor.Google => 70,
            _ => 10,
        };
    }

    public static string NewAccountFolder(string accountId)
    {
        string root = AccountsRoot ?? Path.Combine(Path.GetTempPath(), "FreeVideoStudio", "ai-accounts");
        string dir = Path.Combine(root, "claude-" + accountId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void RemoveAccountFolder(string folder)
    {
        string? root = AccountsRoot;
        if (root == null || string.IsNullOrEmpty(folder)) return;
        string full = Path.GetFullPath(folder);
        if (!full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        try { if (Directory.Exists(full)) Directory.Delete(full, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CoreLogger.Swallowed(ex); }
    }

    public static AiConnectionStatus StatusOf(AiConnection c, DateTime utcNow)
    {
        if (AiLimitLedger.Blocked(c.Id, utcNow) is { } hit)
            return new AiConnectionStatus(c, AiConnectionState.Capped, $"{AiLimits.Describe(hit.Kind)} · {AiLimits.When(hit, utcNow)}");
        return AiReadiness.Known(c.Id) is { } r ? new AiConnectionStatus(c, r.State, r.Line)
            : new AiConnectionStatus(c, AiConnectionState.Unknown, "not checked yet");
    }

    public static IReadOnlyList<AiConnectionStatus> Statuses(AppSettings s)
    {
        DateTime now = DateTime.UtcNow;
        return All(s).Select(c => StatusOf(c, now)).ToList();
    }
}
