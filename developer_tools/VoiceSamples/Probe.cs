using System.Globalization;
using System.Text;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.LocalAi.Voice;

namespace FreeVideoStudio.Tools.VoiceSamples;

internal static class Probe
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    public static void Run(OrtRuntime rt, string pack, uint device, KokoroSynthesizer tts, string work, StringBuilder report)
    {
        foreach (var (v0, text) in new[] { (NarratorVoice.Female, "Victory Royale! The Chug Splash saved us."), (NarratorVoice.Male, "Okay okay okay, go go go, push him now before he heals up again!") })
        {
            string ph0 = tts.Phonemize(text).Phonemes;
            var tried = new List<string>();
            foreach (float sp in new[] { 1f, 1.12f, 0.99f, 1.01f, 0.98f, 1.02f, 0.97f, 1.03f })
            {
                bool ok;
                try { tts.SpeakPhonemes(ph0, v0, sp); ok = true; } catch (VoiceLineException) { ok = false; }
                tried.Add(string.Create(Ci, $"x{sp:0.00}={(ok ? "ok" : "NaN")}"));
            }
            report.AppendLine($"NaN retry probe {v0} '{text}': {string.Join(" ", tried)}");
        }
        foreach (NarratorVoice voice in Enum.GetValues<NarratorVoice>())
        {
            report.AppendLine($"== {voice} ==");
            string sentence = "I didn't say he took the loot.";
            string ph = tts.Phonemize(sentence).Phonemes;
            var words = ph.TrimEnd('.').Split(' ');
            float[] baseWave = Try(tts, ph, voice) ?? Array.Empty<float>();
            Save(work, voice, "stress_base", baseWave);
            report.AppendLine("base: " + ph + "  " + Stats(baseWave));
            foreach (int target in new[] { 3, 6 })
            {
                string tw = words[target];
                var variants = new (string Name, string Ph)[]
                {
                    ("C1_target_primary", Join(words, target, w => Primary(w), w => w)),
                    ("C2_others_secondary", Join(words, target, w => Primary(w), w => w.Replace('ˈ', 'ˌ'))),
                    ("C3_others_unstressed", Join(words, target, w => Primary(w), w => w.Replace("ˈ", "").Replace("ˌ", ""))),
                    ("C4_target_long", Join(words, target, w => Lengthen(Primary(w)), w => w)),
                    ("C5_comma_before", Join(words, target, w => ", " + Primary(w), w => w)),
                    ("C6_double_mark", Join(words, target, w => "ˈ" + Primary(w), w => w)),
                    ("C7_neighbours_secondary", string.Join(" ", words.Select((w, i) => Math.Abs(i - target) == 1 ? w.Replace('ˈ', 'ˌ') : i == target ? Primary(w) : w)) + "."),
                };
                foreach (var v in variants)
                {
                    float[]? wave = Try(tts, v.Ph, voice);
                    if (wave == null) { report.AppendLine($"  target '{tw}' {v.Name}: NON-FINITE {v.Ph}"); continue; }
                    Save(work, voice, $"stress_{target}_{v.Name}", wave);
                    double expected = Position(words, target);
                    report.AppendLine($"  target '{tw}' (≈{expected:0.00} of speech) {v.Name}: {v.Ph}");
                    report.AppendLine("     " + Stats(wave) + " · " + Compare(baseWave, wave));
                }
            }
            foreach (var p in new[] { ("P0_none", "wˈAt wˈAt nˈW pˈʊʃ!"), ("P1_ellipsis", "wˈAt… wˈAt… nˈW pˈʊʃ!"), ("P2_dash", "wˈAt— wˈAt— nˈW pˈʊʃ!"),
                ("P3_comma", "wˈAt, wˈAt, nˈW pˈʊʃ!"), ("P4_period", "wˈAt. wˈAt. nˈW pˈʊʃ!"), ("P5_semicolon", "wˈAt; wˈAt; nˈW pˈʊʃ!"), ("P6_double_ellipsis", "wˈAt…… wˈAt…… nˈW pˈʊʃ!"), ("P7_period_ellipsis", "wˈAt.… wˈAt.… nˈW pˈʊʃ!") })
            {
                float[]? wave = Try(tts, p.Item2, voice);
                if (wave == null) { report.AppendLine($"  {p.Item1}: NON-FINITE"); continue; }
                Save(work, voice, "pause_" + p.Item1, wave);
                report.AppendLine($"  {p.Item1}: {p.Item2}  {Measure.Describe(wave)}");
            }
        }
    }

    private static float[]? Try(KokoroSynthesizer tts, string ph, NarratorVoice voice)
    {
        try { return tts.SpeakPhonemes(ph, voice, 1f); }
        catch (VoiceLineException) { return null; }
    }

    private static string Primary(string w) => w.Contains('ˈ') ? w : "ˈ" + w.Replace("ˌ", "");

    private static string Lengthen(string w)
    {
        const string vowels = "AIOWYiuæɛɪɑʌəɔɜʊᵻᵊɐ";
        int i = w.IndexOf('ˈ');
        for (int k = i + 1; k < w.Length; k++)
            if (vowels.IndexOf(w[k]) >= 0) return w.Insert(k + 1, "ː");
        return w;
    }

    private static string Join(string[] words, int target, Func<string, string> t, Func<string, string> other)
        => string.Join(" ", words.Select((w, i) => i == target ? t(w) : other(w))).Replace(" , ", ", ") + ".";

    private static double Position(string[] words, int target)
    {
        double before = words.Take(target).Sum(w => w.Length + 1);
        return (before + words[target].Length / 2.0) / words.Sum(w => w.Length + 1);
    }

    private static void Save(string work, NarratorVoice voice, string name, float[] s)
        => KokoroSynthesizer.WriteWav(Path.Combine(work, $"{voice}_{name}.wav"), s);

    public static string Stats(float[] s)
    {
        var db = Measure.FrameDb(s);
        double peak = db.Max();
        int first = Array.FindIndex(db, v => v > peak - 35), last = Array.FindLastIndex(db, v => v > peak - 35);
        var f0 = Pitch(s);
        var voiced = f0.Where(v => v > 0).ToArray();
        return string.Create(Ci, $"speech {(last - first + 1) * 0.01:0.00}s, F0 mean {(voiced.Length > 0 ? voiced.Average() : 0):0} Hz max {(voiced.Length > 0 ? voiced.Max() : 0):0} Hz");
    }

    public static double[] Pitch(float[] s)
    {
        int hop = 240, win = 960, n = Math.Max(0, (s.Length - win) / hop);
        var f0 = new double[n];
        for (int f = 0; f < n; f++)
        {
            int o = f * hop;
            double e = 0;
            for (int k = 0; k < win; k++) e += s[o + k] * (double)s[o + k];
            if (e < 1e-4) continue;
            double best = 0; int lag = 0;
            for (int L = 24000 / 400; L <= 24000 / 70; L++)
            {
                double c = 0, e2 = 0;
                for (int k = 0; k < win - L; k++) { c += s[o + k] * (double)s[o + k + L]; e2 += s[o + k + L] * (double)s[o + k + L]; }
                double r = c / Math.Sqrt(e * e2 + 1e-12);
                if (r > best) { best = r; lag = L; }
            }
            if (best > 0.6) f0[f] = 24000.0 / lag;
        }
        return f0;
    }

    public static string Compare(float[] a, float[] b)
    {
        var fa = Features(a); var fb = Features(b);
        int n = fa.Length, m = fb.Length;
        var cost = new double[n + 1, m + 1];
        for (int i = 0; i <= n; i++) for (int j = 0; j <= m; j++) cost[i, j] = double.PositiveInfinity;
        cost[0, 0] = 0;
        for (int i = 1; i <= n; i++)
            for (int j = Math.Max(1, i - 80); j <= Math.Min(m, i + 80); j++)
            {
                double d = Math.Abs(fa[i - 1].Db - fb[j - 1].Db) + 0.05 * Math.Abs(fa[i - 1].F0 - fb[j - 1].F0);
                cost[i, j] = d + Math.Min(cost[i - 1, j - 1], Math.Min(cost[i - 1, j], cost[i, j - 1]));
            }
        var mapped = new List<int>[n];
        for (int i = 0; i < n; i++) mapped[i] = new List<int>();
        int x = n, y = m;
        while (x > 0 && y > 0)
        {
            mapped[x - 1].Add(y - 1);
            double diag = cost[x - 1, y - 1], up = cost[x - 1, y], left = cost[x, y - 1];
            if (diag <= up && diag <= left) { x--; y--; }
            else if (up <= left) x--;
            else y--;
        }
        double peakA = fa.Max(f => f.Db);
        int s0 = Array.FindIndex(fa, f => f.Db > peakA - 35), s1 = Array.FindLastIndex(fa, f => f.Db > peakA - 35);
        int bestAt = s0; double bestGain = double.NegativeInfinity;
        for (int i = s0; i + 20 <= s1 + 1; i++)
        {
            double gain = 0;
            for (int k = i; k < i + 20; k++)
            {
                var js = mapped[k];
                if (js.Count == 0) continue;
                double db = js.Average(j => fb[j].Db) - fa[k].Db;
                double f0 = js.Where(j => fb[j].F0 > 0).Select(j => fb[j].F0).DefaultIfEmpty(0).Average();
                gain += (js.Count - 1) * 0.5 + Math.Max(0, db) * 0.3 + (fa[k].F0 > 0 && f0 > 0 ? Math.Max(0, f0 - fa[k].F0) / 20.0 : 0);
            }
            if (gain > bestGain) { bestGain = gain; bestAt = i; }
        }
        int w0 = bestAt, w1 = Math.Min(s1, bestAt + 19);
        int lenA = w1 - w0 + 1;
        int lenB = mapped.Skip(w0).Take(lenA).SelectMany(l => l).Distinct().Count();
        double dbA = Enumerable.Range(w0, lenA).Average(k => fa[k].Db);
        double dbB = mapped.Skip(w0).Take(lenA).SelectMany(l => l).Distinct().Select(j => fb[j].Db).DefaultIfEmpty(dbA).Average();
        double fA = Enumerable.Range(w0, lenA).Select(k => fa[k].F0).Where(v => v > 0).DefaultIfEmpty(0).Max();
        double fB = mapped.Skip(w0).Take(lenA).SelectMany(l => l).Distinct().Select(j => fb[j].F0).Where(v => v > 0).DefaultIfEmpty(0).Max();
        bool same = a.Length == b.Length && a.AsSpan().SequenceEqual(b);
        return same ? "IDENTICAL to base" : string.Create(Ci,
            $"most changed 200 ms at {(w0 - s0) / (double)Math.Max(1, s1 - s0):0.00} of speech: {lenA * 10} ms → {lenB * 10} ms, {dbB - dbA:+0.0;-0.0} dB, F0 peak {fA:0} → {fB:0} Hz; total {(b.Length - a.Length) / 24.0:+0;-0} ms");
    }

    private static (double Db, double F0)[] Features(float[] s)
    {
        var db = Measure.FrameDb(s);
        var p = Pitch(s);
        return db.Select((d, i) => (d, i - 2 >= 0 && i - 2 < p.Length ? p[i - 2] : 0.0)).ToArray();
    }
}
