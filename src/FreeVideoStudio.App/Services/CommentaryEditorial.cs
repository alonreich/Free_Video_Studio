using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Services;

public enum MomentKind
{
    Unspecified,
    Observation,
    Danger,
    Escape,
    Decision,
    Payoff,
    Mistake,
    Surprise,
    Breather,
    Detail,
    Setup
}

public enum SoundEvidenceSource
{
    Unknown,
    Heard,
    Measured,
    NoSoundTrack
}

public readonly record struct TimeSpanSec(double Start, double End)
{
    public double Length => Math.Max(0, End - Start);
}

public sealed record SoundEvidence(IReadOnlyList<TimeSpanSec> Protected, SoundEvidenceSource Source)
{
    public IReadOnlyList<TimeSpanSec>? LikelySpeech { get; init; }
    public static readonly SoundEvidence Unknown = new(Array.Empty<TimeSpanSec>(), SoundEvidenceSource.Unknown);

    public static SoundEvidence Combine(IEnumerable<SoundEvidence> parts)
    {
        var list = parts.ToList();
        if (list.Count == 0) return Unknown;
        var spans = list.SelectMany(p => p.Protected).OrderBy(s => s.Start).ToList();
        SoundEvidenceSource source = list.Any(p => p.Source == SoundEvidenceSource.Heard) ? SoundEvidenceSource.Heard
            : list.Any(p => p.Source == SoundEvidenceSource.Measured) ? SoundEvidenceSource.Measured
            : list.All(p => p.Source == SoundEvidenceSource.NoSoundTrack) ? SoundEvidenceSource.NoSoundTrack
            : SoundEvidenceSource.Unknown;
        return new SoundEvidence(CommentarySound.MergeSpans(spans, 0.05), source)
        {
            LikelySpeech = source == SoundEvidenceSource.Measured
                ? CommentarySound.MergeSpans(list.SelectMany(p => p.LikelySpeech ?? p.Protected), 0.05)
                : null
        };
    }
}

public readonly record struct SpeakingWindow(double StartSec, double EndSec, double EventFromSec, double RoomSec, int MaxWords);

public sealed record MomentCandidate(CaptionLine Line, double EventSec, MomentKind Kind);

public sealed record EditorialContext(
    CommentaryPersonality Mix,
    bool ForVoice,
    double RangeStartSec,
    double RangeEndSec,
    double ClockStartSec,
    OutputTimeline? Timeline = null,
    double TimelineOffsetSec = 0,
    IReadOnlyList<StoryHighlight>? Highlights = null,
    IReadOnlyList<StoryBeat>? Beats = null,
    IReadOnlyList<double>? Kills = null,
    SoundEvidence? Sound = null,
    IReadOnlyList<double>? SceneBreaks = null,
    IReadOnlyList<string>? OtherLines = null,
    CommentaryProfile Profile = CommentaryProfile.OtherGame)
{
    public bool HasStory => Highlights is { Count: > 0 } || Beats is { Count: > 0 };
}

public sealed record EditorialChoice(CaptionLine Line, MomentKind Kind, double EventSec, double MovedBySec, double Score);

public sealed record EditorialDecision(IReadOnlyList<EditorialChoice> Kept, IReadOnlyList<(CaptionLine Line, string Reason)> LeftOut)
{
    public List<CaptionLine> Lines => Kept.Select(k => k.Line).OrderBy(l => l.SourceStartSec).ToList();
}

public static class CommentaryEditorial
{
    public const string Tag = "AIEDITORIAL_01";
    public const double QuietEligibleSec = 10.0;
    public const double MaxDelaySec = 5.0;
    public const double RecoveryMaxDelaySec = 8.0;
    public const double QuietMaxDelaySec = 3.0;
    public const double MomentReachSec = 2.5;
    public const double SetupHorizonSec = 45.0;
    public const double SetupLinkReachSec = 5.0;
    public const double BreatherAfterActionSec = 12.0;
    public const double SameIdeaSec = 1.5;
    public const double SoundPadSec = 0.15;
    public const double LineGuardSec = 0.3;
    public const double SceneToleranceSec = 0.5;
    public const double ScanStepSec = 0.1;
    public const double UnsupportedMistakeConfidence = 0.75;
    public const double StyleWeight = 1.2;
    public const string WindowTag = "AISPEAKWINDOW_01";
    public const string NoRoomReason = "no clear moment";

    public static readonly string[] KindNames = { "danger", "escape", "decision", "payoff", "mistake", "surprise", "breather", "detail", "setup", "observation" };

    public static MomentKind ParseKind(string? raw)
    {
        string k = (raw ?? string.Empty).Trim().ToLowerInvariant();
        foreach (MomentKind m in Enum.GetValues<MomentKind>())
            if (m != MomentKind.Unspecified && k == m.ToString().ToLowerInvariant()) return m;
        if (k.Contains("fail", StringComparison.Ordinal) || k.Contains("blunder", StringComparison.Ordinal) || k.Contains("funny", StringComparison.Ordinal)) return MomentKind.Mistake;
        if (k.Contains("escap", StringComparison.Ordinal) || k.Contains("dodge", StringComparison.Ordinal)) return MomentKind.Escape;
        if (k.Contains("danger", StringComparison.Ordinal) || k.Contains("damage", StringComparison.Ordinal) || k.Contains("threat", StringComparison.Ordinal)) return MomentKind.Danger;
        if (k.Contains("result", StringComparison.Ordinal) || k.Contains("pay", StringComparison.Ordinal) || k.Contains("win", StringComparison.Ordinal)) return MomentKind.Payoff;
        if (k.Contains("calm", StringComparison.Ordinal) || k.Contains("rest", StringComparison.Ordinal) || k.Contains("heal", StringComparison.Ordinal)) return MomentKind.Breather;
        return MomentKind.Unspecified;
    }

    public static bool IsQuietKind(MomentKind k) => k is MomentKind.Observation or MomentKind.Detail;

    public static bool IsNotable(MomentKind k) => k is MomentKind.Danger or MomentKind.Escape or MomentKind.Decision or MomentKind.Payoff
        or MomentKind.Mistake or MomentKind.Surprise;

    private static readonly (MomentKind Kind, double W)[] EnergyAff = { (MomentKind.Danger, 1), (MomentKind.Escape, 1), (MomentKind.Surprise, 1), (MomentKind.Payoff, 0.5) };
    private static readonly (MomentKind Kind, double W)[] TacticalAff = { (MomentKind.Decision, 1), (MomentKind.Payoff, 1), (MomentKind.Setup, 0.8), (MomentKind.Escape, 0.5), (MomentKind.Danger, 0.3) };
    private static readonly (MomentKind Kind, double W)[] CalmAff = { (MomentKind.Breather, 1), (MomentKind.Detail, 1), (MomentKind.Observation, 0.5) };
    private static readonly (MomentKind Kind, double W)[] FunnyAff = { (MomentKind.Mistake, 1), (MomentKind.Detail, 0.5), (MomentKind.Observation, 0.5), (MomentKind.Surprise, 0.4) };
    private static readonly (MomentKind Kind, double W)[] SarcasticAff = { (MomentKind.Mistake, 1), (MomentKind.Observation, 0.4) };

    private static IEnumerable<(double Amount, (MomentKind Kind, double W)[] Aff)> Dimensions(CommentaryPersonality mix)
    {
        var p = mix.Normalized();
        yield return (p.Energy / 4.0, EnergyAff);
        yield return (p.Tactical / 4.0, TacticalAff);
        yield return (Math.Max(0, 2 - p.Energy) / 2.0, CalmAff);
        yield return (p.Funny / 4.0, FunnyAff);
        yield return (p.Sarcastic / 4.0, SarcasticAff);
    }

    public static double Affinity(CommentaryPersonality mix, MomentKind kind)
    {
        double sum = 0, total = 0;
        foreach (var (amount, aff) in Dimensions(mix))
        {
            total += amount;
            foreach (var (k, w) in aff)
                if (k == kind) sum += amount * w;
        }
        return total <= 0 ? 0 : sum / total;
    }

    public static IReadOnlyList<MomentKind> Focus(CommentaryPersonality mix, int take = 3)
        => Enum.GetValues<MomentKind>().Where(k => k != MomentKind.Unspecified)
            .Select(k => (k, a: Affinity(mix, k))).Where(x => x.a >= 0.2)
            .OrderByDescending(x => x.a).ThenBy(x => (int)x.k).Take(take).Select(x => x.k).ToList();

    public static string DescribeFocus(CommentaryPersonality mix, CommentaryProfile profile)
    {
        bool game = CommentaryProfiles.IsGame(profile);
        var parts = Focus(mix).Select(k => k switch
        {
            MomentKind.Danger => game ? "danger: taking damage or being caught out" : "a near miss or something about to go wrong",
            MomentKind.Escape => game ? "a close escape" : "a narrow escape",
            MomentKind.Surprise => "a surprise",
            MomentKind.Decision => game ? "the decision the player makes" : "a choice someone visibly makes",
            MomentKind.Payoff => game ? "how that decision pays off" : "how that choice turns out",
            MomentKind.Setup => "an earlier move that a later moment explains",
            MomentKind.Breather => game ? "a breather after the action" : "a calm moment after something busy",
            MomentKind.Detail => "a small human detail",
            MomentKind.Observation => "a light observation in a long quiet stretch",
            MomentKind.Mistake => game ? "a funny mistake the video clearly shows" : "a small blunder the video clearly shows (kind teasing, never mean)",
            _ => string.Empty,
        }).Where(s => s.Length > 0).ToList();
        return parts.Count == 0 ? string.Empty : "This style notices most: " + string.Join("; ", parts) + ". It does not make you talk more often.";
    }

    private static double ToOut(EditorialContext c, double abs) => c.Timeline?.SourceToOutput(abs - c.TimelineOffsetSec) ?? abs;

    private static double ToAbs(EditorialContext c, double outSec)
        => c.Timeline != null ? c.Timeline.OriginSec + c.Timeline.OutputToSourceRelative(outSec) + c.TimelineOffsetSec : outSec;

    public static double NeededOutSec(CaptionLine line, EditorialContext c)
    {
        double need = c.Mix.MinReadableSec;
        if (c.ForVoice) need = Math.Max(need, FreeVideoStudio.Core.LocalAi.Voice.SpokenWords.EstimateSec(line.Text));
        return need;
    }

    private static IEnumerable<TimeSpanSec> ProtectedOut(EditorialContext c)
        => (c.Sound ?? SoundEvidence.Unknown).Protected.Select(p => new TimeSpanSec(ToOut(c, p.Start), ToOut(c, p.End))).Where(p => p.Length > 0)
            .Select(p => new TimeSpanSec(p.Start - SoundPadSec, p.End + SoundPadSec));

    public static IReadOnlyList<SpeakingWindow> SpeakingWindows(EditorialContext c, double fromAbs, double toAbs)
    {
        double from = ToOut(c, Math.Max(fromAbs, c.RangeStartSec)), to = ToOut(c, Math.Min(toAbs, c.RangeEndSec));
        var sound = CommentarySound.MergeSpans(ProtectedOut(c), 0);
        var hard = (c.SceneBreaks ?? Array.Empty<double>()).Select(b => ToOut(c, b)).ToList();
        var story = (c.Beats ?? Array.Empty<StoryBeat>()).Select(b => ToOut(c, b.Start)).ToList();
        var edges = hard.Concat(story).Where(t => t > from + 0.05 && t < to - 0.05).Prepend(from).Distinct().OrderBy(t => t).ToList();
        var windows = new List<SpeakingWindow>();
        for (int i = 0; i < edges.Count; i++)
        {
            double begin = edges[i], limit = to;
            foreach (double t in hard) if (t > begin + 0.05) limit = Math.Min(limit, t);
            foreach (double t in story) if (t > begin + 0.05) limit = Math.Min(limit, t + SceneToleranceSec);
            double cursor = begin;
            foreach (var span in sound.Append(new TimeSpanSec(limit, limit)))
            {
                double end = Math.Min(limit, span.Start);
                double room = end - cursor - (cursor > begin ? ScanStepSec : 0);
                int words = WordsThatFit(room, c);
                if (words > 0 && (i + 1 >= edges.Count || cursor < edges[i + 1]))
                    windows.Add(new SpeakingWindow(ToAbs(c, cursor), ToAbs(c, end), ToAbs(c, Math.Max(begin, cursor - MaxDelaySec)), room, words));
                cursor = Math.Max(cursor, span.End);
                if (cursor >= limit) break;
            }
        }
        return windows;
    }

    private static int WordsThatFit(double roomSec, EditorialContext c)
    {
        if (roomSec < c.Mix.MinReadableSec - 1e-9) return 0;
        if (!c.ForVoice) return c.Mix.MaxWordsPerLine;
        double words = (roomSec - FreeVideoStudio.Core.LocalAi.Voice.SpokenWords.LeadInSec) * FreeVideoStudio.Core.LocalAi.Voice.SpokenWords.PerSecond;
        return Math.Clamp((int)Math.Floor(words + 1e-6), 0, c.Mix.MaxWordsPerLine);
    }

    public static string? DescribeWindows(EditorialContext c, double partStartAbs, double partEndAbs, bool includeClear = false)
    {
        if (c.Sound is not { Source: SoundEvidenceSource.Measured } sound
            || !includeClear && !sound.Protected.Any(p => p.End > partStartAbs && p.Start < partEndAbs)) return null;
        var windows = SpeakingWindows(c, partStartAbs, partEndAbs);
        string tail = partEndAbs < c.RangeEndSec - 0.05
            ? FormattableString.Invariant($" Something in the last {MaxDelaySec:0} seconds of this clip may still get a very short line, because it can be placed just after this clip ends.")
            : string.Empty;
        if (windows.Count == 0)
            return "Worked out from that check and the story: this clip has NO free moment long enough for a line. This outranks the key moments: return no lines at all, and do not squeeze one in." + tail;
        var said = windows.Select(w => FormattableString.Invariant(
            $"{Math.Max(0, w.StartSec - partStartAbs):0.0}–{Math.Max(0, w.EndSec - partStartAbs):0.0} s ({(c.ForVoice ? "say" : "write")} at most {w.MaxWords} word{(w.MaxWords == 1 ? "" : "s")}, about something that happens at {Math.Max(0, w.EventFromSec - partStartAbs):0.0} s or later)"));
        return "Worked out from that check, the story and the playback speed, these are the ONLY free moments in this clip: " + string.Join("; ", said)
            + $". Put each line inside one of them, after the thing it is about, and keep to its word limit{(c.ForVoice ? " with no pauses inside the line" : "")}. This outranks the key moments: when a key moment has no free moment for it, stay silent about it. Returning no lines is fine." + tail;
    }

    private static MomentKind ResolveKind(MomentCandidate m, EditorialContext c)
    {
        if (m.Kind != MomentKind.Unspecified && m.Kind != MomentKind.Observation) return m.Kind;
        var near = (c.Highlights ?? Array.Empty<StoryHighlight>())
            .Where(h => Math.Abs(h.T - m.EventSec) <= MomentReachSec)
            .OrderBy(h => Math.Abs(h.T - m.EventSec)).FirstOrDefault();
        if (near != null && ParseKind(near.Kind) is var hk && hk != MomentKind.Unspecified) return hk;
        if (m.Kind == MomentKind.Observation) return MomentKind.Observation;
        bool nearKill = (c.Kills ?? Array.Empty<double>()).Any(k => Math.Abs(k - m.EventSec) <= MomentReachSec);
        if (near != null || nearKill) return MomentKind.Payoff;
        return c.HasStory ? MomentKind.Observation : MomentKind.Unspecified;
    }

    public static double Score(MomentCandidate m, MomentKind kind, EditorialContext c)
    {
        double s = m.Line.Confidence;
        if ((c.Highlights ?? Array.Empty<StoryHighlight>()).Any(h => Math.Abs(h.T - m.EventSec) <= MomentReachSec
                || (h.T >= m.Line.SourceStartSec - 0.5 && h.T <= m.Line.SourceEndSec + 0.5)))
            s += 1.0;
        if ((c.Kills ?? Array.Empty<double>()).Any(k => k >= m.EventSec - 1.5 && k <= Math.Max(m.EventSec, m.Line.SourceEndSec) + 1.0)) s += 0.6;
        s += Math.Min(0.3, (m.Line.Emphasis?.Count ?? 0) * 0.1);
        s += StyleWeight * Affinity(c.Mix, kind);
        return s;
    }

    public static IReadOnlyList<(MomentCandidate Candidate, MomentKind Kind, double Score)> Rank(IReadOnlyList<MomentCandidate> candidates, EditorialContext c)
        => candidates.Select(m => { var k = ResolveKind(m, c); return (m, k, Score(m, k, c)); })
            .OrderByDescending(x => x.Item3).ThenBy(x => x.m.EventSec).ToList();

    private static IReadOnlyList<double> NotableTimes(IReadOnlyList<(MomentCandidate Candidate, MomentKind Kind, double Score)> ranked, EditorialContext c)
        => (c.Highlights ?? Array.Empty<StoryHighlight>()).Select(h => h.T)
            .Concat(c.Kills ?? Array.Empty<double>())
            .Concat(ranked.Where(r => IsNotable(r.Kind)).Select(r => r.Candidate.EventSec))
            .OrderBy(t => t).ToList();

    public static double UneventfulOutSecBefore(double eventAbs, IReadOnlyList<double> notableAbs, IEnumerable<double> spokenAbs, EditorialContext c)
    {
        double last = c.ClockStartSec;
        foreach (double t in notableAbs.Concat(spokenAbs))
            if (t < eventAbs - 0.05 && t > last) last = t;
        return ToOut(c, eventAbs) - ToOut(c, last);
    }

    private static StoryBeat? BeatAt(EditorialContext c, double abs)
        => (c.Beats ?? Array.Empty<StoryBeat>()).FirstOrDefault(b => abs >= b.Start && abs < b.End);

    private static string? Eligibility(MomentCandidate m, MomentKind kind, EditorialContext c, IReadOnlyList<double> notable, IReadOnlyList<EditorialChoice> kept)
    {
        IEnumerable<double> spoken = kept.Select(k => k.EventSec);
        double ev = m.EventSec;
        if (kind == MomentKind.Mistake)
        {
            bool supported = (c.Highlights ?? Array.Empty<StoryHighlight>()).Any(h => Math.Abs(h.T - ev) <= MomentReachSec)
                || (c.Kills ?? Array.Empty<double>()).Any(k => Math.Abs(k - ev) <= MomentReachSec)
                || m.Line.Confidence >= UnsupportedMistakeConfidence;
            if (!supported) return "a joke about a mistake the video does not clearly show";
        }
        if (kind == MomentKind.Setup)
        {
            bool linked = (c.Highlights ?? Array.Empty<StoryHighlight>()).Any(h => h.T > ev + 0.5 && h.T <= ev + SetupHorizonSec
                && h.Explains is { } x && Math.Abs(x - ev) <= SetupLinkReachSec);
            if (!linked) return "it gives a reason for the move that the video never shows";
            return null;
        }
        bool quiet = IsQuietKind(kind) || kind == MomentKind.Breather;
        if (!quiet) return null;
        if (kind == MomentKind.Breather && notable.Any(t => t <= ev && ev - t <= BreatherAfterActionSec)) return null;
        if (BeatAt(c, ev) is { Phase: "suspense" }) return "the suspense is building; silence works better";
        double evOut = ToOut(c, ev);
        if (kept.Any(k => (IsQuietKind(k.Kind) || k.Kind == MomentKind.Breather) && ToOut(c, k.EventSec) > evOut && ToOut(c, k.EventSec) - evOut < QuietEligibleSec - 0.001))
            return $"another quiet remark follows within {QuietEligibleSec:0} s";
        double dull = UneventfulOutSecBefore(ev, notable, spoken, c);
        return dull >= QuietEligibleSec - 0.001 ? null : $"only {dull.ToString("0.0", CultureInfo.InvariantCulture)} s of quiet so far (a quiet remark needs about {QuietEligibleSec:0} s)";
    }

    private static string BoundaryName(EditorialContext c, double eventOut, double limit)
    {
        if (Math.Abs(limit - NextBreakOut(c, eventOut, c.SceneBreaks ?? Array.Empty<double>(), 0)) < 1e-6) return "the next cut or joined clip";
        if (Math.Abs(limit - ToOut(c, c.RangeEndSec)) < 1e-6) return "the end of the selection";
        return "the next part of the story";
    }

    private static double NextBreakOut(EditorialContext c, double eventOut, IEnumerable<double> breaksAbs, double tolerance)
    {
        double end = double.PositiveInfinity;
        foreach (double b in breaksAbs)
        {
            double bo = ToOut(c, b);
            if (bo > eventOut + 0.05 && bo + tolerance < end) end = bo + tolerance;
        }
        return end;
    }

    public static (double StartOut, double EndOut)? FindSlot(MomentCandidate m, MomentKind kind, EditorialContext c, IReadOnlyList<TimeSpanSec> keptOut)
        => FindSlot(m, kind, c, keptOut, NotableTimes(Rank([m], c), c), out _);
    private static (double StartOut, double EndOut)? FindSlot(MomentCandidate m, MomentKind kind, EditorialContext c,
        IReadOnlyList<TimeSpanSec> keptOut, IReadOnlyList<double> notable, out string reason, bool allowShortening = false)
    {
        var sound = c.Sound ?? SoundEvidence.Unknown;
        var blocked = ProtectedOut(c).Concat(keptOut.Select(k => new TimeSpanSec(k.Start - LineGuardSec, k.End + LineGuardSec)));
        var occupied = CommentarySound.MergeSpans(blocked, 0);
        double eventOut = ToOut(c, Math.Clamp(m.EventSec, c.RangeStartSec, c.RangeEndSec));
        double need = allowShortening ? c.Mix.MinReadableSec : NeededOutSec(m.Line, c);
        double wanted = Math.Max(NeededOutSec(m.Line, c), ToOut(c, m.Line.SourceEndSec) - ToOut(c, m.Line.SourceStartSec));
        double limit = Math.Min(ToOut(c, c.RangeEndSec), Math.Min(
            NextBreakOut(c, eventOut, c.SceneBreaks ?? Array.Empty<double>(), 0),
            NextBreakOut(c, eventOut, (c.Beats ?? Array.Empty<StoryBeat>()).Select(b => b.Start), SceneToleranceSec)));
        double earliest = Math.Max(ToOut(c, c.RangeStartSec), eventOut);
        double latest = eventOut + (IsQuietKind(kind) ? QuietMaxDelaySec : MaxDelaySec);
        double recoveryEnd = double.NegativeInfinity;
        if (c.Profile == CommentaryProfile.Fortnite && sound.Source == SoundEvidenceSource.Measured &&
            kind is MomentKind.Escape or MomentKind.Decision or MomentKind.Breather && BeatAt(c, m.EventSec) is { } beat &&
            (c.Highlights ?? []).Any(h => Math.Abs(h.T - m.EventSec) <= MomentReachSec && ParseKind(h.Kind) == kind))
        {
            recoveryEnd = Math.Min(ToOut(c, beat.End), NextBreakOut(c, eventOut, notable, 0));
        }
        double cursor = Math.Round(earliest, 3), best = 0;
        double? late = null;
        foreach (var span in occupied.Append(new TimeSpanSec(limit, limit)))
        {
            if (cursor >= limit) break;
            if (span.End <= cursor) continue;
            bool recovery = cursor > latest + 1e-6 && cursor <= eventOut + RecoveryMaxDelaySec + 1e-6 && cursor + need <= recoveryEnd &&
                !keptOut.Any(k => k.End + LineGuardSec > eventOut && k.Start - LineGuardSec < cursor);
            double available = Math.Min(limit, span.Start) - cursor;
            if (cursor <= latest + 1e-6 || recovery)
            {
                if (recovery) available = Math.Min(available, recoveryEnd - cursor);
                best = Math.Max(best, available);
                if (available >= need - 1e-9)
                {
                    reason = string.Empty;
                    double extra = Math.Floor((Math.Min(available, wanted) - need + 1e-9) / ScanStepSec);
                    return (cursor, cursor + need + Math.Max(0, extra) * ScanStepSec);
                }
            }
            else if (available >= need && late == null) late = cursor;
            cursor = Math.Round(earliest + Math.Ceiling((span.End - earliest - 1e-9) / ScanStepSec) * ScanStepSec, 3);
        }
        string purpose = need > c.Mix.MinReadableSec ? "speaking" : "reading";
        reason = FormattableString.Invariant($"{NoRoomReason}: {purpose} needs {need:0.00} s; largest eligible gap {best:0.00} s");
        if (late.HasValue) reason += FormattableString.Invariant($"; next fitting gap starts at {late.Value:0.00} s on the finished video, past the delay limit");
        else
        {
            double scene = Math.Max(0, limit - earliest);
            if (scene < need) reason += FormattableString.Invariant($"; only {scene:0.00} s left before {BoundaryName(c, eventOut, limit)}");
            if (best < Math.Min(scene, latest - earliest) - 1e-6)
                reason += keptOut.Count > 0 ? "; protected sound or another caption covers the rest" : "; protected sound covers the rest";
        }
        return null;
    }

    public static EditorialDecision Decide(IReadOnlyList<MomentCandidate> candidates, EditorialContext c, CommentaryChattiness chattiness, bool allowShortening = false)
    {
        var ranked = Rank(candidates, c);
        var notable = NotableTimes(ranked, c);
        double gap = CommentaryPacing.MinGapSec(chattiness);
        var kept = new List<EditorialChoice>();
        var keptOut = new List<TimeSpanSec>();
        var left = new List<(CaptionLine, string)>();
        foreach (var (m, kind, score) in ranked)
        {
            string? why = Eligibility(m, kind, c, notable, kept);
            if (why == null && kept.Any(k => CommentaryPacing.Similar(k.Line.Text, m.Line.Text))) why = "it repeats an idea already said";
            if (why == null && kept.Any(k => k.Kind == kind && kind != MomentKind.Unspecified && Math.Abs(k.EventSec - m.EventSec) <= SameIdeaSec)) why = "another line already covers this moment";
            if (why == null && (c.OtherLines ?? Array.Empty<string>()).Any(t => CommentaryPacing.Similar(t, m.Line.Text))) why = "it repeats a line already in the video";
            if (why != null) { left.Add((m.Line, why)); continue; }
            var slot = FindSlot(m, kind, c, keptOut, notable, out var reason);
            if (slot == null && allowShortening && c.ForVoice)
                slot = FindSlot(m, kind, c, keptOut, notable, out _, allowShortening: true);
            if (slot is not { } at)
            {
                bool crowded = keptOut.Count > 0 && FindSlot(m, kind, c, [], notable, out _) != null;
                left.Add((m.Line, crowded ? "too close to a stronger line" : reason));
                continue;
            }
            if (keptOut.Any(k => Math.Abs(k.Start - at.StartOut) < gap - 1e-6)) { left.Add((m.Line, "too close to a stronger line")); continue; }
            double s = ToAbs(c, at.StartOut), e = Math.Max(s + 0.05, ToAbs(c, at.EndOut));
            s = Math.Clamp(s, c.RangeStartSec, c.RangeEndSec);
            e = Math.Clamp(e, s, c.RangeEndSec);
            var placed = m.Line with { SourceStartSec = s, SourceEndSec = e, LimitVoiceToLine = true };
            kept.Add(new EditorialChoice(placed, kind, m.EventSec, at.StartOut - ToOut(c, m.EventSec), score));
            keptOut.Add(new TimeSpanSec(at.StartOut, at.EndOut));
        }
        return new EditorialDecision(kept.OrderBy(k => k.Line.SourceStartSec).ToList(), left);
    }

    public static EditorialDecision PickRewrite(IReadOnlyList<MomentCandidate> candidates, EditorialContext c)
    {
        var ranked = Rank(candidates, c);
        var notable = NotableTimes(ranked, c);
        double windowOut = ToOut(c, c.RangeEndSec) - ToOut(c, c.RangeStartSec);
        var left = new List<(CaptionLine, string)>();
        foreach (var (m, kind, score) in ranked
                     .OrderByDescending(r => !c.ForVoice || NeededOutSec(r.Candidate.Line, c) <= windowOut + NarrationRoomSec)
                     .ThenByDescending(r => r.Score))
        {
            string? why = null;
            if (kind == MomentKind.Mistake || kind == MomentKind.Setup) why = Eligibility(m, kind, c, notable, Array.Empty<EditorialChoice>());
            if (why == null && (c.OtherLines ?? Array.Empty<string>()).Any(t => CommentaryPacing.Similar(t, m.Line.Text))) why = "it repeats a line already in the video";
            if (why != null) { left.Add((m.Line, why)); continue; }
            var line = m.Line with { SourceStartSec = c.RangeStartSec, SourceEndSec = c.RangeEndSec };
            return new EditorialDecision(new[] { new EditorialChoice(line, kind, m.EventSec, 0, score) }, left);
        }
        return new EditorialDecision(Array.Empty<EditorialChoice>(), left);
    }

    public const double NarrationRoomSec = 0.5;
}
