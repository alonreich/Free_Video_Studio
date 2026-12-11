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

internal readonly record struct LineToShorten(int Id, string Text, int MaxWords, IReadOnlyList<string>? Keep = null);

internal static class VoiceLineShortener
{
    public const string Tag = "VOICESHORTEN_01";
    public const int MinWords = 2;

    public const string JsonSchema =
        "{\"type\":\"object\",\"properties\":{\"lines\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"integer\"},\"text\":{\"type\":\"string\"}},\"required\":[\"id\",\"text\"]}}},\"required\":[\"lines\"]}";

    public const double MinMeasuredRate = 1.5;
    public const double MaxMeasuredRate = 4.0;

    public static int WordCount(string text) => SpokenWords.Count(text);

    public static int MaxWordsFor(double budgetSec, double wordsPerSecond = SpokenWords.PerSecond)
        => Math.Max(MinWords, (int)Math.Floor(Math.Max(0, budgetSec) * wordsPerSecond));

    public static bool TooLongToSay(string text, double sec)
        => WordCount(text) > MaxWordsFor(Math.Max(0, sec - SpokenWords.PauseSec(text))) + 1;

    public static double MeasuredRate(string text, double naturalSec)
        => naturalSec > 0.2 ? Math.Clamp(WordCount(text) / naturalSec, MinMeasuredRate, MaxMeasuredRate) : SpokenWords.PerSecond;

    public static IReadOnlyList<LineToShorten> Pick(CaptionTrack track, NarrationBuild build, OutputTimeline timeline)
    {
        var slots = NarrationPlanner.Slots(track, timeline).ToDictionary(s => s.LineId);
        var byId = (track.Lines ?? Array.Empty<CaptionLine>()).GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.First());
        var picked = new List<LineToShorten>();
        foreach (var line in build.Lines)
        {
            if (!line.NeedsShorterText || !slots.TryGetValue(line.LineId, out var slot)) continue;
            double rate = MeasuredRate(slot.Text, line.NaturalSec);
            double room = Math.Max(0, slot.BudgetSec - SpokenWords.PauseSec(slot.Text));
            int max = Math.Min(MaxWordsFor(room, rate), Math.Max(MinWords, WordCount(slot.Text) - 1));
            picked.Add(new LineToShorten(line.LineId, slot.Text, max, byId.TryGetValue(line.LineId, out var src) ? KeepWords(src) : null));
        }
        return picked;
    }

    internal static IReadOnlyList<string>? KeepWords(CaptionLine line)
    {
        var keep = new List<string>();
        foreach (var w in (line.Emphasis ?? Array.Empty<string>()).Concat((line.Pronunciations ?? Array.Empty<CaptionPronunciation>()).Select(p => p.Word)))
            if (!string.IsNullOrWhiteSpace(w) && CaptionReviewEdits.ContainsWord(line.Text, w) && !keep.Contains(w.Trim(), StringComparer.OrdinalIgnoreCase))
                keep.Add(w.Trim());
        return keep.Count == 0 ? null : keep;
    }

    public static string BuildPrompt(string language, IReadOnlyList<LineToShorten> lines, CommentaryProfile profile = CommentaryProfiles.Fallback)
    {
        var sb = new StringBuilder();
        sb.AppendLine(profile switch
        {
            CommentaryProfile.Fortnite => "These Fortnite gameplay commentary lines are spoken out loud by the player, in first person, over a video, and each one is too long for the moment it belongs to.",
            CommentaryProfile.Everyday => "These commentary lines about an everyday video (not a video game) are spoken out loud by someone watching it, and each one is too long for the moment it belongs to.",
            _ => "These gameplay commentary lines are spoken out loud by the player, in first person, over a video, and each one is too long for the moment it belongs to. Do not assume which game it is.",
        });
        sb.AppendLine("Rewrite every line so it says the same thing in AT MOST its word limit. Keep the same language (" + language + "), the same meaning, the same energy and slang, and any names" + (CommentaryProfiles.IsGame(profile) ? " or game terms" : "") + ". Do not add anything that is not in the line. Write numbers as digits. No emojis, no hashtags, no quotes around the line.");
        sb.AppendLine("Count words as they are said: numbers, each letter of an abbreviation and repeated words all count. Keep the words listed after \"keep:\" exactly as written; they carry the stress or a special pronunciation. Keep \"…\" or \"—\" only where the line needs a real pause.");
        sb.AppendLine("Return every id once.");
        foreach (var l in lines)
        {
            sb.Append("- id ").Append(l.Id).Append(", at most ").Append(l.MaxWords).Append(" words");
            if (l.Keep is { Count: > 0 } keep) sb.Append(" (keep: ").Append(string.Join(", ", keep)).Append(')');
            sb.Append(": ").AppendLine(l.Text.Trim());
        }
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
            ? l with { Text = t, Words = CaptionTimeline.DistributeWords(t, l.SourceStartSec, l.SourceEndSec), Emphasis = KeepEmphasis(l.Emphasis, t), Pronunciations = KeepHints(l.Pronunciations, t) }
            : l).ToList();
        return track with { Lines = lines };
    }

    private static IReadOnlyList<CaptionPronunciation>? KeepHints(IReadOnlyList<CaptionPronunciation>? hints, string text)
    {
        if (hints == null) return null;
        var kept = hints.Where(h => CaptionReviewEdits.ContainsWord(text, h.Word)).ToList();
        return kept.Count == 0 ? null : kept;
    }

    private static IReadOnlyList<string>? KeepEmphasis(IReadOnlyList<string>? words, string text)
    {
        if (words == null) return null;
        var kept = words.Where(w => CaptionReviewEdits.ContainsWord(text, w)).ToList();
        return kept.Count == 0 ? null : kept;
    }

    public static async Task<IReadOnlyDictionary<int, string>> ShortenAsync(
        AiVendor vendor, string apiKey, string model, string language, IReadOnlyList<LineToShorten> lines, Action<string>? log, CancellationToken ct,
        CommentaryProfile profile = CommentaryProfiles.Fallback)
    {
        if (lines.Count == 0) return new Dictionary<int, string>();
        string json = await AiVisionProviders.Get(vendor).GenerateJsonAsync(apiKey, model, BuildPrompt(language, lines, profile),
            Array.Empty<AiImageInput>(), null, JsonSchema, null, GeminiCallOptions.Quick, log, ct).ConfigureAwait(false);
        var parsed = Parse(json, lines);
        RuntimeLog.Info("LocalVoice", $"{Tag}: asked the AI to shorten {lines.Count} line(s) for the voice; {parsed.Count} came back short enough.");
        return parsed;
    }
}
