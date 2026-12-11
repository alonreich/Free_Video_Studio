using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Services;

public sealed record CommentaryEvidenceStats(int StillsExtracted, int PartMediaPrepared, int SoundChecks, int Reused, int Joined, int StoriesReused);

internal static class CommentaryEvidence
{
    internal const string Tag = "AICOMMREUSE_01";
    public const long MaxBytes = 160L * 1024 * 1024;
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(30);
    public const int StillLanes = 4;
    public const int PrefetchLanes = 2;

    public enum Kind { Still, PartMedia, Sound }

    private sealed class Entry
    {
        public required Task<object> Task;
        public long Bytes;
        public DateTime Used;
        public DateTime Expires;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.Ordinal);
    private static long s_bytes;
    private static int s_stills, s_parts, s_sounds, s_reused, s_joined, s_stories;

    private static readonly AsyncLocal<bool> TestOptIn = new();

    internal static bool EnabledForTests { get => TestOptIn.Value; set => TestOptIn.Value = value; }

    public static bool Enabled => EnabledForTests
        || (CommentaryService.FrameSamplerForTests == null && CommentaryService.StillSamplerForTests == null && CommentarySound.ProbeForTests == null);

    public static CommentaryEvidenceStats Stats => new(Volatile.Read(ref s_stills), Volatile.Read(ref s_parts), Volatile.Read(ref s_sounds),
        Volatile.Read(ref s_reused), Volatile.Read(ref s_joined), Volatile.Read(ref s_stories));

    public static long CachedBytes { get { lock (Gate) return s_bytes; } }

    public static void Clear()
    {
        lock (Gate)
        {
            Entries.Clear();
            s_bytes = 0;
        }
        Interlocked.Exchange(ref s_stills, 0);
        Interlocked.Exchange(ref s_parts, 0);
        Interlocked.Exchange(ref s_sounds, 0);
        Interlocked.Exchange(ref s_reused, 0);
        Interlocked.Exchange(ref s_joined, 0);
        Interlocked.Exchange(ref s_stories, 0);
    }

    internal static void CountStoryReused() => Interlocked.Increment(ref s_stories);

    public static string Num(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);

    public static string FileKey(string path) => System.IO.File.Exists(path) ? AiResultCache.FileIdentity(path) : "missing:" + path;

    public static string EditSignature(OutputTimeline? timeline, double timelineOffsetSec, double absStartSec, double absEndSec)
    {
        if (timeline == null) return "none";
        return string.Join(";", JoinSamePlayback(timeline.DescribeSourceRange(absStartSec - timelineOffsetSec, absEndSec - timelineOffsetSec))
            .Select(s => $"{Num(s.AbsStartSec)}-{Num(s.AbsEndSec)}x{Num(s.Speed)}f{Num(s.FreezeHoldSec)}{(s.IsCut ? "c" : "")}"));
    }

    private static List<OutputTimeline.PlaybackSpan> JoinSamePlayback(IReadOnlyList<OutputTimeline.PlaybackSpan> spans)
    {
        var joined = new List<OutputTimeline.PlaybackSpan>(spans.Count);
        foreach (var span in spans)
        {
            if (joined.Count > 0 && joined[^1] is var last
                && last.FreezeHoldSec == 0 && span.FreezeHoldSec == 0
                && last.IsCut == span.IsCut && Num(last.Speed) == Num(span.Speed)
                && Math.Abs(last.AbsEndSec - span.AbsStartSec) < 0.001)
                joined[^1] = last with { AbsEndSec = span.AbsEndSec };
            else joined.Add(span);
        }
        return joined;
    }

    public static async Task<T> GetAsync<T>(Kind kind, string key, Func<CancellationToken, Task<T>> create, Func<T, long> size,
        Func<T, bool> keep, CancellationToken ct) where T : class
    {
        if (!Enabled)
        {
            Count(kind);
            return await create(ct).ConfigureAwait(false);
        }
        string fullKey = kind + ":" + key;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            TaskCompletionSource<object>? owned = null;
            Task<object> pending;
            lock (Gate)
            {
                if (Entries.TryGetValue(fullKey, out var hit) && (!hit.Task.IsCompleted || hit.Expires > DateTime.UtcNow))
                {
                    hit.Used = DateTime.UtcNow;
                    pending = hit.Task;
                }
                else
                {
                    if (hit != null) Remove(fullKey);
                    owned = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Entries[fullKey] = new Entry { Task = owned.Task, Used = DateTime.UtcNow, Expires = DateTime.MaxValue };
                    pending = owned.Task;
                }
            }
            if (owned == null)
            {
                bool done = pending.IsCompletedSuccessfully;
                try
                {
                    object value = await pending.WaitAsync(ct).ConfigureAwait(false);
                    Interlocked.Increment(ref done ? ref s_reused : ref s_joined);
                    return (T)value;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    continue;
                }
            }
            try
            {
                Count(kind);
                T value = await create(ct).ConfigureAwait(false);
                lock (Gate)
                {
                    if (keep(value) && Entries.TryGetValue(fullKey, out var mine) && mine.Task == owned.Task)
                    {
                        mine.Bytes = Math.Max(1, size(value));
                        mine.Expires = DateTime.UtcNow + Keep;
                        s_bytes += mine.Bytes;
                        Trim();
                    }
                    else Remove(fullKey, owned.Task);
                }
                owned.SetResult(value);
                return value;
            }
            catch (OperationCanceledException oce)
            {
                lock (Gate) Remove(fullKey, owned.Task);
                owned.SetCanceled(oce.CancellationToken);
                throw;
            }
            catch (Exception ex)
            {
                lock (Gate) Remove(fullKey, owned.Task);
                owned.SetException(ex);
                throw;
            }
        }
    }

    private static void Count(Kind kind)
    {
        switch (kind)
        {
            case Kind.Still: Interlocked.Increment(ref s_stills); break;
            case Kind.PartMedia: Interlocked.Increment(ref s_parts); break;
            default: Interlocked.Increment(ref s_sounds); break;
        }
    }

    private static void Remove(string key, Task<object>? only = null)
    {
        if (!Entries.TryGetValue(key, out var e) || (only != null && e.Task != only)) return;
        s_bytes -= e.Bytes;
        Entries.Remove(key);
    }

    private static void Trim()
    {
        var now = DateTime.UtcNow;
        foreach (var expired in Entries.Where(p => p.Value.Task.IsCompleted && p.Value.Expires <= now).Select(p => p.Key).ToList())
            Remove(expired);
        while (s_bytes > MaxBytes)
        {
            var oldest = Entries.Where(p => p.Value.Task.IsCompletedSuccessfully && p.Value.Bytes > 0)
                .OrderBy(p => p.Value.Used).Select(p => p.Key).FirstOrDefault();
            if (oldest == null) break;
            Remove(oldest);
        }
    }
}
