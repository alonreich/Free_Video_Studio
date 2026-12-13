using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FreeVideoStudio.Core.Media;

public readonly record struct DuckWindow(double StartSec, double EndSec, double Weight);

public static class VoiceDuck
{
    public const string Tag = "NARRATIONDIP_01";

    public const double NarrationGameDip = 0.35;

    public static double WeightFor(double gameDip) => Math.Clamp(gameDip / AudioFilterChain.VoiceDuckDepth, 0, 1);

    public const string ChoiceTag = "NARRATIONCHOICE_01";

    public static IEnumerable<DuckWindow> GameWindows(VoiceOverTake take, double outputStartSec, double durationSec, bool userDuckOn)
    {
        if (take.IsNarration) yield break;
        if (userDuckOn)
            yield return new DuckWindow(outputStartSec, outputStartSec + durationSec, 1);
    }

    public static IEnumerable<DuckWindow> NarrationWindows(VoiceOverTake take, double outputStartSec, double durationSec)
    {
        if (!take.Protects) yield break;
        if (take.Spans is { Count: > 0 } spans)
        {
            foreach (var sp in spans)
                if (sp.EndSec > sp.StartSec) yield return new DuckWindow(outputStartSec + sp.StartSec, outputStartSec + sp.EndSec, 1);
        }
        else yield return new DuckWindow(outputStartSec, outputStartSec + durationSec, 1);
    }

    public static string Describe(VoiceOverTake take) => !take.Protects
        ? "game and music stay at full volume while the AI voice speaks"
        : $"while the AI voice speaks the game and music are {(take.Ducks ? $"lowered {take.GameDip!.Value:P0}" : "not lowered")} and {(take.Carve ? "EQ-carved at 2.5 kHz" : "not carved")}";

    public static IEnumerable<DuckWindow> MusicWindows(VoiceOverTake take, double outputStartSec, double durationSec, bool protectOn)
    {
        if (take.GameDip is null && protectOn)
            yield return new DuckWindow(outputStartSec, outputStartSec + durationSec, 1);
    }

    public static double PulseAt(double t, IEnumerable<DuckWindow> windows)
    {
        double sum = 0;
        double r = AudioFilterChain.VoiceRampSec;
        foreach (var w in windows)
        {
            double up = Math.Clamp((t - (w.StartSec - r)) / r, 0, 1);
            double down = Math.Clamp(((w.EndSec + r) - t) / r, 0, 1);
            sum += w.Weight * up * down;
        }
        return Math.Clamp(sum, 0, 1);
    }

    public static string? PulseExpr(IEnumerable<DuckWindow> windows)
    {
        var conditions = new List<string>();
        foreach (var w in windows)
        {
            string sStr = w.StartSec.ToString(CultureInfo.InvariantCulture);
            string eStr = w.EndSec.ToString(CultureInfo.InvariantCulture);
            string ramp = $"clip((t-({sStr}-0.3))/0.3,0,1)*clip((({eStr}+0.3)-t)/0.3,0,1)";
            conditions.Add(w.Weight >= 1 ? ramp : $"{w.Weight.ToString("0.####", CultureInfo.InvariantCulture)}*{ramp}");
        }
        return conditions.Count == 0 ? null : $"clip({string.Join("+", conditions)},0,1)";
    }

    public static int CountNarration(IEnumerable<VoiceOverTake> takes) => takes.Count(t => t.IsNarration);
}
