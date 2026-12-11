using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Services;

public sealed record CommentaryPiece(string Path, double SourceStartSec, double TimelineStartSec, double DurationSec);

public sealed record CommentaryPart(string Path, double SourceStartSec, double Start, double End);

public sealed record StoryBeat(double Start, double End, string Phase, string What);

public sealed record StoryHighlight(double T, string Why, string? Kind = null, double? Explains = null);

public sealed record StoryEvent(double T, string What);

public sealed record CommentaryExamine(double StartSec, double DurationSec, IReadOnlyList<CommentaryPiece>? Pieces = null)
{
    public double EndSec => StartSec + DurationSec;
}

public sealed record CommentaryStory(string Summary, IReadOnlyList<StoryBeat> Beats, IReadOnlyList<StoryHighlight>? Highlights = null, IReadOnlyList<StoryEvent>? Events = null)
{
    public IReadOnlyList<StoryHighlight> KeyMoments => Highlights ?? Array.Empty<StoryHighlight>();
    public IReadOnlyList<StoryEvent> Account => Events ?? Array.Empty<StoryEvent>();
}

public static class CommentaryStoryBuilder
{
    internal const string Tag = "AISTORY_01";
    internal const string WholeTag = "AISTORYWHOLE_01";
    public const int MaxStills = 16;
    public const double BaseStillGapSec = 2.0;
    public const int MaxBaseStills = 32;
    public const double NearStillGapSec = 1.0;
    public const double NearPadSec = 8.0;
    public const int MaxNearStills = 16;
    public const double SameStillSec = 0.4;
    public const int MaxEventsInPrompt = 24;
    public const int MaxEvents = 60;
    public const double MinStillGapSec = 3.0;
    public const int MaxHighlights = 8;
    public const int MaxBeatsInPrompt = 10;
    public const int StillWidth = 480;

    public static readonly string[] Phases = { "beginning", "build-up", "suspense", "climax", "ending" };

    public const string StoryJsonSchema = "{\"type\":\"OBJECT\",\"properties\":{\"summary\":{\"type\":\"STRING\"},\"events\":{\"type\":\"ARRAY\",\"items\":{\"type\":\"OBJECT\",\"properties\":{\"t\":{\"type\":\"NUMBER\"},\"what\":{\"type\":\"STRING\"}},\"required\":[\"t\",\"what\"]}},\"beats\":{\"type\":\"ARRAY\",\"items\":{\"type\":\"OBJECT\",\"properties\":{\"start\":{\"type\":\"NUMBER\"},\"end\":{\"type\":\"NUMBER\"},\"phase\":{\"type\":\"STRING\"},\"what\":{\"type\":\"STRING\"}},\"required\":[\"start\",\"end\",\"phase\",\"what\"]}},\"highlights\":{\"type\":\"ARRAY\",\"items\":{\"type\":\"OBJECT\",\"properties\":{\"t\":{\"type\":\"NUMBER\"},\"why\":{\"type\":\"STRING\"},\"kind\":{\"type\":\"STRING\"},\"explains\":{\"type\":\"NUMBER\"}},\"required\":[\"t\",\"why\"]}}},\"required\":[\"summary\",\"beats\",\"highlights\"]}";

    public static IReadOnlyList<CommentaryPiece> PiecesOf(CommentaryRequest r)
        => r.Pieces is { Count: > 0 } p ? p : new[] { new CommentaryPiece(r.VideoPath, r.StartSec, r.StartSec, r.DurationSec) };

    public static CommentaryExamine ExamineOf(CommentaryRequest r)
    {
        if (r.Examine is not { DurationSec: > 0 } e) return new CommentaryExamine(r.StartSec, r.DurationSec, r.Pieces);
        double start = Math.Min(e.StartSec, r.StartSec);
        double end = Math.Max(e.EndSec, r.StartSec + r.DurationSec);
        return e with { StartSec = start, DurationSec = end - start };
    }

    public static bool ExaminesMoreThanItWrites(CommentaryRequest r)
    {
        var e = ExamineOf(r);
        return e.StartSec < r.StartSec - 0.05 || e.EndSec > r.StartSec + r.DurationSec + 0.05;
    }

    public static IReadOnlyList<CommentaryPiece> PiecesOf(CommentaryExamine e, string videoPath)
        => e.Pieces is { Count: > 0 } p ? p : new[] { new CommentaryPiece(videoPath, e.StartSec, e.StartSec, e.DurationSec) };

    public static (string Path, double SourceSec)? LocateExamined(CommentaryRequest r, double absSec)
    {
        foreach (CommentaryPiece piece in PiecesOf(ExamineOf(r), r.VideoPath))
            if (absSec >= piece.TimelineStartSec - 0.001 && absSec < piece.TimelineStartSec + piece.DurationSec)
                return (piece.Path, piece.SourceStartSec + Math.Max(0, absSec - piece.TimelineStartSec));
        return null;
    }

    public static IReadOnlyList<double> StoryStillTimes(CommentaryRequest r)
    {
        var e = ExamineOf(r);
        if (e.DurationSec <= 0) return Array.Empty<double>();
        var times = StillTimes(e.DurationSec, MaxBaseStills, BaseStillGapSec).ToList();
        double writeA = r.StartSec - e.StartSec, writeB = writeA + r.DurationSec;
        if (ExaminesMoreThanItWrites(r))
        {
            double a = Math.Max(0, writeA - NearPadSec), b = Math.Min(e.DurationSec, writeB + NearPadSec);
            foreach (double t in StillTimes(b - a, MaxNearStills, NearStillGapSec).Select(t => a + t))
                if (!times.Any(x => Math.Abs(x - t) < SameStillSec)) times.Add(Math.Round(t, 2));
        }
        return times.OrderBy(t => t).ToList();
    }

    public static IReadOnlyList<CommentaryPart> PlanParts(CommentaryRequest r)
    {
        var parts = new List<CommentaryPart>();
        foreach (CommentaryPiece piece in PiecesOf(r).OrderBy(p => p.TimelineStartSec))
        {
            if (piece.DurationSec <= 0.05) continue;
            double rel0 = piece.TimelineStartSec - r.StartSec;
            foreach (var c in CommentaryService.PlanChunksFor(r.Vendor, piece.DurationSec))
                parts.Add(new CommentaryPart(piece.Path, piece.SourceStartSec + c.Start, rel0 + c.Start, rel0 + c.End));
        }
        return parts;
    }

    public static (string Path, double SourceSec)? Locate(CommentaryRequest r, double relSec)
    {
        foreach (CommentaryPiece piece in PiecesOf(r))
        {
            double rel0 = piece.TimelineStartSec - r.StartSec;
            if (relSec >= rel0 - 0.001 && relSec < rel0 + piece.DurationSec)
                return (piece.Path, piece.SourceStartSec + Math.Max(0, relSec - rel0));
        }
        return null;
    }

    public static IReadOnlyList<double> StillTimes(double totalSec, int maxStills = MaxStills, double minGapSec = MinStillGapSec)
    {
        if (totalSec <= 0) return Array.Empty<double>();
        int n = (int)Math.Clamp(Math.Floor(totalSec / minGapSec), 1, maxStills);
        double step = totalSec / n;
        return Enumerable.Range(0, n).Select(i => Math.Round(step * (i + 0.5), 2)).ToList();
    }

    public static string BuildPrompt(CommentaryProfile profile, string? customNotes, int stills, double totalSec, int clipCount,
        double writeStartSec = 0, double writeEndSec = -1, bool removedFootage = false)
    {
        var ci = CultureInfo.InvariantCulture;
        bool game = CommentaryProfiles.IsGame(profile);
        string kind = profile switch
        {
            CommentaryProfile.Fortnite => "a Fortnite gameplay video (third-person; Fortnite words such as storm, shield, knocked and Victory Royale are fine when shown)",
            CommentaryProfile.Everyday => "an everyday video of real life. It is NOT a video game",
            _ => "a video game recording. Do not assume which game it is, and use no names or slang from any other game",
        };
        string who = game ? "the player controlling the main character" : "the people, animals and things in it";
        string joined = clipCount > 1 ? $" It is {clipCount} clips joined into one video, in this order." : string.Empty;
        string cut = removedFootage ? " Footage the editor removed is not shown; where the times jump, something was cut, so never describe what happened in a gap." : string.Empty;
        string write = writeEndSec > writeStartSec
            && (writeStartSec > 0.05 || writeEndSec < totalSec - 0.05)
            ? $"Captions will later be written ONLY for {writeStartSec.ToString("0.0", ci)} s to {writeEndSec.ToString("0.0", ci)} s, but they must make sense with everything before and after it. There are extra pictures around that stretch: describe it in more detail, and include any earlier moment that explains it.\n"
            : string.Empty;
        string notes = string.IsNullOrWhiteSpace(customNotes) ? string.Empty : $"Extra context from the person who made the video: {customNotes.Trim()}\n";
        string invent = game
            ? "Do not invent kills, enemies, wins or losses you cannot see, never guess exact numbers of enemies, and never claim a sound."
            : "Do not invent names, feelings, reasons or numbers you cannot see, and never claim a sound.";
        return $"""
You are about to write live captions for {kind}. BEFORE any caption is written, you must understand the WHOLE edited video from start to end.
These {stills} pictures cover the whole {totalSec.ToString("0", ci)} s video in time order, each labelled with its time in seconds from the start.{joined}{cut}
Look at all of them, from the start to the end and back again, and work out what really happens to {who}: where it starts, what is being tried, what goes wrong or gets tense, the biggest moment, and how it ends.
{write}{notes}Rules:
1. Describe ONLY what the pictures show. {invent} Never say why someone did something unless the pictures show the reason. If something is unclear, say so plainly.
2. "summary": 2 to 4 short sentences telling the story from start to end, like a friend retelling it.
2b. "events": a time-ordered account of what visibly happens, one entry per picture that shows something new ("t" in seconds from the start, "what" one short plain sentence). Include quick things too (an item used, a fall, a hit, a door opening), because they often explain a later moment. When a later moment explains an earlier one, say it in the earlier event's "what" (for example "climbs the hill — later used to look over the area"), but never reveal who wins, who is eliminated or how a fight ends before that moment is shown.
3. "beats": split the video into 3 to 8 back-to-back stretches covering 0 s to {totalSec.ToString("0", ci)} s with no gaps. For each give "start" and "end" (seconds from the video start), "phase" (one of: {string.Join(", ", Phases)}) and "what" (one short sentence about what happens there and why it matters for the story).
4. Phases follow the plot in order: beginning first, then build-up and suspense, the climax at the biggest moment, and the ending last. A short video may skip some phases.
5. "highlights": only the few moments worth talking about — about one per 10 to 15 seconds, at most {MaxHighlights}: {(game ? "a fight starting, a hit or knock, a kill, a close escape, a big decision, the result" : "something surprising, a fall or near miss, a big reaction, a change of place, the ending")}. For each give "t" (seconds from the video start), "why" (a few words) and "kind" (one of: {string.Join(", ", CommentaryEditorial.KindNames.Take(6))}). {(game ? "Walking, looting and calm stretches" : "Calm stretches where nothing changes")} are NOT highlights. A stretch where tension quietly builds belongs in a "suspense" beat, not a highlight. Add "explains" (the time of an EARLIER move) only when the pictures show this moment depending on that move, for example shooting down from the hill climbed earlier; an unrelated event that merely comes later explains nothing, so leave "explains" out.
Return one JSON object with "summary", "events", "beats" and "highlights".
""";
    }

    public static bool TryParse(string? json, double totalSec, out CommentaryStory? story)
    {
        story = null;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(GeminiClient.StripCodeFence(json));
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            string summary = root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? (s.GetString() ?? string.Empty).Trim() : string.Empty;
            var beats = new List<StoryBeat>();
            if (root.TryGetProperty("beats", out var b) && b.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement e in b.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    if (!e.TryGetProperty("start", out var st) || st.ValueKind != JsonValueKind.Number) continue;
                    if (!e.TryGetProperty("end", out var en) || en.ValueKind != JsonValueKind.Number) continue;
                    double a = Math.Clamp(st.GetDouble(), 0, totalSec), z = Math.Clamp(en.GetDouble(), 0, totalSec);
                    if (z <= a) continue;
                    string phase = e.TryGetProperty("phase", out var ph) && ph.ValueKind == JsonValueKind.String ? NormalizePhase(ph.GetString()) : "build-up";
                    string what = e.TryGetProperty("what", out var w) && w.ValueKind == JsonValueKind.String ? (w.GetString() ?? string.Empty).Trim() : string.Empty;
                    if (what.Length == 0) continue;
                    beats.Add(new StoryBeat(a, z, phase, Short(what, 200)));
                }
            }
            var highlights = new List<StoryHighlight>();
            if (root.TryGetProperty("highlights", out var hs) && hs.ValueKind == JsonValueKind.Array)
                foreach (JsonElement e in hs.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("t", out var t) || t.ValueKind != JsonValueKind.Number) continue;
                    double at = t.GetDouble();
                    if (at < 0 || at > totalSec) continue;
                    string why = e.TryGetProperty("why", out var w) && w.ValueKind == JsonValueKind.String ? (w.GetString() ?? string.Empty).Trim() : string.Empty;
                    string? kind = e.TryGetProperty("kind", out var kd) && kd.ValueKind == JsonValueKind.String ? Short((kd.GetString() ?? string.Empty).Trim().ToLowerInvariant(), 24) : null;
                    double? explains = e.TryGetProperty("explains", out var ex) && ex.ValueKind == JsonValueKind.Number && ex.TryGetDouble(out double xs) && double.IsFinite(xs) && xs >= 0 && xs < at ? xs : null;
                    highlights.Add(new StoryHighlight(at, Short(why, 80), string.IsNullOrEmpty(kind) ? null : kind, explains));
                }
            var events = new List<StoryEvent>();
            if (root.TryGetProperty("events", out var evs) && evs.ValueKind == JsonValueKind.Array)
                foreach (JsonElement e in evs.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("t", out var t) || t.ValueKind != JsonValueKind.Number) continue;
                    double at = t.GetDouble();
                    if (at < 0 || at > totalSec) continue;
                    string what = e.TryGetProperty("what", out var w) && w.ValueKind == JsonValueKind.String ? (w.GetString() ?? string.Empty).Trim() : string.Empty;
                    if (what.Length > 0) events.Add(new StoryEvent(at, Short(what, 160)));
                }
            if (summary.Length == 0 && beats.Count == 0 && events.Count == 0) return false;
            story = new CommentaryStory(Short(summary, 600), beats.OrderBy(x => x.Start).Take(MaxBeatsInPrompt).ToList(),
                highlights.OrderBy(h => h.T).Take(MaxHighlights).ToList(), events.OrderBy(x => x.T).Take(MaxEvents).ToList());
            return true;
        }
        catch (JsonException ex)
        {
            RuntimeLog.Swallowed(ex);
            return false;
        }
    }

    internal static string NormalizePhase(string? raw)
    {
        string p = (raw ?? string.Empty).Trim().ToLowerInvariant();
        foreach (string known in Phases)
            if (p.Contains(known.Replace("-", string.Empty), StringComparison.Ordinal) || p.Contains(known, StringComparison.Ordinal)) return known;
        if (p.Contains("build", StringComparison.Ordinal) || p.Contains("rising", StringComparison.Ordinal) || p.Contains("middle", StringComparison.Ordinal)) return "build-up";
        if (p.Contains("tens", StringComparison.Ordinal) || p.Contains("suspens", StringComparison.Ordinal)) return "suspense";
        if (p.Contains("peak", StringComparison.Ordinal) || p.Contains("climax", StringComparison.Ordinal)) return "climax";
        if (p.Contains("end", StringComparison.Ordinal) || p.Contains("resolution", StringComparison.Ordinal)) return "ending";
        if (p.Contains("start", StringComparison.Ordinal) || p.Contains("intro", StringComparison.Ordinal)) return "beginning";
        return "build-up";
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..max];

    public static string Notes(CommentaryStory? story, double partStart, double partEnd)
    {
        if (story == null) return string.Empty;
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("THE WHOLE VIDEO'S STORY (worked out by looking at the entire video first):");
        StoryBeat? now = null;
        double best = 0;
        foreach (StoryBeat b in story.Beats)
        {
            double overlap = Math.Min(b.End, partEnd) - Math.Max(b.Start, partStart);
            if (overlap > best) { best = overlap; now = b; }
        }
        bool endingShown = story.Beats.Count == 0 || ReferenceEquals(now, story.Beats[^1]) || partEnd > story.Beats[^1].Start + 0.01;
        if (story.Summary.Length > 0 && endingShown) sb.AppendLine(story.Summary);
        else if (story.Summary.Length > 0) sb.AppendLine("(How it ends is hidden on purpose, so you cannot spoil it.)");
        if (story.Beats.Count > 0)
        {
            sb.AppendLine("Story beats (seconds from the start of the whole video):");
            foreach (StoryBeat b in story.Beats)
            {
                sb.Append("- ").Append(b.Start.ToString("0", ci)).Append("–").Append(b.End.ToString("0", ci)).Append(" s, ").Append(b.Phase);
                if (b.Start >= partEnd - 0.01 && !ReferenceEquals(b, now)) sb.AppendLine(" (LATER — not shown yet; never mention or hint at how it turns out)");
                else sb.Append(": ").Append(b.What).AppendLine(ReferenceEquals(b, now) ? "   ← THIS PART" : string.Empty);
            }
        }
        if (now != null)
        {
            int i = story.Beats.ToList().IndexOf(now);
            sb.Append("This part is the ").Append(now.Phase).AppendLine(" of the story.");
            if (i > 0) sb.Append("Just before: ").AppendLine(story.Beats[i - 1].What);
            if (i >= 0 && i + 1 < story.Beats.Count) sb.Append("Coming next: the ").Append(story.Beats[i + 1].Phase).AppendLine(" (build toward it without saying what happens).");
        }
        var before = story.Account.Where(e => e.T < partStart).TakeLast(MaxEventsInPrompt / 2).ToList();
        var during = story.Account.Where(e => e.T >= partStart && e.T < partEnd).Take(MaxEventsInPrompt).ToList();
        if (before.Count > 0)
            sb.AppendLine("Already seen by the viewer (seconds from the start of the whole video): " + string.Join("; ", before.Select(e => e.T.ToString("0.0", ci) + " s " + e.What)) + ".");
        if (during.Count > 0)
            sb.AppendLine("What happens in this part (seconds from the start of THIS clip): " + string.Join("; ", during.Select(e => (e.T - partStart).ToString("0.0", ci) + " s " + e.What)) + ".");
        var linked = story.KeyMoments.Where(h => h.Explains is { } x && x >= partStart && x < partEnd).ToList();
        sb.AppendLine(linked.Count > 0
            ? "Moves in this part that the video later shows being used (seconds from the start of THIS clip): " + string.Join("; ", linked.Select(h => (h.Explains!.Value - partStart).ToString("0.0", ci) + " s")) + ". Only for these may you say what the move is for (moment \"setup\"), without revealing what happens later."
            : "No move in this part is shown to be used later: never say why a move is made (no \"setup\" lines).");
        var here = story.KeyMoments.Where(h => h.T >= partStart && h.T < partEnd).ToList();
        sb.AppendLine(here.Count > 0
            ? "KEY MOMENTS IN THIS PART (seconds from the start of THIS clip): " + string.Join("; ", here.Select(h => (h.T - partStart).ToString("0.0", ci) + " s (" + h.Why + ")")) + ". Speak only at these moments, one short line each."
            : "This part has NO key moment: write at most one short line, or none at all.");
        sb.AppendLine("Tell this part as a chapter of that story, not as separate pictures: refer back to what already happened, build tension toward what comes next (without spoiling it), make the climax feel big, and wrap up at the ending. Still only claim what is visible in this part.");
        sb.AppendLine("Do NOT fill quiet stretches with talk; silence is good. After about ten seconds where nothing happens, ONE short observation or joke becomes possible, never required; during suspense stay silent and let it build. Never repeat an action or idea already said; every line must add something new.");
        return sb.ToString();
    }
}
