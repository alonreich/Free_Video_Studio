using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Services;

internal static class VoicePronunciationHints
{
    public const string Tag = "AIREVIEWPRON_01";

    public const string JsonSchema =
        "{\"type\":\"object\",\"properties\":{\"lines\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"integer\"},\"pron\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"word\":{\"type\":\"string\"},\"ipa\":{\"type\":\"string\"}},\"required\":[\"word\",\"ipa\"]}}},\"required\":[\"id\",\"pron\"]}}},\"required\":[\"lines\"]}";

    public static string BuildPrompt(IReadOnlyList<CaptionLine> lines)
    {
        var sb = new StringBuilder();
        sb.AppendLine("A person edited these commentary lines by hand. A text-to-speech voice will say them out loud in American English.");
        sb.AppendLine("Do NOT change, shorten or rewrite any line. Only tell the voice how to say hard words.");
        sb.AppendLine("For every name, game term, weapon, place, slang word or abbreviation that a voice might say wrongly, add an entry to \"pron\": \"word\" exactly as written in the line, and \"ipa\" in American English IPA with stress marks, e.g. \"tˈoʊkioʊ\". Use an empty \"pron\" when every word is ordinary English.");
        sb.AppendLine("Return every id once.");
        foreach (var l in lines)
            sb.Append("- id ").Append(l.Id).Append(": ").AppendLine(l.Text.Trim());
        return sb.ToString();
    }

    public static IReadOnlyDictionary<int, IReadOnlyList<CaptionPronunciation>> Parse(string json, IReadOnlyList<CaptionLine> asked)
    {
        var result = new Dictionary<int, IReadOnlyList<CaptionPronunciation>>();
        var texts = asked.ToDictionary(a => a.Id, a => a.Text);
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException ex)
        {
            RuntimeLog.Warn("LocalVoice", $"{Tag}: the AI's pronunciation hints were not readable JSON ({ex.Message}); the voice uses its own guesses.");
            return result;
        }
        if (root?["lines"] is not JsonArray arr) return result;
        foreach (var item in arr)
        {
            if (item is not JsonObject o) continue;
            int id;
            try { id = o["id"]?.GetValue<int>() ?? -1; }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException)
            {
                RuntimeLog.Swallowed(ex);
                continue;
            }
            if (!texts.TryGetValue(id, out var text)) continue;
            var hints = (CaptionTrackJson.ReadPronunciations(o["pron"]) ?? Array.Empty<CaptionPronunciation>())
                .Where(h => CaptionReviewEdits.ContainsWord(text, h.Word) && !string.IsNullOrWhiteSpace(h.Ipa))
                .ToList();
            result[id] = hints;
        }
        return result;
    }

    public static async Task<IReadOnlyDictionary<int, IReadOnlyList<CaptionPronunciation>>> AskAsync(
        AiVendor vendor, string apiKey, string model, IReadOnlyList<CaptionLine> lines, Action<string>? log, CancellationToken ct)
    {
        if (lines.Count == 0) return new Dictionary<int, IReadOnlyList<CaptionPronunciation>>();
        string json = await AiVisionProviders.Get(vendor).GenerateJsonAsync(apiKey, model, BuildPrompt(lines),
            Array.Empty<AiImageInput>(), null, JsonSchema, null, GeminiCallOptions.Quick, log, ct).ConfigureAwait(false);
        var parsed = Parse(json, lines);
        RuntimeLog.Info("LocalVoice", $"{Tag}: sent {lines.Count} edited line(s) back to the AI for how to say them; {parsed.Values.Sum(v => v.Count)} hint(s) came back.");
        return parsed;
    }
}
