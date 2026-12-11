using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

public sealed record AiLeftoverJob(string TaskName, int Steps, int Finished, DateTime NewestUtc);

public static class AiJobSteps
{
    internal const string Tag = "AIJOBSTEPS_01";
    internal const string Verbose = "[VERBOSE]";
    internal const string Raw = "[RAW]";
    internal const string Staging = "[STAGING]";
    internal const string Final = "[FINAL]";
    internal static readonly TimeSpan KeepLeftovers = TimeSpan.FromDays(7);
    private const int MaxJobs = 64;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Job> Jobs = new(StringComparer.Ordinal);
    private static readonly Queue<string> JobOrder = new();

    private sealed class Job
    {
        public readonly HashSet<string> Steps = new(StringComparer.Ordinal);
        public bool Failed;
    }

    private sealed record StepFile(string JobId, string TaskName, string? FinalAnswer, IReadOnlyList<string> Stops, DateTime Written);

    public static string? Root { get; set; }

    public static string? StepKey(string prompt, IReadOnlyList<AiImageInput> images, AiVideoInput? video, string schema)
    {
        if (Root == null || AiUsageMeter.RootTaskId == null) return null;
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(Encoding.UTF8.GetBytes(AiUsageMeter.RootTaskName ?? string.Empty));
        h.AppendData(Encoding.UTF8.GetBytes("\u0001" + prompt + "\u0001" + schema + "\u0001"));
        foreach (AiImageInput i in images ?? Array.Empty<AiImageInput>()) h.AppendData(SHA256.HashData(i.Data));
        if (video != null) h.AppendData(SHA256.HashData(video.Data));
        return Convert.ToHexString(h.GetHashAndReset())[..32].ToLowerInvariant();
    }

    private static string PathOf(string step) => Path.Combine(Root!, step + ".txt");

    public static string? TryFinal(string? step)
    {
        if (step == null || Root == null || AiUsageMeter.RootTaskId is not { } job) return null;
        lock (Gate)
        {
            StepFile? f = Read(step);
            if (f?.FinalAnswer == null || f.JobId == job || f.TaskName != (AiUsageMeter.RootTaskName ?? string.Empty)) return null;
            Append(step, Verbose, $"job={job} task={Clean(f.TaskName)} resumed=from-saved-final");
            Track(job, step);
            RuntimeLog.Info("AI", $"{Tag}: {f.TaskName}: reused a FINAL step saved by an unfinished earlier run.");
            return f.FinalAnswer;
        }
    }

    public static string? Notes(string? step)
    {
        if (step == null || Root == null) return null;
        lock (Gate)
        {
            StepFile? f = Read(step);
            if (f == null || f.Stops.Count == 0) return null;
            return "Note from the app: another AI already started this exact step and stopped before finishing ("
                + string.Join("; ", f.Stops.TakeLast(3)) + "). Its saved notes for this step are not complete, so do the whole step yourself from the instructions below and answer only as asked.\n\n";
        }
    }

    public static void Started(string? step, string connection, string prompt)
    {
        if (step == null || Root == null || AiUsageMeter.RootTaskId is not { } job) return;
        lock (Gate)
        {
            bool fresh = !File.Exists(PathOf(step));
            Track(job, step);
            if (fresh) Append(step, Verbose, $"job={job} task={Clean(AiUsageMeter.RootTaskName ?? string.Empty)} created={DateTime.UtcNow:O}");
            else Append(step, Verbose, $"job={job} task={Clean(AiUsageMeter.RootTaskName ?? string.Empty)} continued");
            if (fresh) Append(step, Raw, prompt);
            Append(step, Verbose, $"sent to {connection} at {DateTime.UtcNow:O}");
        }
    }

    public static void Answered(string? step, string connection, string answer)
    {
        if (step == null || Root == null) return;
        lock (Gate)
        {
            Append(step, Staging, answer);
            if (AiCliBridge.ExtractJson(answer) != null) Append(step, Final, answer);
            else Append(step, Verbose, $"{connection} answered, but not with the data asked for; not marked FINAL");
        }
    }

    public static void Stopped(string? step, string connection, string reason)
    {
        if (step == null || Root == null) return;
        lock (Gate) Append(step, Verbose, $"stopped: {connection}: {reason}");
    }

    public static void JobFailed()
    {
        if (AiUsageMeter.RootTaskId is not { } job) return;
        lock (Gate)
        {
            if (!Jobs.TryGetValue(job, out Job? j)) Jobs[job] = j = NewJob(job);
            j.Failed = true;
        }
    }

    public static void EndJob(string jobId)
    {
        Job? j;
        lock (Gate)
        {
            if (!Jobs.Remove(jobId, out j)) return;
            if (j.Failed)
            {
                RuntimeLog.Info("AI", $"{Tag}: job {jobId} did not finish; {j.Steps.Count} step file(s) kept for a later run (up to {KeepLeftovers.TotalDays:0} days).");
                return;
            }
            foreach (string step in j.Steps) Delete(PathOf(step));
        }
    }

    public static IReadOnlyList<AiLeftoverJob> Leftovers()
    {
        if (Root == null || !Directory.Exists(Root)) return Array.Empty<AiLeftoverJob>();
        var found = new List<StepFile>();
        lock (Gate)
        {
            HashSet<string> live = Jobs.Values.SelectMany(j => j.Steps).ToHashSet(StringComparer.Ordinal);
            foreach (string path in SafeFiles())
            {
                string step = Path.GetFileNameWithoutExtension(path);
                if (live.Contains(step)) continue;
                StepFile? f = Read(step);
                if (f == null) continue;
                if (DateTime.UtcNow - f.Written > KeepLeftovers) { Delete(path); continue; }
                found.Add(f);
            }
        }
        return found.GroupBy(f => f.TaskName)
            .Select(g => new AiLeftoverJob(g.Key, g.Count(), g.Count(f => f.FinalAnswer != null), g.Max(f => f.Written)))
            .OrderByDescending(l => l.NewestUtc).ToList();
    }

    public static void Discard()
    {
        if (Root == null) return;
        lock (Gate)
        {
            HashSet<string> live = Jobs.Values.SelectMany(j => j.Steps).ToHashSet(StringComparer.Ordinal);
            foreach (string path in SafeFiles())
                if (!live.Contains(Path.GetFileNameWithoutExtension(path))) Delete(path);
        }
        RuntimeLog.Info("AI", $"{Tag}: saved steps of unfinished AI jobs discarded by the user.");
    }

    public static void Reset()
    {
        lock (Gate)
        {
            Jobs.Clear();
            JobOrder.Clear();
        }
    }

    private static IEnumerable<string> SafeFiles()
    {
        try { return Directory.GetFiles(Root!, "*.txt"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CoreLogger.Swallowed(ex); return Array.Empty<string>(); }
    }

    private static Job NewJob(string job)
    {
        JobOrder.Enqueue(job);
        while (JobOrder.Count > MaxJobs) Jobs.Remove(JobOrder.Dequeue());
        return new Job();
    }

    private static void Track(string job, string step)
    {
        if (!Jobs.TryGetValue(job, out Job? j)) Jobs[job] = j = NewJob(job);
        j.Steps.Add(step);
    }

    private static string Clean(string s) => s.Replace('\n', ' ').Replace('\r', ' ').Replace(" task=", " task:").Replace(" job=", " job:");

    internal static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n");

    internal static string Unescape(string s)
    {
        var b = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length)
            {
                char n = s[++i];
                b.Append(n == 'n' ? '\n' : n == 'r' ? '\r' : n);
            }
            else b.Append(s[i]);
        }
        return b.ToString();
    }

    private static void Append(string step, string tag, string content)
    {
        try
        {
            Directory.CreateDirectory(Root!);
            File.AppendAllText(PathOf(step), $"{tag} {Escape(content)}\n", new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CoreLogger.Swallowed(ex);
        }
    }

    private static StepFile? Read(string step)
    {
        string path = PathOf(step);
        try
        {
            if (!File.Exists(path)) return null;
            string job = string.Empty, task = string.Empty;
            string? final = null;
            var stops = new List<string>();
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.StartsWith(Final + " ", StringComparison.Ordinal)) final = Unescape(line[(Final.Length + 1)..]);
                else if (line.StartsWith(Verbose + " ", StringComparison.Ordinal))
                {
                    string v = Unescape(line[(Verbose.Length + 1)..]);
                    if (v.StartsWith("job=", StringComparison.Ordinal))
                    {
                        int sp = v.IndexOf(' ');
                        job = sp > 4 ? v[4..sp] : v[4..];
                        int t = v.IndexOf(" task=", StringComparison.Ordinal);
                        if (t >= 0)
                        {
                            string rest = v[(t + 6)..];
                            int end = rest.IndexOf(" created=", StringComparison.Ordinal);
                            if (end < 0) end = rest.IndexOf(" continued", StringComparison.Ordinal);
                            if (end < 0) end = rest.IndexOf(" resumed=", StringComparison.Ordinal);
                            task = end >= 0 ? rest[..end] : rest;
                        }
                    }
                    else if (v.StartsWith("stopped: ", StringComparison.Ordinal)) stops.Add(v[9..]);
                }
            }
            return new StepFile(job, task, final, stops, File.GetLastWriteTimeUtc(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CoreLogger.Swallowed(ex);
            return null;
        }
    }

    private static void Delete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CoreLogger.Swallowed(ex); }
    }
}
