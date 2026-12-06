using System;
using System.Collections.Generic;
using System.Globalization;

namespace FreeVideoStudio.Core.Media;

public readonly record struct MusicEnvelope(double FileStartSec, double PlaySec, double FadeInSec, double FadeOutSec)
{
    public bool IsFlat => FadeInSec <= 0.001 && FadeOutSec <= 0.001;
}

public static class MusicPreviewEnvelope
{
    public const double EdgeToleranceMs = 50.0;

    public static bool LeadFadeIn(double musicStartMs, double videoStartMs) => musicStartMs <= videoStartMs + EdgeToleranceMs;

    public static bool TailFadeOut(double musicEndMs, double videoEndMs) => musicEndMs <= videoEndMs + EdgeToleranceMs;

    public static MusicEnvelope For(IReadOnlyList<MusicBedSegment> plan, int index, bool leadFadeIn = true, bool tailFadeOut = true)
    {
        if (plan == null || index < 0 || index >= plan.Count) return new MusicEnvelope(0, 0, 0, 0);
        var s = plan[index];
        bool first = index == 0, last = index == plan.Count - 1;
        double lead = Math.Max(0.0, s.LeadInSec);
        double play = Math.Max(0.01, s.DurationSec + lead);
        if (play <= 0.1) return new MusicEnvelope(s.FileOffsetSec, play, 0, 0);
        double half = play / 2.0;
        double fadeIn = first ? (leadFadeIn ? Math.Min(AudioFilterChain.EdgeFadeSec, half) : 0.0) : Math.Min(lead, half);
        double fadeOut = last ? (tailFadeOut ? Math.Min(AudioFilterChain.EdgeFadeSec, half) : 0.0) : Math.Min(MusicCrossfade.OutgoingFadeSec, half);
        return new MusicEnvelope(s.FileOffsetSec, play, fadeIn > 0.001 ? fadeIn : 0, fadeOut > 0.001 ? fadeOut : 0);
    }

    public static double GainAt(MusicEnvelope e, double fileSec)
    {
        double tau = fileSec - e.FileStartSec;
        double g = 1.0;
        if (e.FadeInSec > 0) g *= Math.Clamp(tau / e.FadeInSec, 0.0, 1.0);
        if (e.FadeOutSec > 0) g *= Math.Clamp((e.PlaySec - tau) / e.FadeOutSec, 0.0, 1.0);
        return g;
    }

    private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    public static string? Expression(MusicEnvelope e)
    {
        if (e.IsFlat) return null;
        var parts = new List<string>(2);
        if (e.FadeInSec > 0) parts.Add($"clip((t-{F(e.FileStartSec)})/{F(e.FadeInSec)},0,1)");
        if (e.FadeOutSec > 0) parts.Add($"clip(({F(e.FileStartSec + e.PlaySec)}-t)/{F(e.FadeOutSec)},0,1)");
        return string.Join("*", parts);
    }

    public static string? Graph(MusicEnvelope e) => Expression(e) is { } x ? $"volume=volume='{x}':eval=frame" : null;
}
