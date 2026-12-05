using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Testing;
using Xunit;
using Xunit.Abstractions;

namespace FreeVideoStudio.Core.Tests;

public sealed class LocalVoicePackFactAttribute : FactAttribute
{
    public const string Category = "LocalVoiceRuntime";

    public static readonly string? Pack = Environment.GetEnvironmentVariable("FVS_TEST_VOICE_DIR") is { Length: > 0 } d
        && LocalAiPack.CheckUnpinned(d, LocalVoicePackManifest.RequiredNames).IsReady ? d : null;

    public LocalVoicePackFactAttribute()
    {
        if (Pack == null) Skip = "LOCALAITEST_01: set FVS_TEST_VOICE_DIR to an AI Voice pack folder.";
        else if (!LocalAiGpu.Current.IsSuitable) Skip = "LOCALAITEST_01: no suitable graphics card for AI Voice.";
    }
}

public sealed class LocalVoiceModelTests
{
    private readonly ITestOutputHelper _out;

    public LocalVoiceModelTests(ITestOutputHelper output) => _out = output;

    private static readonly string[] Lines =
    [
        "Shield's low, I'm pulling back!",
        "Two of them on the ridge, rotating left.",
        "Headshot! That's a 152 damage one-tap.",
        "Storm's closing in, I need to move now.",
    ];

    [LocalVoicePackFact, Trait("Category", LocalVoicePackFactAttribute.Category)]
    public void Kokoro_SpeaksCaptionLinesOnTheGraphicsCard_FastAndClean()
    {
        string pack = LocalVoicePackFactAttribute.Pack!;
        string work = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "LocalVoice");
        Directory.CreateDirectory(work);
        var report = new StringBuilder();
        var gpu = LocalAiGpu.Current;
        report.AppendLine($"GPU: {gpu.Adapter?.Name} (device {gpu.DeviceId})");

        var load = Stopwatch.StartNew();
        using var rt = OrtRuntime.Load(pack);
        using var tts = new KokoroSynthesizer(rt, pack, gpu.DeviceId);
        load.Stop();
        Assert.True(tts.OnGpu);
        report.AppendLine($"Load: {load.ElapsedMilliseconds} ms");

        tts.Speak("Warm up.", NarratorVoice.Female);

        foreach (NarratorVoice voice in Enum.GetValues<NarratorVoice>())
        {
            for (int i = 0; i < Lines.Length; i++)
            {
                var sw = Stopwatch.StartNew();
                SpokenLine line = tts.Speak(Lines[i], voice);
                sw.Stop();
                double rtf = line.Seconds / Math.Max(1e-6, sw.Elapsed.TotalSeconds);
                report.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"{voice} #{i}: {line.Seconds:0.00} s audio in {sw.ElapsedMilliseconds} ms ({rtf:0}x real time), guessed [{string.Join(",", line.Phonemes.GuessedWords)}] · {line.Phonemes.Phonemes}"));

                Assert.InRange(line.Seconds, 0.8, 6.0);
                double rms = Math.Sqrt(line.Samples.Average(s => (double)s * s));
                float peak = line.Samples.Max(s => Math.Abs(s));
                Assert.InRange(rms, 0.01, 0.5);
                Assert.True(peak <= 1f);
                Assert.True(sw.ElapsedMilliseconds < 2000, $"one line took {sw.ElapsedMilliseconds} ms");
                KokoroSynthesizer.WriteWav(Path.Combine(work, $"{voice}_{i}.wav"), line.Samples);
            }
        }

        SpokenLine a = tts.Speak(Lines[0], NarratorVoice.Male);
        SpokenLine b = tts.Speak(Lines[0], NarratorVoice.Male);
        Assert.Equal(a.Samples, b.Samples);

        SpokenLine slow = tts.Speak(Lines[1], NarratorVoice.Female, 0.9f);
        SpokenLine fast = tts.Speak(Lines[1], NarratorVoice.Female, 1.15f);
        Assert.True(fast.Seconds < slow.Seconds * 0.9, $"speed had no effect: {slow.Seconds:0.00} vs {fast.Seconds:0.00}");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Speed 0.9 → {slow.Seconds:0.00} s, 1.15 → {fast.Seconds:0.00} s"));

        string longText = string.Join(" ", Enumerable.Repeat(Lines[3], 30));
        SpokenLine longLine = tts.Speak(longText, NarratorVoice.Female);
        Assert.True(longLine.Seconds > 30);
        report.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Long text: {longLine.Seconds:0.0} s audio"));

        var track = new Media.CaptionTrack(Voice: Media.CaptionVoice.Male, Lines:
            Lines.Select((t, i) => new Media.CaptionLine(i + 1, 2 + i * 4, 4.5 + i * 4, t)).ToList());
        var timeline = Media.OutputTimeline.Create(24_000, null, 1.0, 0);
        string cache = Path.Combine(work, "cache");
        if (Directory.Exists(cache)) Directory.Delete(cache, recursive: true);
        var narr = Stopwatch.StartNew();
        var build = NarrationBuilder.Build(track, timeline, cache,
            (text, hints, speed, ct) => tts.Speak(text, NarratorVoice.Male, speed, hints, ct).Samples, default)!;
        narr.Stop();
        Assert.Equal(Lines.Length, build.Spoken);
        Assert.NotNull(build.Take);
        Assert.Equal(2.0, build.Take!.StartSec);
        Assert.Equal(Lines.Length, build.Take.Spans!.Count);
        File.Copy(build.Take.Path, Path.Combine(work, "narration_bed.wav"), overwrite: true);
        var again = NarrationBuilder.Build(track, timeline, cache, null, default)!;
        Assert.Equal(build.Take.Path, again.Take!.Path);
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"Narration bed: {Lines.Length} lines in {narr.ElapsedMilliseconds} ms; speeds [{string.Join(",", build.Lines.Select(l => l.Speed.ToString("0.00", CultureInfo.InvariantCulture)))}]; trimmed {build.Lines.Count(l => l.Trimmed)}"));

        File.WriteAllText(Path.Combine(work, "report.txt"), report.ToString());
        _out.WriteLine(report.ToString());
    }
}
