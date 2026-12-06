using System;
using System.Collections.Generic;
using System.IO;

namespace FreeVideoStudio.App.Infrastructure;

public sealed class FileLengthMemo
{
    public const long RefreshMs = 2000;

    private readonly Dictionary<string, (long Length, long At)> _lengths = new(StringComparer.OrdinalIgnoreCase);

    internal Func<string, long> Measure { get; set; } = path => new FileInfo(path).Length;

    internal int Measurements { get; private set; }

    public long Get(string? path, long nowMs)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        if (_lengths.TryGetValue(path, out var known) && nowMs - known.At < RefreshMs) return known.Length;
        long length = 0;
        Measurements++;
        try { length = Measure(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { RuntimeLog.Swallowed(ex); }
        if (_lengths.Count > 256) _lengths.Clear();
        _lengths[path] = (length, nowMs);
        return length;
    }
}
