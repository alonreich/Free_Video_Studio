using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Services;

internal readonly record struct LineToShorten(int Id, string Text, int MaxWords);

internal static class VoiceLineShortener
{
    public const string Tag = "VOICESHORTEN_01";
    public const int MinWords = 2;

    public const string JsonSchema =
        "{\"type\":\"object\",\"properties\":{\"lines\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"integer\"},\"text\":{\"type\":\"string\"}},\"required\":[\"id\",\"text\"]}}},\"required\":[\"lines\"]}";

    public static int WordCount(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    public static int MaxWordsFor(double budgetSec)
        => Math.Max(MinWords, (int)Math.Floor(Math.Max(0, budgetSec) * AiCommentaryPrompts.SpokenWordsPerSecond));

    public static IReadOnlyList<LineToShorten> Pick(CaptionTrack track, NarrationBuild build, OutputTimeline timeline)
    {
        var slots = NarrationPlanner.Slots(track, timeline).ToDictionary(s => s.LineId);
        var picked = new List<LineToShorten>();
        foreach (var line in build.Lines)
        {
            if (!line.NeedsShorterText || !slots.TryGetValue(line.LineId, out var slot)) continue;
            int max = Math.Min(MaxWordsFor(slot.BudgetSec), Math.Max(MinWords, WordCount(slot.Text) - 1));
            picked.Add(new LineToShorten(line.LineId, slot.Text, max));
        }
        return picked;
    }

    public static string BuildPrompt(string language, IReadOnlyList<LineToShorten> lines)
    {
        var sb = new StringBuilder();
        sb.AppendLine("These gameplay commentary lines are spoken out loud by the player, in first person, over a video, and each one is too long for the moment it belongs to.");
        sb.AppendLine("Rewrite every line so it says the same thing in AT MOST its word limit. Keep the same language (" + language + "), the same meaning, the same energy and slang, and any names or game terms. Write numbers as digits. No emojis, no hashtags, no quotes around the line.");
        sb.AppendLine("Return every id once.");
        foreach (var l in lines)
            sb.Append("- id ").Append(l.Id).Append(", at most ").Append(l.MaxWords).Append(" words: ").AppendLine(l.Text.Trim());
        return sb.ToString();
    }

    public static IReadOnlyDictionary<int, string> Parse(string json, IReadOnlyList<LineToShorten> asked)
    {
        var result = new Dictionary<int, string>();
        var limits = asked.ToDictionary(a => a.Id, a => a.MaxWords);
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException ex)
        {
            RuntimeLog.Warn("LocalVoice", $"{Tag}: the AI's shorter lines were not readable JSON ({ex.Message}); the long lines fade out instead.");
            return result;
        }
        if (root?["lines"] is not JsonArray arr) return result;
        foreach (var item in arr)
        {
            if (item is not JsonObject o) continue;
            int id;
            string? text;
            try
            {
                id = o["id"]?.GetValue<int>() ?? -1;
                text = o["text"]?.GetValue<string>()?.Trim().Trim('"');
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException)
            {
                RuntimeLog.Swallowed(ex);
                continue;
            }
            if (string.IsNullOrWhiteSpace(text) || !limits.TryGetValue(id, out int max)) continue;
            if (WordCount(text) > max + 1) continue;
            result[id] = text;
        }
        return result;
    }

    public static CaptionTrack Apply(CaptionTrack track, IReadOnlyDictionary<int, string> shorter)
    {
        if (shorter.Count == 0 || track.Lines == null) return track;
        var lines = track.Lines.Select(l => shorter.TryGetValue(l.Id, out var t)
            ? l with { Text = t, Words = CaptionTimeline.DistributeWords(t, l.SourceStartSec, l.SourceEndSec), Emphasis = null, Pronunciations = KeepHints(l.Pronunciations, t) }
            : l).ToList();
        return track with { Lines = lines };
    }

    private static IReadOnlyList<CaptionPronunciation>? KeepHints(IReadOnlyList<CaptionPronunciation>? hints, string text)
    {
        if (hints == null) return null;
        var kept = hints.Where(h => text.Contains(h.Word, StringComparison.OrdinalIgnoreCase)).ToList();
        return kept.Count == 0 ? null : kept;
    }

    public static async Task<IReadOnlyDictionary<int, string>> ShortenAsync(
        AiVendor vendor, string apiKey, string model, string language, IReadOnlyList<LineToShorten> lines, Action<string>? log, CancellationToken ct)
    {
        if (lines.Count == 0) return new Dictionary<int, string>();
        string json = await AiVisionProviders.Get(vendor).GenerateJsonAsync(apiKey, model, BuildPrompt(language, lines),
            Array.Empty<AiImageInput>(), null, JsonSchema, null, GeminiCallOptions.Quick, log, ct).ConfigureAwait(false);
        var parsed = Parse(json, lines);
        RuntimeLog.Info("LocalVoice", $"{Tag}: asked the AI to shorten {lines.Count} line(s) for the voice; {parsed.Count} came back short enough.");
        return parsed;
    }
}
