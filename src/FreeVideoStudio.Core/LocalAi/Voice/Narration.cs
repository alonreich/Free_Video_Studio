using System;
using System.Collections.Generic;
using System.Linq;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public sealed record NarrationSlot(
    int LineId,
    string Text,
    IReadOnlyList<CaptionPronunciation>? Hints,
    double SourceStartSec,
    double OutputStartSec,
    double WindowSec,
    double RoomAfterSec,
    IReadOnlyList<string>? Emphasis = null,
    bool LimitVoiceToLine = false)
{
    public double BudgetSec => LimitVoiceToLine ? WindowSec : NarrationFit.Budget(WindowSec, RoomAfterSec);
}

public readonly record struct FitDecision(float Speed, bool NeedsShorterText);

public static class NarrationFit
{
    public const string Tag = "NARRATIONFIT_01";
    public const float MaxSpeedUp = 1.12f;
    public const double BreathSec = 0.25;
    public const double FadeOutSec = 0.08;
    public const double NaturalTolerance = 1.03;
    public const string WordsFirstTag = "VOICEFITORDER_01";

    public static double Budget(double windowSec, double roomAfterSec)
        => Math.Max(Math.Max(0, windowSec), Math.Max(0, windowSec) + Math.Max(0, roomAfterSec) - BreathSec);

    public static FitDecision Decide(double naturalSec, double budgetSec)
    {
        if (naturalSec <= budgetSec || budgetSec <= 0) return new FitDecision(1f, budgetSec <= 0 && naturalSec > 0);
        double need = naturalSec / budgetSec;
        float speed = (float)Math.Min(MaxSpeedUp, Math.Ceiling(need * 100) / 100);
        return new FitDecision(speed, need > NaturalTolerance);
    }

    public static float[] TrimToBudget(float[] samples, double budgetSec, int sampleRate, out bool trimmed)
    {
        int max = (int)Math.Floor(Math.Max(0, budgetSec) * sampleRate);
        trimmed = samples.Length > max;
        if (!trimmed) return samples;
        var cut = new float[max];
        Array.Copy(samples, cut, max);
        int fade = Math.Min(max, (int)Math.Round(FadeOutSec * sampleRate));
        for (int i = 0; i < fade; i++)
            cut[max - fade + i] *= 1f - (i + 1) / (float)fade;
        return cut;
    }
}

public static class NarrationPlanner
{
    public static IReadOnlyList<NarrationSlot> Slots(CaptionTrack track, OutputTimeline timeline)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(timeline);
        if (track.Lines is not { Count: > 0 }) return Array.Empty<NarrationSlot>();
        var byId = new Dictionary<int, CaptionLine>();
        foreach (var l in track.Lines) byId.TryAdd(l.Id, l);
        var mapped = CaptionTimeline.Map(track, timeline)
            .Where(m => byId.ContainsKey(m.Id) && m.OutputEndSec > m.OutputStartSec)
            .OrderBy(m => m.OutputStartSec)
            .ToList();
        double total = timeline.TotalOutputSeconds;
        var slots = new List<NarrationSlot>(mapped.Count);
        for (int i = 0; i < mapped.Count; i++)
        {
            var m = mapped[i];
            var src = byId[m.Id];
            double nextStart = i + 1 < mapped.Count ? mapped[i + 1].OutputStartSec : total;
            double room = Math.Max(0, nextStart - m.OutputEndSec);
            slots.Add(new NarrationSlot(m.Id, src.Text, src.Pronunciations, src.SourceStartSec,
                m.OutputStartSec, m.OutputEndSec - m.OutputStartSec, room, src.Emphasis, src.LimitVoiceToLine));
        }
        return slots;
    }
}

public sealed record NarrationBed(float[] Samples, IReadOnlyList<SpeechSpan> Spans, double AnchorOutputSec)
{
    public double Seconds => Samples.Length / (double)KokoroVoice.SampleRate;

    public static NarrationBed Compose(IReadOnlyList<(double OutputStartSec, float[] Samples)> lines)
    {
        var placed = lines.Where(l => l.Samples.Length > 0).OrderBy(l => l.OutputStartSec).ToList();
        if (placed.Count == 0) return new NarrationBed(Array.Empty<float>(), Array.Empty<SpeechSpan>(), 0);
        int rate = KokoroVoice.SampleRate;
        double anchor = placed[0].OutputStartSec;
        int length = 0;
        var offsets = new int[placed.Count];
        for (int i = 0; i < placed.Count; i++)
        {
            offsets[i] = (int)Math.Round((placed[i].OutputStartSec - anchor) * rate);
            length = Math.Max(length, offsets[i] + placed[i].Samples.Length);
        }
        var bed = new float[length];
        var spans = new List<SpeechSpan>(placed.Count);
        for (int i = 0; i < placed.Count; i++)
        {
            var s = placed[i].Samples;
            for (int k = 0; k < s.Length; k++) bed[offsets[i] + k] = Math.Clamp(bed[offsets[i] + k] + s[k], -1f, 1f);
            spans.Add(new SpeechSpan(offsets[i] / (double)rate, (offsets[i] + s.Length) / (double)rate));
        }
        return new NarrationBed(bed, spans, anchor);
    }

    public VoiceOverTake ToTake(string path, double sourceAnchorSec, OutputTimeline timeline)
        => new(path, sourceAnchorSec, AnchorOutputSec - timeline.SourceToOutput(sourceAnchorSec), Seconds,
            GameDip: VoiceDuck.NarrationGameDip, Spans: Spans);
}
