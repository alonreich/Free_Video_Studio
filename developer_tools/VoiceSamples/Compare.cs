using System.Globalization;
using System.Text;
using FreeVideoStudio.Core.LocalAi.Voice;

namespace FreeVideoStudio.Tools.VoiceSamples;

internal static class Compare
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    public static string Run(string before, string after)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Before: " + before);
        sb.AppendLine("After:  " + after);
        foreach (string voice in new[] { "Female", "Male" })
        {
            sb.AppendLine($"== {voice} ==");
            foreach (var s in Program.Samples)
            {
                string name = $"{voice}_{s.Name}.wav";
                sb.AppendLine($"{s.Name}: \"{s.Text}\"");
                sb.AppendLine("   before: " + Line(Path.Combine(before, name)));
                sb.AppendLine("   after:  " + Line(Path.Combine(after, name)));
            }
            foreach (string dir in new[] { before, after })
            {
                string he = Path.Combine(dir, $"{voice}_05_stress_he.wav"), loot = Path.Combine(dir, $"{voice}_06_stress_loot.wav");
                if (NarrationBuilder.TryReadWav(he, out var a) && NarrationBuilder.TryReadWav(loot, out var b))
                    sb.AppendLine($"   stress 'he' vs 'loot' ({(dir == before ? "before" : "after")}): {Probe.Compare(b, a)}");
            }
        }
        return sb.ToString();
    }

    private static string Line(string path)
        => NarrationBuilder.TryReadWav(path, out var s) ? Measure.Describe(s) : "missing or unreadable WAV";
}
