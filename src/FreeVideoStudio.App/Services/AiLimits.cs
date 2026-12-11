using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

public enum AiLimitKind
{
    None,
    ShortWait,
    FiveHour,
    Weekly,
    Daily,
    Credits,
}

public sealed record AiLimitHit(AiLimitKind Kind, DateTime ResetUtc, bool ResetKnown, string Reason)
{
    public bool IsCap => Kind is AiLimitKind.FiveHour or AiLimitKind.Weekly or AiLimitKind.Daily or AiLimitKind.Credits;
}

public static class AiLimits
{
    internal const string Tag = "AICAPWATCH_01";
    internal static readonly TimeSpan FiveHourGuess = TimeSpan.FromHours(5);
    internal static readonly TimeSpan WeeklyRecheck = TimeSpan.FromHours(24);
    internal static readonly TimeSpan CreditsRecheck = TimeSpan.FromHours(1);
    internal static readonly TimeSpan ShortWaitGuess = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan LongestReset = TimeSpan.FromDays(8);

    private static readonly Regex Epoch = new(@"\|\s*(\d{10})\b", RegexOptions.CultureInvariant);
    private static readonly Regex InSpan = new(@"(?:try again|retry|resets?|available again)\s+in\s+((?:\d+(?:\.\d+)?\s*(?:days?|d|hours?|hrs?|h|minutes?|mins?|m|seconds?|secs?|s)\b[\s,and]*)+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SpanPart = new(@"(\d+(?:\.\d+)?)\s*(days?|d|hours?|hrs?|h|minutes?|mins?|m|seconds?|secs?|s)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RetryDelay = new(@"""retryDelay""\s*:\s*""(\d+(?:\.\d+)?)s""", RegexOptions.CultureInvariant);
    private static readonly Regex ClockTime = new(@"(?:resets?|try again|available again)\s+(?:at\s+|on\s+)?(?:(mon|tue|wed|thu|fri|sat|sun)[a-z]*\.?,?\s+)?(?:at\s+)?(\d{1,2})(?::(\d{2}))?\s*(am|pm)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static AiLimitHit? Classify(AiProviderException ex, DateTime utcNow, TimeZoneInfo? local = null)
    {
        string text = (ex.Message + "\n" + ex.Detail).Trim();
        AiLimitKind kind = KindOf(ex, text);
        if (kind == AiLimitKind.None) return null;
        DateTime? reset = ResetFrom(text, utcNow, local ?? TimeZoneInfo.Local);
        if (reset == null && ex.RetryAfter is { } ra && ra > TimeSpan.Zero) reset = utcNow + ra;
        if (reset == null && kind == AiLimitKind.Daily) reset = AiKeyHealth.NextDailyResetUtc(utcNow);
        bool known = reset != null;
        DateTime at = reset ?? utcNow + kind switch
        {
            AiLimitKind.FiveHour => FiveHourGuess,
            AiLimitKind.Weekly => WeeklyRecheck,
            AiLimitKind.Credits => CreditsRecheck,
            _ => ShortWaitGuess,
        };
        if (at <= utcNow) at = utcNow + ShortWaitGuess;
        if (at - utcNow > LongestReset) at = utcNow + LongestReset;
        if (kind == AiLimitKind.ShortWait && at - utcNow > TimeSpan.FromMinutes(30)) kind = AiLimitKind.FiveHour;
        if (kind == AiLimitKind.FiveHour && known && at - utcNow > TimeSpan.FromHours(24)) kind = AiLimitKind.Weekly;
        return new AiLimitHit(kind, at, known, Describe(kind));
    }

    internal static AiLimitKind KindOf(AiProviderException ex, string text)
    {
        bool limitWords = ex.Kind is AiProviderErrorKind.QuotaExhausted or AiProviderErrorKind.RateLimited
            || Has(text, "limit reached", "usage limit", "hit your limit", "out of credits", "quota");
        if (!limitWords) return AiLimitKind.None;
        if (Has(text, "weekly", "per week", "this week", "7-day", "7 day")) return AiLimitKind.Weekly;
        if (Has(text, "5-hour", "5 hour", "five-hour", "five hour", "5h limit", "session limit")) return AiLimitKind.FiveHour;
        if (ex.Problem == AiAccountProblem.DailyFreeLimit || Has(text, "per day", "daily", "perday", "today's")) return AiLimitKind.Daily;
        if (Has(text, "credit", "billing", "balance", "insufficient_quota", "payment", "spend limit", "spending limit")) return AiLimitKind.Credits;
        if (ex.Kind == AiProviderErrorKind.RateLimited && !Has(text, "usage limit", "hit your limit", "limit reached", "resets")) return AiLimitKind.ShortWait;
        return AiLimitKind.FiveHour;
    }

    internal static DateTime? ResetFrom(string text, DateTime utcNow, TimeZoneInfo local)
    {
        Match m = Epoch.Match(text);
        if (m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long sec))
        {
            DateTime at = DateTimeOffset.FromUnixTimeSeconds(sec).UtcDateTime;
            if (at > utcNow - TimeSpan.FromMinutes(1) && at - utcNow < LongestReset) return at;
        }
        m = InSpan.Match(text);
        if (m.Success)
        {
            double seconds = 0;
            foreach (Match p in SpanPart.Matches(m.Groups[1].Value))
            {
                double n = double.Parse(p.Groups[1].Value, CultureInfo.InvariantCulture);
                string u = p.Groups[2].Value.ToLowerInvariant();
                seconds += u.StartsWith('d') ? n * 86400 : u.StartsWith('h') ? n * 3600 : u.StartsWith('m') ? n * 60 : n;
            }
            if (seconds > 0) return utcNow.AddSeconds(seconds);
        }
        m = RetryDelay.Match(text);
        if (m.Success) return utcNow.AddSeconds(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
        m = ClockTime.Match(text);
        if (m.Success && (m.Groups[3].Success || m.Groups[4].Success))
        {
            int hour = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            int minute = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
            string ampm = m.Groups[4].Value.ToLowerInvariant();
            if (ampm == "pm" && hour < 12) hour += 12;
            if (ampm == "am" && hour == 12) hour = 0;
            if (hour > 23 || minute > 59) return null;
            TimeZoneInfo zone = ZoneIn(text) ?? local;
            DateTime nowThere = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), zone);
            DateTime candidate = nowThere.Date.AddHours(hour).AddMinutes(minute);
            if (m.Groups[1].Success)
            {
                DayOfWeek want = DayFrom(m.Groups[1].Value);
                while (candidate.DayOfWeek != want || candidate <= nowThere) candidate = candidate.AddDays(1);
            }
            else if (candidate <= nowThere) candidate = candidate.AddDays(1);
            try { return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(candidate, DateTimeKind.Unspecified), zone); }
            catch (ArgumentException ex) { CoreLogger.Swallowed(ex); return null; }
        }
        return null;
    }

    private static TimeZoneInfo? ZoneIn(string text)
    {
        Match z = Regex.Match(text, @"\(([A-Za-z_]+/[A-Za-z_]+)\)", RegexOptions.CultureInvariant);
        if (!z.Success) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(z.Groups[1].Value); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { CoreLogger.Swallowed(ex); return null; }
    }

    private static DayOfWeek DayFrom(string s) => s.ToLowerInvariant()[..3] switch
    {
        "mon" => DayOfWeek.Monday,
        "tue" => DayOfWeek.Tuesday,
        "wed" => DayOfWeek.Wednesday,
        "thu" => DayOfWeek.Thursday,
        "fri" => DayOfWeek.Friday,
        "sat" => DayOfWeek.Saturday,
        _ => DayOfWeek.Sunday,
    };

    public static string Describe(AiLimitKind kind) => kind switch
    {
        AiLimitKind.FiveHour => "5-hour limit reached",
        AiLimitKind.Weekly => "weekly limit reached",
        AiLimitKind.Daily => "today's limit reached",
        AiLimitKind.Credits => "out of credits or tokens",
        AiLimitKind.ShortWait => "too many requests right now",
        _ => "stopped",
    };

    public static string When(AiLimitHit hit, DateTime utcNow)
    {
        DateTime local = hit.ResetUtc.ToLocalTime();
        TimeSpan left = hit.ResetUtc - utcNow;
        string clock = local.Date == utcNow.ToLocalTime().Date ? local.ToString("t", CultureInfo.CurrentCulture)
            : local.ToString("ddd t", CultureInfo.CurrentCulture);
        string wait = left.TotalMinutes < 1 ? "under a minute" : left.TotalHours < 1 ? $"{(int)Math.Ceiling(left.TotalMinutes)} min"
            : left.TotalDays < 1 ? $"{(int)left.TotalHours} h {left.Minutes} min" : $"{(int)left.TotalDays} d {left.Hours} h";
        return hit.ResetKnown ? $"resets {clock} (in {wait})"
            : hit.Kind == AiLimitKind.Credits ? $"add credit or check again {clock}"
            : $"reset time not given; checked again {clock}";
    }

    private static bool Has(string text, params string[] needles)
        => needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));
}

public static class AiLimitLedger
{
    internal const string Tag = "AICAPLEDGER_01";
    private static readonly object Gate = new();
    private static readonly Dictionary<string, AiLimitHit> Hits = new(StringComparer.Ordinal);
    private static bool _loaded;

    public static string? FilePath { get; set; }
    public static event Action? Changed;

    public static void Record(string connectionId, AiLimitHit hit)
    {
        lock (Gate)
        {
            Load();
            Hits[connectionId] = hit;
            Save();
        }
        RuntimeLog.Info("AI", $"{Tag}: {connectionId} {hit.Reason}; not used again until {hit.ResetUtc:u}{(hit.ResetKnown ? string.Empty : " (guessed)")}.");
        Changed?.Invoke();
    }

    public static AiLimitHit? Blocked(string connectionId) => Blocked(connectionId, DateTime.UtcNow);

    public static AiLimitHit? Blocked(string connectionId, DateTime utcNow)
    {
        lock (Gate)
        {
            Load();
            if (!Hits.TryGetValue(connectionId, out AiLimitHit? hit)) return null;
            if (hit.ResetUtc > utcNow) return hit;
            Hits.Remove(connectionId);
            Save();
            return null;
        }
    }

    public static void Clear(string connectionId)
    {
        lock (Gate)
        {
            Load();
            if (Hits.Remove(connectionId)) Save();
        }
        Changed?.Invoke();
    }

    public static IReadOnlyDictionary<string, AiLimitHit> Snapshot()
    {
        DateTime now = DateTime.UtcNow;
        lock (Gate)
        {
            Load();
            return Hits.Where(h => h.Value.ResetUtc > now).ToDictionary(h => h.Key, h => h.Value, StringComparer.Ordinal);
        }
    }

    public static void Reset()
    {
        lock (Gate)
        {
            Hits.Clear();
            _loaded = FilePath == null;
        }
    }

    private static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        string? path = FilePath;
        if (path == null || !File.Exists(path)) return;
        try
        {
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                string[] f = line.Split('\t');
                if (f.Length < 5 || !Enum.TryParse(f[1], out AiLimitKind kind) || !long.TryParse(f[2], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)) continue;
                var hit = new AiLimitHit(kind, new DateTime(ticks, DateTimeKind.Utc), f[3] == "1", f[4]);
                if (hit.ResetUtc > DateTime.UtcNow && hit.IsCap) Hits[f[0]] = hit;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            CoreLogger.Swallowed(ex);
        }
    }

    private static void Save()
    {
        string? path = FilePath;
        if (path == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var lines = Hits.Where(h => h.Value.IsCap).Select(h => string.Join('\t', h.Key, h.Value.Kind, h.Value.ResetUtc.Ticks.ToString(CultureInfo.InvariantCulture), h.Value.ResetKnown ? "1" : "0", h.Value.Reason.Replace('\t', ' ').Replace('\n', ' ')));
            File.WriteAllLines(path, lines, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CoreLogger.Swallowed(ex);
        }
    }
}
