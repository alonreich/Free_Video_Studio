using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.Core.Media;

public sealed class TeammateScanCache
{
    public const int MaxEntries = 300;
    public const string FileName = "teammates.json";

    private readonly string _file;
    private readonly object _gate = new();

    public TeammateScanCache(string directory)
    {
        _file = Path.Combine(directory, FileName);
    }

    public static string? KeyFor(string videoPath, ScanBox teamSourceBox)
    {
        try
        {
            var info = new FileInfo(videoPath);
            if (!info.Exists) return null;
            string raw = string.Join("|",
                Path.GetFullPath(videoPath).ToLowerInvariant(),
                info.Length.ToString(CultureInfo.InvariantCulture),
                info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture),
                teamSourceBox.X, teamSourceBox.Y, teamSourceBox.Width, teamSourceBox.Height);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..32];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            CoreLogger.Swallowed(ex);
            return null;
        }
    }

    public TeammatePresence? TryGet(string key)
    {
        lock (_gate)
        {
            JsonObject? doc = Read();
            if (doc?[key] is JsonObject entry && Enum.TryParse((string?)entry["r"], out TeammatePresence r) && r != TeammatePresence.Unsure)
                return r;
            return null;
        }
    }

    public void Store(string key, TeammatePresence result)
    {
        if (result == TeammatePresence.Unsure) return;
        lock (_gate)
        {
            try
            {
                JsonObject doc = Read() ?? new JsonObject();
                doc.Remove(key);
                doc[key] = new JsonObject { ["r"] = result.ToString(), ["t"] = DateTime.UtcNow.Ticks };
                if (doc.Count > MaxEntries)
                {
                    var oldest = doc
                        .OrderBy(kv => kv.Value is JsonObject o && o["t"] is JsonValue v && v.TryGetValue(out long t) ? t : 0L)
                        .Take(doc.Count - MaxEntries)
                        .Select(kv => kv.Key)
                        .ToList();
                    foreach (string k in oldest) doc.Remove(k);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                AtomicJsonFile.WriteObject(_file, doc);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CoreLogger.Swallowed(ex);
            }
        }
    }

    private JsonObject? Read()
    {
        try { return File.Exists(_file) ? AtomicJsonFile.ReadObject(_file) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            CoreLogger.Swallowed(ex);
            return null;
        }
    }
}
