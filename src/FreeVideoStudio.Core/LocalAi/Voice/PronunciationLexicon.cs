using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public interface IPronunciationLexicon
{
    bool TryGet(string word, out string phonemes);

    bool TryGetExact(string word, out string phonemes);
}

public sealed class PronunciationLexicon : IPronunciationLexicon
{
    public static readonly PronunciationLexicon Empty = new(new Dictionary<string, string>(StringComparer.Ordinal));

    private readonly Dictionary<string, string> _entries;

    public int Count => _entries.Count;

    public PronunciationLexicon(IReadOnlyDictionary<string, string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries = new Dictionary<string, string>(entries.Count, StringComparer.Ordinal);
        foreach (var kv in entries)
        {
            string ph = KokoroVocab.KeepKnown(kv.Value);
            if (!string.IsNullOrWhiteSpace(kv.Key) && ph.Length > 0) _entries[kv.Key] = ph;
        }
    }

    public bool TryGet(string word, out string phonemes)
    {
        phonemes = string.Empty;
        if (string.IsNullOrEmpty(word)) return false;
        if (_entries.TryGetValue(word, out string? exact)) { phonemes = exact; return true; }
        string lower = word.ToLowerInvariant();
        if (_entries.TryGetValue(lower, out string? low)) { phonemes = low; return true; }
        if (lower.Length > 1)
        {
            string cap = char.ToUpperInvariant(lower[0]) + lower[1..];
            if (_entries.TryGetValue(cap, out string? capital)) { phonemes = capital; return true; }
        }
        return false;
    }

    public bool TryGetExact(string word, out string phonemes)
    {
        if (!string.IsNullOrEmpty(word) && _entries.TryGetValue(word, out string? exact)) { phonemes = exact; return true; }
        phonemes = string.Empty;
        return false;
    }

    public static PronunciationLexicon Load(Stream misakiJson)
    {
        ArgumentNullException.ThrowIfNull(misakiJson);
        using var doc = JsonDocument.Parse(misakiJson, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The pronunciation list is damaged: its top level is not an object.");
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            string? ph = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString(),
                JsonValueKind.Object => DefaultOf(prop.Value),
                _ => null,
            };
            if (!string.IsNullOrEmpty(ph)) entries[prop.Name] = ph;
        }
        return new PronunciationLexicon(entries);
    }

    public static PronunciationLexicon LoadFiles(IEnumerable<string> paths)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            using var fs = File.OpenRead(path);
            var one = Load(fs);
            foreach (var kv in one._entries) merged.TryAdd(kv.Key, kv.Value);
        }
        return new PronunciationLexicon(merged);
    }

    private static string? DefaultOf(JsonElement variants)
    {
        if (variants.TryGetProperty("DEFAULT", out var d) && d.ValueKind == JsonValueKind.String) return d.GetString();
        foreach (var v in variants.EnumerateObject())
            if (v.Value.ValueKind == JsonValueKind.String) return v.Value.GetString();
        return null;
    }
}
