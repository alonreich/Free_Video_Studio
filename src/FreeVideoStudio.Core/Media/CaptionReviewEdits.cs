using System;
using System.Collections.Generic;
using System.Linq;

namespace FreeVideoStudio.Core.Media;

public static class CaptionReviewEdits
{
    public const string Tag = "AICAPTIONREVIEW_01";
    public const double MinLineSec = 0.5;
    public const double NewLineSec = 2.0;
    public const double Gap = 0.05;

    public static IReadOnlyList<CaptionLine> Lines(CaptionTrack? track)
        => track?.Lines?.OrderBy(l => l.SourceStartSec).ToList() ?? new List<CaptionLine>();

    public static CaptionTrack SetText(CaptionTrack track, int id, string text)
    {
        string clean = (text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (clean.Length == 0) return Delete(track, id);
        return Replace(track, id, l => string.Equals(l.Text, clean, StringComparison.Ordinal) ? l : l with
        {
            Text = clean,
            Words = CaptionTimeline.DistributeWords(clean, l.SourceStartSec, l.SourceEndSec),
            Emphasis = KeepWords(l.Emphasis, clean),
            Pronunciations = KeepHints(l.Pronunciations, clean),
        });
    }

    public static CaptionTrack Delete(CaptionTrack track, int id)
        => track with { Lines = Lines(track).Where(l => l.Id != id).ToList() };

    public static CaptionTrack SetTimes(CaptionTrack track, int id, double startSec, double endSec, double minSec, double maxSec)
    {
        double s = Math.Clamp(startSec, minSec, Math.Max(minSec, maxSec - MinLineSec));
        double e = Math.Clamp(Math.Max(endSec, s + MinLineSec), s + MinLineSec, Math.Max(s + MinLineSec, maxSec));
        return Replace(track, id, l => l with
        {
            SourceStartSec = s,
            SourceEndSec = e,
            Words = CaptionTimeline.DistributeWords(l.Text, s, e),
        });
    }

    public static CaptionTrack Move(CaptionTrack track, int id, double deltaSec, double minSec, double maxSec)
    {
        var line = Lines(track).FirstOrDefault(l => l.Id == id);
        if (line == null) return track;
        double dur = Math.Min(line.SourceEndSec - line.SourceStartSec, Math.Max(MinLineSec, maxSec - minSec));
        double s = Math.Clamp(line.SourceStartSec + deltaSec, minSec, Math.Max(minSec, maxSec - dur));
        return SetTimes(track, id, s, s + dur, minSec, maxSec);
    }

    public static CaptionTrack MoveTo(CaptionTrack track, int id, double startSec, double minSec, double maxSec)
    {
        var line = Lines(track).FirstOrDefault(l => l.Id == id);
        return line == null ? track : Move(track, id, startSec - line.SourceStartSec, minSec, maxSec);
    }

    public static CaptionTrack Resize(CaptionTrack track, int id, double deltaSec, double minSec, double maxSec)
    {
        var line = Lines(track).FirstOrDefault(l => l.Id == id);
        return line == null ? track : SetTimes(track, id, line.SourceStartSec, line.SourceEndSec + deltaSec, minSec, maxSec);
    }

    public static (CaptionTrack Track, int Id) Add(CaptionTrack track, double atSec, string text, double minSec, double maxSec)
    {
        var lines = Lines(track);
        int id = lines.Count == 0 ? 1 : lines.Max(l => l.Id) + 1;
        double s = Math.Clamp(atSec, minSec, Math.Max(minSec, maxSec - MinLineSec));
        double e = Math.Min(maxSec, s + NewLineSec);
        var next = lines.FirstOrDefault(l => l.SourceStartSec > s + Gap);
        if (next != null && next.SourceStartSec - Gap - s >= MinLineSec) e = Math.Min(e, next.SourceStartSec - Gap);
        e = Math.Max(e, Math.Min(maxSec, s + MinLineSec));
        string clean = (text ?? string.Empty).Trim();
        if (clean.Length == 0) clean = "New line";
        var added = new CaptionLine(id, s, e, clean, Words: CaptionTimeline.DistributeWords(clean, s, e));
        var all = lines.Append(added).OrderBy(l => l.SourceStartSec).ToList();
        return (track with { Lines = all }, id);
    }

    public static int? LineAt(CaptionTrack? track, double sec)
        => Lines(track).FirstOrDefault(l => sec >= l.SourceStartSec && sec < l.SourceEndSec)?.Id;

    public const string MakeRoomTag = "CAPTIONROOM_01";

    public static CaptionTrack MakeRoom(CaptionTrack track, double maxSec)
    {
        var lines = Lines(track).ToList();
        bool changed = false;
        for (int i = 1; i < lines.Count; i++)
        {
            var prev = lines[i - 1];
            var cur = lines[i];
            double need = prev.SourceEndSec + Gap - cur.SourceStartSec;
            if (need <= 0.0005) continue;
            double len = cur.SourceEndSec - cur.SourceStartSec;
            double s = cur.SourceStartSec + need;
            double e = Math.Min(maxSec, s + len);
            if (e - s < MinLineSec) continue;
            lines[i] = cur with { SourceStartSec = s, SourceEndSec = e, Words = CaptionTimeline.DistributeWords(cur.Text, s, e) };
            changed = true;
        }
        return changed ? track with { Lines = lines } : track;
    }

    public static IReadOnlyList<int> ChangedText(CaptionTrack? before, CaptionTrack? after)
    {
        var old = Lines(before).ToDictionary(l => l.Id, l => l.Text);
        return Lines(after)
            .Where(l => !old.TryGetValue(l.Id, out var t) || !string.Equals(t, l.Text, StringComparison.Ordinal))
            .Select(l => l.Id)
            .ToList();
    }

    public static IReadOnlyList<int> Overlapping(CaptionTrack? track)
    {
        var lines = Lines(track);
        var ids = new List<int>();
        for (int i = 1; i < lines.Count; i++)
            if (lines[i].SourceStartSec < lines[i - 1].SourceEndSec - 0.01)
            {
                if (!ids.Contains(lines[i - 1].Id)) ids.Add(lines[i - 1].Id);
                ids.Add(lines[i].Id);
            }
        return ids;
    }

    public static CaptionTrack ApplyPronunciations(CaptionTrack track, IReadOnlyDictionary<int, IReadOnlyList<CaptionPronunciation>> hints)
    {
        if (hints.Count == 0) return track;
        return track with
        {
            Lines = Lines(track).Select(l =>
            {
                if (!hints.TryGetValue(l.Id, out var fresh)) return l;
                var merged = (KeepHints(l.Pronunciations, l.Text) ?? Array.Empty<CaptionPronunciation>())
                    .Where(h => !fresh.Any(f => string.Equals(f.Word, h.Word, StringComparison.OrdinalIgnoreCase)))
                    .Concat(fresh.Where(f => ContainsWord(l.Text, f.Word)))
                    .ToList();
                return l with { Pronunciations = merged.Count == 0 ? null : merged };
            }).ToList(),
        };
    }

    public static bool ContainsWord(string text, string word)
    {
        if (string.IsNullOrWhiteSpace(word) || string.IsNullOrEmpty(text)) return false;
        string w = word.Trim();
        for (int at = text.IndexOf(w, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(w, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            bool startOk = at == 0 || !IsWordChar(text[at - 1]);
            int end = at + w.Length;
            bool endOk = end >= text.Length || !IsWordChar(text[end])
                || (text[end] is '\'' or '’' && (end + 1 >= text.Length || !IsWordChar(text[end + 1]) || char.ToLowerInvariant(text[end + 1]) == 's'));
            if (startOk && endOk) return true;
        }
        return false;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '\'' or '’';

    private static CaptionTrack Replace(CaptionTrack track, int id, Func<CaptionLine, CaptionLine> change)
        => track with { Lines = Lines(track).Select(l => l.Id == id ? change(l) : l).OrderBy(l => l.SourceStartSec).ToList() };

    private static IReadOnlyList<CaptionPronunciation>? KeepHints(IReadOnlyList<CaptionPronunciation>? hints, string text)
    {
        if (hints == null) return null;
        var kept = hints.Where(h => ContainsWord(text, h.Word)).ToList();
        return kept.Count == 0 ? null : kept;
    }

    private static IReadOnlyList<string>? KeepWords(IReadOnlyList<string>? words, string text)
    {
        if (words == null) return null;
        var kept = words.Where(w => ContainsWord(text, w)).ToList();
        return kept.Count == 0 ? null : kept;
    }
}
