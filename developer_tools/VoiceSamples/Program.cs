using System.Globalization;
using System.Text;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;

namespace FreeVideoStudio.Tools.VoiceSamples;

internal sealed record Sample(string Name, string Text, double EndSec, double TimelineSec, string[]? Emphasis, CaptionPronunciation[]? Pron);

internal static class Program
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    internal static readonly Sample[] Samples =
    [
        new("01_fortnite_term", "Victory Royale! The Chug Splash saved us.", 4.0, 30, ["Royale"], [new("Royale", "ɹɔɪˈæl")]),
        new("02_name_and_place", "Siobhan is waiting outside Worcester station.", 4.0, 30, ["waiting"], [new("Siobhan", "ʃɪˈvɔn"), new("Worcester", "ˈwʊstɚ")]),
        new("03_abbreviation", "SMG spray at 30 HP, that was way too close.", 4.5, 30, ["close"], null),
        new("04_intentional_pause", "Wait… wait… now push!", 3.5, 30, ["push"], null),
        new("05_stress_he", "I didn't say he took the loot.", 3.0, 30, ["he"], null),
        new("06_stress_loot", "I didn't say he took the loot.", 3.0, 30, ["loot"], null),
        new("07_rushed_tight", "Okay okay okay, go go go, push him now before he heals up again!", 2.2, 2.2, ["push"], null),
        new("07b_rushed_fewer_words", "Go go go, push before he heals!", 2.2, 2.2, ["push"], null),
    ];

    private static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "render";
        string suite = args.Length > 1 ? args[1] : "VoiceSamples";
        string repo = TestArtifactDirectory.FindRepository();
        string pack = Environment.GetEnvironmentVariable("FVS_TEST_VOICE_DIR") is { Length: > 0 } d ? d
            : Path.Combine(repo, "developer_tools", "local_voice_pack", "out", "pack");
        if (mode == "compare")
        {
            using var lease0 = TestArtifactDirectory.Begin(repo, suite, out string cwork);
            string text = Compare.Run(Path.Combine(repo, "logs", "VoiceBefore_Results", "work"), Path.Combine(repo, "logs", "VoiceAfter_Results", "work"));
            File.WriteAllText(Path.Combine(cwork, "comparison.txt"), text);
            Console.WriteLine(text);
            return 0;
        }
        var gpu = LocalAiGpu.Current;
        if (!gpu.IsSuitable) { Console.Error.WriteLine("No suitable graphics card: " + gpu.Reason); return 2; }
        using var lease = TestArtifactDirectory.Begin(repo, suite, out string work);
        using var rt = OrtRuntime.Load(pack);
        using var tts = new KokoroSynthesizer(rt, pack, gpu.DeviceId);
        var report = new StringBuilder();
        report.AppendLine($"Suite {suite} · GPU {gpu.Adapter?.Name} · on GPU {tts.OnGpu} · {DateTime.Now:yyyy-MM-dd HH:mm}");
        tts.Speak("Warm up.", NarratorVoice.Female);
        if (mode == "probe") Probe.Run(rt, pack, gpu.DeviceId, tts, work, report);
        else if (mode == "nan") NanProbe.Run(rt, pack, gpu.DeviceId, tts, report);
        else if (mode == "stress") StressProbe.Run(tts, report);
        else Render(tts, work, report);
        File.WriteAllText(Path.Combine(work, "report.txt"), report.ToString());
        Console.WriteLine(report.ToString());
        Console.WriteLine("Written to " + work);
        return 0;
    }

    private static void Render(KokoroSynthesizer tts, string work, StringBuilder report)
    {
        foreach (NarratorVoice voice in Enum.GetValues<NarratorVoice>())
        {
            foreach (var s in Samples)
            {
                var line = new CaptionLine(1, 0.0, s.EndSec, s.Text, s.Emphasis, Pronunciations: s.Pron);
                var track = new CaptionTrack(Voice: voice == NarratorVoice.Male ? CaptionVoice.Male : CaptionVoice.Female, Lines: [line]);
                var timeline = OutputTimeline.Create(s.TimelineSec * 1000.0, null, 1.0, 0);
                string cache = Path.Combine(work, "cache", voice + "_" + s.Name);
                var build = Speak.Build(tts, voice, track, timeline, cache);
                var r = build!.Lines[0];
                if (build.Take == null) { report.AppendLine($"{voice} {s.Name}: NOT SPOKEN — {r.Problem}"); continue; }
                NarrationBuilder.TryReadWav(build.Take.Path, out var bed);
                string wav = Path.Combine(work, $"{voice}_{s.Name}.wav");
                KokoroSynthesizer.WriteWav(wav, bed);
                var natural = tts.Speak(s.Text, voice, 1f, s.Pron, s.Emphasis);
                report.AppendLine(string.Create(Ci, $"{voice} {s.Name}: window {s.EndSec:0.00}s, room {s.TimelineSec - s.EndSec:0.00}s · natural {natural.Seconds:0.00}s · final {r.Seconds:0.00}s at x{r.Speed:0.00} · trimmed {r.Trimmed} · needs shorter {r.NeedsShorterText}"));
                report.AppendLine("   text: " + s.Text);
                report.AppendLine("   phonemes: " + natural.Phonemes.Phonemes + (natural.Phonemes.GuessedWords.Count > 0 ? "   guessed [" + string.Join(",", natural.Phonemes.GuessedWords) + "]" : ""));
                report.AppendLine("   " + Measure.Describe(bed));
            }
        }
    }
}

internal static class Speak
{
    public static NarrationBuild? Build(KokoroSynthesizer tts, NarratorVoice voice, CaptionTrack track, OutputTimeline timeline, string cache)
        => NarrationBuilder.Build(track, timeline, cache, (text, hints, emphasis, speed, ct) => tts.Speak(text, voice, speed, hints, emphasis, ct).Samples, default);
}

internal static class Measure
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    public static double[] FrameDb(float[] s, int frame = 240)
    {
        int n = s.Length / frame;
        var db = new double[n];
        for (int i = 0; i < n; i++)
        {
            double sum = 0;
            for (int k = 0; k < frame; k++) { double v = s[i * frame + k]; sum += v * v; }
            db[i] = 10 * Math.Log10(sum / frame + 1e-12);
        }
        return db;
    }

    public static string Describe(float[] s)
    {
        if (s.Length == 0) return "empty";
        var db = FrameDb(s);
        double peak = db.Max();
        double floor = peak - 35;
        int first = Array.FindIndex(db, v => v > floor);
        int last = Array.FindLastIndex(db, v => v > floor);
        var pauses = new List<string>();
        int run = 0;
        for (int i = Math.Max(0, first); i <= last; i++)
        {
            if (db[i] <= floor) run++;
            else
            {
                if (run >= 12) pauses.Add(string.Create(Ci, $"{(i - run) * 0.01:0.00}-{i * 0.01:0.00}s ({run * 10} ms)"));
                run = 0;
            }
        }
        double tail = db.Skip(Math.Max(0, db.Length - 6)).Average();
        string ending = tail > peak - 20 ? "high final level; listen for a cut word" : "low final level; listen for the final word";
        return string.Create(Ci, $"audio {s.Length / 24000.0:0.00}s, speech {first * 0.01:0.00}-{(last + 1) * 0.01:0.00}s, tail {tail - peak:0.0} dB vs peak → {ending}; pauses ≥120 ms: {(pauses.Count == 0 ? "none" : string.Join(", ", pauses))}");
    }
}
