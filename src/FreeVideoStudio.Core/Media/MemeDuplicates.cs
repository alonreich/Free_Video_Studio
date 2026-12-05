using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace FreeVideoStudio.Core.Media;

public readonly record struct MemeDuplicate(string Duplicate, string SameAs);

public static class MemeDuplicates
{
    public const string Tag = "MEMEDUP_01";

    public static readonly string[] OrientationSuffixes = [" - Portrait", " - Landscape"];

    public static IReadOnlyList<MemeDuplicate> SameContent(IEnumerable<(string Path, long Length)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var found = new List<MemeDuplicate>();
        foreach (var group in files.Where(f => f.Length > 0).GroupBy(f => f.Length))
        {
            if (group.Count() < 2) continue;
            var firstByHash = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (path, _) in group.OrderBy(f => Path.GetFileName(f.Path), StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Path, StringComparer.Ordinal))
            {
                string? hash = HashOf(path);
                if (hash == null) continue;
                if (firstByHash.TryGetValue(hash, out var kept)) found.Add(new MemeDuplicate(path, kept));
                else firstByHash[hash] = path;
            }
        }
        return found;
    }

    public static IReadOnlyList<string> SplitLeftovers(IEnumerable<string> fileNames)
    {
        ArgumentNullException.ThrowIfNull(fileNames);
        var names = fileNames.Select(n => Path.GetFileName(n)).ToList();
        var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var leftovers = new List<string>();
        foreach (string name in names)
        {
            string stem = Path.GetFileNameWithoutExtension(name);
            string ext = Path.GetExtension(name);
            if (OrientationSuffixes.Any(s => stem.EndsWith(s, StringComparison.OrdinalIgnoreCase))) continue;
            if (OrientationSuffixes.Any(s => set.Contains(stem + s + ext))) leftovers.Add(name);
        }
        return leftovers;
    }

    private static string? HashOf(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Infrastructure.CoreLogger.Swallowed(ex);
            return null;
        }
    }
}
