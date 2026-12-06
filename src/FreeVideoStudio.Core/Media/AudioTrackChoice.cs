using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace FreeVideoStudio.Core.Media;

public static class AudioTrackChoice
{
    public const string Tag = "AUDIOTRACK_01";

    private static readonly ConcurrentDictionary<string, int> Chosen = new(StringComparer.OrdinalIgnoreCase);

    public static int? Get(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Chosen.TryGetValue(Key(path!), out int track) ? track : null;

    public static void Set(string? path, int? track)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (track is int t && t >= 0) Chosen[Key(path!)] = t;
        else Chosen.TryRemove(Key(path!), out _);
    }

    public static string MpvAid(string? path) =>
        Get(path) is int track ? (track + 1).ToString(CultureInfo.InvariantCulture) : "auto";

    public static int Resolve(string? path, IReadOnlyList<AudioStreamInfo> streams)
    {
        if (streams.Count == 0) return 0;
        return Get(path) is int track ? Math.Clamp(track, 0, streams.Count - 1) : DefaultFor(streams);
    }

    public static string FilterInput(int inputIndex, int track, int trackCount) =>
        trackCount > 1 ? $"[{inputIndex}:a:{Math.Clamp(track, 0, trackCount - 1)}]" : $"[{inputIndex}:a]";

    public static int DefaultFor(IReadOnlyList<AudioStreamInfo> streams) =>
        streams.FirstOrDefault(s => s.IsDefault)?.Ordinal ?? 0;

    private static string Key(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception ex) { Infrastructure.CoreLogger.Swallowed(ex); return path; }
    }
}
