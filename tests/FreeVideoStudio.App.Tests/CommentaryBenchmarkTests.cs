using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;
using Xunit.Abstractions;

namespace FreeVideoStudio.App.Tests;

public sealed class CommentaryBenchFactAttribute : FactAttribute
{
    public const string Category = "CommentaryBenchmark";

    public CommentaryBenchFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("FVS_BENCH_COMMENTARY") != "1")
            Skip = "AICOMMBENCH_01: set FVS_BENCH_COMMENTARY=1 with FVS_BENCH_FORTNITE and FVS_BENCH_EVERYDAY (10 SYS-AICOMMREUSE).";
    }
}

public sealed class CommentaryBenchmarkTests
{
    private readonly ITestOutputHelper _out;

    public CommentaryBenchmarkTests(ITestOutputHelper output) => _out = output;

    internal sealed class SimulatedProvider : IAiVisionProvider
    {
        private static readonly string[][] Words =
        {
            new[] { "Shield cracked, I'm eating shots", "Slid behind the rock, made it out", "Climbing the ridge before they push", "Calm moment, checking the loot" },
            new[] { "Took a big hit from the left", "Ducked into the house just in time", "Grabbing height on the hill", "Quiet walk to the next zone" },
            new[] { "They lit me up, health dropping", "Dodged around the corner, safe", "Building up for the angle", "Nothing going on, just rotating" },
            new[] { "Ouch, that tagged me hard", "Jumped down and broke line of sight", "Setting up on the roof", "Peaceful stretch by the river" },
            new[] { "Caught in the open, damage taken", "Rolled behind the truck, escaped", "Taking the tower early", "Slow part, healing up" },
            new[] { "Got clipped crossing the field", "Sprinted into the trees, clear", "Holding the high spot", "Easy moment, scanning around" },
        };

        private readonly object _gate = new();
        public readonly List<(string Kind, double StartMs, double EndMs, int Images, long Bytes)> Calls = new();
        public Stopwatch Clock = Stopwatch.StartNew();
        public AiVendor Vendor { get; init; } = AiVendor.Anthropic;
        public int LatencyMs { get; init; } = 5000;
        public string DefaultModel => "bench-model";

        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public async Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images,
            AiVideoInput? video, string jsonSchema, AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null,
            Action<string>? userLog = null, CancellationToken ct = default)
        {
            double start = Clock.Elapsed.TotalMilliseconds;
            bool story = jsonSchema == CommentaryStoryBuilder.StoryJsonSchema;
            await Task.Delay(LatencyMs, ct).ConfigureAwait(false);
            lock (_gate) Calls.Add((story ? "story" : "part", start, Clock.Elapsed.TotalMilliseconds, images.Count,
                images.Sum(i => (long)i.Data.Length) + (video?.Data.LongLength ?? 0)));
            if (story) return StoryAnswer(prompt);
            var m = Regex.Match(prompt, @"part (\d+) of (\d+)");
            int k = m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) - 1 : 0;
            string[] w = Words[k % Words.Length];
            string lines = $$"""
[{"start":2.0,"end":4.0,"event":1.5,"moment":"danger","confidence":0.85,"text":"{{w[0]}}"},
 {"start":4.5,"end":6.5,"event":4.2,"moment":"escape","confidence":0.85,"text":"{{w[1]}}"},
 {"start":9.0,"end":11.0,"event":8.5,"moment":"setup","confidence":0.6,"text":"{{w[2]}}"},
 {"start":15.0,"end":17.0,"event":14.5,"moment":"observation","confidence":0.5,"text":"{{w[3]}}"}]
""";
            return video == null ? lines : "{\"lines\":" + lines + ",\"sounds\":[{\"start\":0.5,\"end\":1.4,\"what\":\"gunfire\"},{\"start\":7.0,\"end\":8.0,\"what\":\"talking\"}]}";
        }

        private static string StoryAnswer(string prompt)
        {
            var m = Regex.Match(prompt, @"cover the whole (\d+(?:\.\d+)?) s video");
            double d = m.Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 60;
            string T(double f) => (d * f).ToString("0.0", CultureInfo.InvariantCulture);
            return $$"""
{"summary":"I rotate, take damage, escape behind cover, climb high and use the height.",
 "events":[{"t":{{T(0.1)}},"what":"walks"},{"t":{{T(0.3)}},"what":"takes a hit"},{"t":{{T(0.33)}},"what":"escapes behind cover"},{"t":{{T(0.55)}},"what":"climbs the hill"},{"t":{{T(0.7)}},"what":"shoots down from the hill"}],
 "beats":[{"start":0,"end":{{T(0.28)}},"phase":"beginning","what":"rotating"},{"start":{{T(0.28)}},"end":{{T(0.5)}},"phase":"build-up","what":"hit and escape"},{"start":{{T(0.5)}},"end":{{T(0.68)}},"phase":"suspense","what":"climb"},{"start":{{T(0.68)}},"end":{{T(0.85)}},"phase":"climax","what":"fight from the hill"},{"start":{{T(0.85)}},"end":{{T(1.0)}},"phase":"ending","what":"done"}],
 "highlights":[{"t":{{T(0.3)}},"why":"hit","kind":"danger"},{"t":{{T(0.33)}},"why":"escape","kind":"escape"},{"t":{{T(0.7)}},"why":"uses the height","kind":"payoff","explains":{{T(0.55)}}}]}
""";
        }

        public string Summary()
        {
            lock (_gate)
            {
                var ordered = Calls.OrderBy(c => c.StartMs).ToList();
                double busy = 0, cursorEnd = double.MinValue;
                foreach (var c in ordered)
                {
                    double a = Math.Max(c.StartMs, cursorEnd);
                    if (c.EndMs > a) busy += c.EndMs - a;
                    cursorEnd = Math.Max(cursorEnd, c.EndMs);
                }
                int story = Calls.Count(c => c.Kind == "story"), parts = Calls.Count - story;
                double firstStory = Calls.Where(c => c.Kind == "story").Select(c => c.StartMs).DefaultIfEmpty(-1).Min();
                double firstPart = Calls.Where(c => c.Kind == "part").Select(c => c.StartMs).DefaultIfEmpty(-1).Min();
                return string.Create(CultureInfo.InvariantCulture,
                    $"requests {Calls.Count} (story {story}, parts {parts}); cloud-busy {busy / 1000:0.00} s; story request at {firstStory / 1000:0.00} s; first part request at {firstPart / 1000:0.00} s; images {Calls.Sum(c => c.Images)}, {Calls.Sum(c => c.Bytes) / 1024} KB");
            }
        }
    }

    private sealed record Scenario(string Label, double StartSec, double DurationSec, CommentaryPersonality Style);

    private static CommentaryEvidenceStats s_last = new(0, 0, 0, 0, 0, 0);

    internal static Action ResetLocalCaches = () =>
    {
        CommentaryEvidence.Clear();
        s_last = CommentaryEvidence.Stats;
    };

    internal static Func<string> LocalStats = () =>
    {
        var now = CommentaryEvidence.Stats;
        var d = s_last;
        s_last = now;
        return $"local work this run: {now.StillsExtracted - d.StillsExtracted} story pictures, {now.PartMediaPrepared - d.PartMediaPrepared} part media, {now.SoundChecks - d.SoundChecks} sound checks prepared; {now.Reused - d.Reused} reused, {now.Joined - d.Joined} joined, {now.StoriesReused - d.StoriesReused} story reused";
    };

    private static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";

    [CommentaryBenchFact, Trait("Category", CommentaryBenchFactAttribute.Category)]
    public async Task Commentary_benchmark_on_two_reference_clips()
    {
        string fortnite = Env("FVS_BENCH_FORTNITE"), everyday = Env("FVS_BENCH_EVERYDAY");
        Assert.True(File.Exists(fortnite), "FVS_BENCH_FORTNITE must name a local Fortnite clip");
        Assert.True(File.Exists(everyday), "FVS_BENCH_EVERYDAY must name a local everyday clip");
        int latency = int.TryParse(Env("FVS_BENCH_LATENCY_MS"), out int l) ? l : 5000;
        int coldRuns = int.TryParse(Env("FVS_BENCH_COLD_RUNS"), out int c) ? c : 3;
        string label = Env("FVS_BENCH_LABEL") is { Length: > 0 } lab ? lab : "run";
        CommentaryService.FrameSamplerForTests = null;
        CommentaryService.StillSamplerForTests = null;
        var report = new StringBuilder();
        var gpu = LocalAiGpu.Current;
        report.AppendLine($"# AICOMMBENCH_01 {label} {DateTime.Now:yyyy-MM-dd HH:mm}");
        report.AppendLine($"provider: SIMULATED (fixed {latency} ms per request, no live AI); GPU {gpu.Adapter?.Name}; CPU threads {Environment.ProcessorCount}; frame decode {VideoFrameGrabber.DefaultBackend}");
        var hype = CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer);
        var roast = CommentaryPersonality.FromPreset(CommentaryPreset.RoastMe);
        var chill = CommentaryPersonality.FromPreset(CommentaryPreset.ChillFriend);
        try
        {
            CommentaryService.ViaPlanOverride = _ => true;
            await BenchClipAsync(report, "fortnite", fortnite, CommentaryProfile.Fortnite, 90, new[] { new OutputTimeline.Cut(40, 42) },
                AiVendor.Anthropic, latency, coldRuns, hype, roast, (30, 20));
            await BenchClipAsync(report, "everyday", everyday, CommentaryProfile.Everyday, 60, Array.Empty<OutputTimeline.Cut>(),
                AiVendor.Anthropic, latency, coldRuns, chill, roast, (20, 15));
            await BenchClipAsync(report, "fortnite-gemini", fortnite, CommentaryProfile.Fortnite, 90, new[] { new OutputTimeline.Cut(40, 42) },
                AiVendor.Google, latency, 1, hype, roast, (30, 20));
        }
        finally
        {
            CommentaryService.ViaPlanOverride = null;
        }
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "CommentaryBench");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{label}.txt"), report.ToString());
        _out.WriteLine(report.ToString());
    }

    private async Task BenchClipAsync(StringBuilder report, string name, string path, CommentaryProfile profile, double lengthSec,
        IReadOnlyList<OutputTimeline.Cut> cuts, AiVendor vendor, int latency, int coldRuns,
        CommentaryPersonality style, CommentaryPersonality otherStyle, (double Start, double Duration) selection)
    {
        var timeline = OutputTimeline.Create(lengthSec * 1000.0, null, 1.0, 0, null, cuts);
        var info = new FileInfo(path);
        report.AppendLine();
        report.AppendLine($"## {name}: {info.Name} ({info.Length / (1024 * 1024)} MB), range 0–{lengthSec:0} s, cuts [{string.Join(", ", cuts.Select(x => $"{x.StartSec:0}-{x.EndSec:0}"))}], {vendor}{(vendor == AiVendor.Anthropic ? " via plan (1 still/s, 20 s parts)" : " (mp4 parts)")}, profile {profile}");
        CommentaryRequest Request(Scenario s) => new(path, s.StartSec, s.DurationSec, vendor, "bench-model", Profile: profile,
            Timeline: timeline, TimelineOffsetSec: 0, Personality: s.Style, ForVoice: true,
            Examine: new CommentaryExamine(0, lengthSec));
        var whole = new Scenario("cold", 0, lengthSec, style);
        CommentaryResult? first = null;
        var coldTimes = new List<double>();
        for (int i = 0; i < coldRuns; i++)
        {
            ResetLocalCaches();
            var (ms, result, summary) = await TimeRunAsync(Request(whole with { Style = style with { } }) with { CustomNotes = $"cold {i}" }, vendor, latency);
            coldTimes.Add(ms);
            first ??= result;
            report.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- cold #{i + 1}: {ms / 1000:0.00} s · {summary} · {LocalStats()}"));
        }
        coldTimes.Sort();
        report.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- cold min/median/max: {coldTimes[0] / 1000:0.00} / {coldTimes[coldTimes.Count / 2] / 1000:0.00} / {coldTimes[^1] / 1000:0.00} s"));
        foreach (var s in new[]
                 {
                     new Scenario("repeat", 0, lengthSec, style),
                     new Scenario("style change", 0, lengthSec, otherStyle),
                     new Scenario("selection change", selection.Start, selection.Duration, style),
                 })
        {
            var (ms, result, summary) = await TimeRunAsync(Request(s) with { CustomNotes = "cold 0" }, vendor, latency);
            report.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- {s.Label}: {ms / 1000:0.00} s · {summary} · {LocalStats()}"));
            report.AppendLine("  lines: " + Lines(result));
        }
        report.AppendLine("- cold lines: " + Lines(first!));
        await VoiceAsync(report, first!, timeline);
    }

    private static string Lines(CommentaryResult r)
        => string.Join(" | ", (r.Track.Lines ?? Array.Empty<CaptionLine>()).Select(l =>
            string.Create(CultureInfo.InvariantCulture, $"{l.SourceStartSec:0.0}-{l.SourceEndSec:0.0} {l.Text}")));

    private static async Task<(double Ms, CommentaryResult Result, string Summary)> TimeRunAsync(CommentaryRequest request, AiVendor vendor, int latency)
    {
        var provider = new SimulatedProvider { Vendor = vendor, LatencyMs = latency };
        var sw = Stopwatch.StartNew();
        provider.Clock = sw;
        var result = await CommentaryService.GenerateCommentaryWithReportAsync(request with { Provider = provider }, "bench");
        sw.Stop();
        return (sw.Elapsed.TotalMilliseconds, result, provider.Summary() + $"; kept {result.Track.Lines?.Count ?? 0} line(s)" + (result.ContextNote is { } n ? $"; note: {n}" : ""));
    }

    private static async Task VoiceAsync(StringBuilder report, CommentaryResult result, OutputTimeline timeline)
    {
        string pack = Env("FVS_TEST_VOICE_DIR");
        if (pack.Length == 0 || !LocalAiPack.CheckUnpinned(pack, LocalVoicePackManifest.RequiredNames).IsReady || !LocalAiGpu.Current.IsSuitable)
        {
            report.AppendLine("- voice: NOT RUN (set FVS_TEST_VOICE_DIR to an AI Voice pack; needs a suitable graphics card)");
            return;
        }
        var track = result.Track with { Voice = CaptionVoice.Female };
        string cache = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "CommentaryBench", "voice-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(cache);
        var load = Stopwatch.StartNew();
        using var rt = OrtRuntime.Load(pack);
        using var tts = new KokoroSynthesizer(rt, pack, LocalAiGpu.Current.DeviceId);
        load.Stop();
        SpeakLine speak = (text, hints, emphasis, speed, ct) => tts.Speak(text, NarratorVoice.Female, speed, hints, emphasis, ct).Samples;
        var cold = Stopwatch.StartNew();
        var build = await Task.Run(() => NarrationBuilder.Build(track, timeline, cache, speak, CancellationToken.None));
        cold.Stop();
        var warm = Stopwatch.StartNew();
        var again = await Task.Run(() => NarrationBuilder.Build(track, timeline, cache, null, CancellationToken.None));
        warm.Stop();
        int tooLong = build == null ? 0 : VoiceLineShortener.Pick(track, build, timeline).Count;
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"- voice: model load {load.Elapsed.TotalSeconds:0.00} s; cold {cold.Elapsed.TotalSeconds:0.00} s ({build?.Synthesized ?? 0} spoken of {track.Lines?.Count ?? 0}); warm from cache {warm.Elapsed.TotalSeconds:0.00} s ({(again == null ? "cache miss" : $"{again.Synthesized} spoken")}); too long to say: {tooLong}"));
    }
}
