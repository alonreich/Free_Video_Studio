using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Core.Media;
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
    [LocalVoicePackFact, Trait("Category", LocalVoicePackFactAttribute.Category)]
    public void Kokoro_CheckedRushedLineWaitsForShorterWordsAndPlaysTheWholeReplacement()
    {
        string pack = LocalVoicePackFactAttribute.Pack!;
        string work = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "RushedVoice");
        using var runtime = OrtRuntime.Load(pack);
        using var tts = new KokoroSynthesizer(runtime, pack, LocalAiGpu.Current.DeviceId);
        var timeline = OutputTimeline.Create(2200, null);
        var line = new CaptionLine(1, 0, 2.2, "Okay okay okay, go go go, push him now before he heals up again!", ["push"]);
        NarrationBuild Render(CaptionLine caption) => NarrationBuilder.Build(
            new CaptionTrack(Voice: CaptionVoice.Female, Lines: [caption]), timeline, work,
            (text, hints, emphasis, speed, ct) => tts.Speak(text, NarratorVoice.Female, speed, hints, emphasis, ct).Samples, default)!;
        var legacy = Render(line);
        Assert.True(Assert.Single(legacy.Lines).Trimmed);
        var bounded = line with { LimitVoiceToLine = true };
        var held = Render(bounded);
        Assert.Null(held.Take);
        Assert.True(Assert.Single(held.Lines).NeedsShorterText);
        var shorter = bounded with { Text = "Push before he heals again." };
        var fitted = Render(shorter);
        var result = Assert.Single(fitted.Lines);
        Assert.False(result.Trimmed);
        Assert.False(result.NeedsShorterText);
        Assert.Equal(1f, result.Speed);
        string whole = NarrationBuilder.LineKey(shorter.Text, null, shorter.Emphasis, NarratorVoice.Female, 1f) + ".wav";
        Assert.Equal(File.ReadAllBytes(Path.Combine(work, whole)), File.ReadAllBytes(fitted.Take!.Path));
        File.Copy(fitted.Take.Path, Path.Combine(work, "checked-shorter.wav"), overwrite: true);
        _out.WriteLine($"Full replacement at natural speed: {result.Seconds:F3} s in the 2.200 s window.");
    }

    [LocalVoicePackFact, Trait("Category", LocalVoicePackFactAttribute.Category)]
    public void Kokoro_CheckedWindowMeasuresTheLastSpokenSampleOnTheFinishedClock()
    {
        string pack = LocalVoicePackFactAttribute.Pack!;
        string work = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "VoiceGap");
        using var runtime = OrtRuntime.Load(pack);
        using var tts = new KokoroSynthesizer(runtime, pack, LocalAiGpu.Current.DeviceId);
        var timeline = OutputTimeline.Create(40_000, null, 2);
        var line = new CaptionLine(1, 4, 6.4, "Extraordinary acceleration!");
        var track = new CaptionTrack(Voice: CaptionVoice.Female, Lines: [line, new CaptionLine(2, 28, 30, "Clear.")]);
        SpeakLine speak = (text, hints, emphasis, speed, token) => tts.Speak(text, NarratorVoice.Female, speed, hints, emphasis, token).Samples;
        NarrationBuild Render(CaptionLine first) => NarrationBuilder.Build(track with { Lines = [first, track.Lines![1]] },
            timeline, work, speak, default)!;
        double LastSpeech(NarrationBuild build)
        {
            Assert.True(NarrationBuilder.TryReadWav(build.Take!.Path, out var pcm));
            int count = 6 * KokoroVoice.SampleRate;
            int last = Array.FindLastIndex(pcm, count - 1, count, x => Math.Abs(x) >= 0.001);
            Assert.True(last >= 0);
            return timeline.SourceToOutput(build.Take.StartSec) + (last + 1) / (double)KokoroVoice.SampleRate;
        }
        var before = Render(line);
        double beforeEnd = LastSpeech(before);
        var bounded = line with { LimitVoiceToLine = true };
        Assert.True(Render(bounded).Lines[0].NeedsShorterText);
        var shorter = Render(bounded with { Text = "Go!" });
        double afterEnd = LastSpeech(shorter);
        File.WriteAllText(Path.Combine(work, "measurement.txt"), FormattableString.Invariant(
            $"2x; window 2.000-3.200; dialogue starts 3.350; next caption 14.000; last PCM above -60 dBFS before {beforeEnd:F4}, shorter {afterEnd:F4}.\nBefore: {before.Take!.Path}\nShorter: {shorter.Take!.Path}"));
        Assert.True(beforeEnd > 3.35, $"baseline ended at {beforeEnd:F4}");
        Assert.InRange(afterEnd, 2.01, 3.2);
        Assert.False(shorter.Lines[0].Trimmed);
        if (MediaFactAttribute.Ffmpeg is { })
        {
            string dialogue = Path.Combine(work, "protected-dialogue.wav");
            KokoroSynthesizer.WriteWav(dialogue, tts.Speak("Are you ready?", NarratorVoice.Male).Samples);
            double ExportEnd(CaptionLine first)
            {
                var mapped = MergerWorker.MapCaptionTrackForExport(track with { Lines = [first, track.Lines![1]] }, null, 2, out _);
                var bed = NarrationBuilder.Build(mapped, OutputTimeline.Create(20_000, null), work, speak, default)!;
                return MergeVoiceTests.LastNarrationSampleInDialogueMix(work, dialogue, bed.Take!);
            }
            double oldExport = ExportEnd(line), newExport = ExportEnd(bounded with { Text = "Go!" });
            File.AppendAllText(Path.Combine(work, "measurement.txt"), FormattableString.Invariant(
                $"\nDecoded FFmpeg mix, narrator channel above -60 dBFS: before {oldExport:F4}, shorter {newExport:F4}."));
            Assert.InRange(oldExport, 3.35, 6);
            Assert.InRange(newExport, 2.01, timeline.SourceToOutput(line.SourceEndSec));
        }
    }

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
            (text, hints, emphasis, speed, ct) => tts.Speak(text, NarratorVoice.Male, speed, hints, emphasis, ct).Samples, default)!;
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

    [LocalVoicePackFact, Trait("Category", LocalVoicePackFactAttribute.Category)]
    public void Kokoro_DeliveryControls_PauseStressAndTrimAreReallyHeardInTheAudio()
    {
        string pack = LocalVoicePackFactAttribute.Pack!;
        var gpu = LocalAiGpu.Current;
        using var rt = OrtRuntime.Load(pack);
        using var tts = new KokoroSynthesizer(rt, pack, gpu.DeviceId);
        int rate = SpokenLine.SampleRate;
        foreach (NarratorVoice voice in Enum.GetValues<NarratorVoice>())
        {
            var paused = tts.Speak("Wait… wait… now push!", voice);
            Assert.True(LongestQuietSec(paused.Samples) >= KokoroSynthesizer.EllipsisPauseSec, $"{voice}: no real pause");
            Assert.True(FirstSoundSec(paused.Samples) <= 0.1, $"{voice}: the model's leading silence was not trimmed");
            var plain = tts.Speak("I didn't say he took the loot.", voice);
            var he = tts.Speak("I didn't say he took the loot.", voice, emphasis: ["he"]);
            var loot = tts.Speak("I didn't say he took the loot.", voice, emphasis: ["loot"]);
            Assert.NotEqual(plain.Phonemes.Phonemes, he.Phonemes.Phonemes);
            Assert.False(plain.Samples.AsSpan().SequenceEqual(he.Samples), $"{voice}: stressing 'he' changed nothing");
            Assert.True(plain.Samples.AsSpan().SequenceEqual(loot.Samples));
            var royale = tts.Speak("Victory Royale! The Chug Splash saved us.", voice, hints: [new Media.CaptionPronunciation("Royale", "ɹɔɪˈæl")]);
            Assert.InRange(royale.Seconds, 1.5, 4.0);
            Assert.True(royale.Samples.Length / (double)rate - LastSoundSec(royale.Samples) <= KokoroSynthesizer.TailPadSec + 0.02);
        }
    }

    private static double[] Levels(float[] s)
    {
        int frame = SpokenLine.SampleRate / 100;
        return Enumerable.Range(0, s.Length / frame).Select(f => Math.Sqrt(s.Skip(f * frame).Take(frame).Average(v => (double)v * v))).ToArray();
    }

    private static double FirstSoundSec(float[] s)
    {
        var l = Levels(s);
        double floor = l.Max() * 0.01;
        return Array.FindIndex(l, v => v > floor) * 0.01;
    }

    private static double LastSoundSec(float[] s)
    {
        var l = Levels(s);
        double floor = l.Max() * 0.003;
        return (Array.FindLastIndex(l, v => v > floor) + 1) * 0.01;
    }

    private static double LongestQuietSec(float[] s)
    {
        var l = Levels(s);
        double floor = l.Max() * 0.01;
        int first = Array.FindIndex(l, v => v > floor), last = Array.FindLastIndex(l, v => v > floor);
        int best = 0, run = 0;
        for (int i = first; i <= last; i++)
        {
            run = l[i] <= floor ? run + 1 : 0;
            best = Math.Max(best, run);
        }
        return best * 0.01;
    }
}
