using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class CommentaryServiceTests
{
    static CommentaryServiceTests()
    {
        CommentaryService.FrameSamplerForTests = (_, start, dur, _) => Task.FromResult<IReadOnlyList<AiImageInput>>(new[]
        {
            new AiImageInput(new byte[] { 1 }, "image/jpeg", "[Timestamp: 0.00s]"),
            new AiImageInput(new byte[] { 2 }, "image/jpeg", "[Timestamp: 0.50s]"),
        });
    }

    [Fact]
    public void PlanChunks_ShortDuration_YieldsSingleChunk()
    {
        var chunks = CommentaryService.PlanChunks(6.5);
        Assert.Single(chunks);
        Assert.Equal(0.0, chunks[0].Start);
        Assert.Equal(6.5, chunks[0].End);
    }

    [Fact]
    public void PlanChunks_LongDuration_YieldsOverlappingChunks()
    {
        var chunks = CommentaryService.PlanChunks(20.0);
        Assert.True(chunks.Count >= 3);
        Assert.Equal(0.0, chunks[0].Start);
        Assert.Equal(8.0, chunks[0].End);
        Assert.Equal(7.0, chunks[1].Start);
        Assert.Equal(15.0, chunks[1].End);
        Assert.Equal(20.0, chunks[^1].End);
    }

    [Fact]
    public void ParseCommentaryResponse_ParsesValidJsonWithTimeOffsets()
    {
        string json = """
[
  { "start": 0.5, "end": 2.5, "text": "I am repositioning to heal", "emphasis": ["repositioning"], "confidence": 0.95 },
  { "start": 3.0, "end": 5.2, "text": "Got him right there", "emphasis": ["Got"], "confidence": 0.88 }
]
""";

        int idCounter = 1;
        double chunkOffset = 10.0;
        var lines = CommentaryService.ParseCommentaryResponse(json, chunkOffset, 18.0, ref idCounter);

        Assert.Equal(2, lines.Count);
        Assert.Equal(1, lines[0].Id);
        Assert.Equal(10.5, lines[0].SourceStartSec, precision: 2);
        Assert.Equal(12.5, lines[0].SourceEndSec, precision: 2);
        Assert.Equal("I am repositioning to heal", lines[0].Text);
        Assert.Contains("repositioning", lines[0].Emphasis!);

        Assert.Equal(2, lines[1].Id);
        Assert.Equal(13.0, lines[1].SourceStartSec, precision: 2);
        Assert.Equal(15.2, lines[1].SourceEndSec, precision: 2);
    }

    [Fact]
    public void ParseCommentaryResponse_MalformedJson_ReturnsEmptyWithoutThrowing()
    {
        int idCounter = 1;
        var lines = CommentaryService.ParseCommentaryResponse("not valid json {", 0, 8.0, ref idCounter);
        Assert.Empty(lines);
    }

    [Fact]
    public void DeduplicateLines_MergesOverlappingChunkSeams()
    {
        var line1 = new CaptionLine(1, 1.0, 3.5, "Pushing forward now", new[] { "Pushing" }, 0.9);
        var line2 = new CaptionLine(2, 6.5, 7.8, "He is low on health", new[] { "low" }, 0.85);
        var line2Dup = new CaptionLine(3, 6.8, 8.2, "He is low on health", new[] { "health" }, 0.95);
        var line3 = new CaptionLine(4, 10.0, 13.0, "Victory achieved", new[] { "Victory" }, 0.99);

        var deduplicated = CommentaryService.DeduplicateLines(new[] { line1, line2, line2Dup, line3 });

        Assert.Equal(3, deduplicated.Count);
        Assert.Equal("Pushing forward now", deduplicated[0].Text);
        Assert.Equal("He is low on health", deduplicated[1].Text);
        Assert.Equal(6.5, deduplicated[1].SourceStartSec, precision: 2);
        Assert.Equal(8.2, deduplicated[1].SourceEndSec, precision: 2);
        Assert.Equal("Victory achieved", deduplicated[2].Text);
    }

    [Fact]
    public async Task GenerateCommentaryAsync_WithMockProvider_ReturnsPopulatedCaptionTrack()
    {
        string fakeJson = """
[
  { "start": 0.5, "end": 2.5, "text": "He chased me so I repositioned", "emphasis": ["chased", "repositioned"], "confidence": 0.96 }
]
""";
        var mockProvider = new MockAiVisionProvider(fakeJson);

        string tempVideo = Path.Combine(Path.GetTempPath(), $"test_video_{Guid.NewGuid():N}.mp4");
        File.WriteAllBytes(tempVideo, new byte[] { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70 });

        try
        {
            var req = new CommentaryRequest(
                tempVideo,
                StartSec: 0.0,
                DurationSec: 5.0,
                Vendor: AiVendor.Anthropic,
                Model: "claude-sonnet-5-5",
                Tone: CaptionTone.Tactical,
                Profile: CommentaryProfile.OtherGame,
                Language: "en",
                Provider: mockProvider);

            var track = await CommentaryService.GenerateCommentaryAsync(req, "test_api_key");

            Assert.NotNull(track);
            Assert.Equal(CaptionTone.Tactical, track.Tone);
            Assert.Single(track.Lines!);

            var line = track.Lines![0];
            Assert.Equal("He chased me so I repositioned", line.Text);
            Assert.NotEmpty(line.Words!);
            Assert.Contains("chased", line.Emphasis!);
        }
        finally
        {
            if (File.Exists(tempVideo)) File.Delete(tempVideo);
        }
    }

    [Fact]
    public async Task A_line_merged_into_an_overlapping_one_is_still_named_in_the_log()
    {
        var provider = new MockAiVisionProvider("""
[
  { "start": 1.0, "end": 3.0, "text": "The mouse is on the floor", "confidence": 0.9 },
  { "start": 1.8, "end": 3.2, "text": "A hand rescues it", "confidence": 0.6 }
]
""");
        string tempVideo = Path.Combine(Path.GetTempPath(), $"test_video_{Guid.NewGuid():N}.mp4");
        File.WriteAllBytes(tempVideo, new byte[] { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70 });
        var log = new List<string>();
        try
        {
            await CommentaryService.GenerateCommentaryAsync(new CommentaryRequest(
                tempVideo, StartSec: 0.0, DurationSec: 5.0, Vendor: AiVendor.Anthropic, Model: "claude-sonnet-5-5",
                Tone: CaptionTone.Tactical, Profile: CommentaryProfile.OtherGame, Language: "en", Provider: provider),
                "test_api_key", consoleLog: s => { lock (log) log.Add(s); });
        }
        finally
        {
            File.Delete(tempVideo);
        }
        Assert.Contains(log, l => l.Contains("left out \"A hand rescues it\"") && l.Contains("overlaps another suggested line"));
    }

    private sealed class MockAiVisionProvider : IAiVisionProvider
    {
        private readonly string _responseJson;

        public MockAiVisionProvider(string responseJson)
        {
            _responseJson = responseJson;
        }

        public AiVendor Vendor => AiVendor.Anthropic;
        public string DefaultModel => "claude-sonnet-5-5";

        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "claude-sonnet-5-5" });

        public Task<string> GenerateJsonAsync(
            string apiKey,
            string model,
            string prompt,
            IReadOnlyList<AiImageInput> images,
            AiVideoInput? video,
            string jsonSchema,
            AiReasoningConfig? reasoning = null,
            GeminiCallOptions? options = null,
            Action<string>? consoleLog = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_responseJson);
        }
    }
}

public sealed class CommentaryTimingTests
{
    static CommentaryTimingTests()
    {
        CommentaryService.FrameSamplerForTests = (_, start, dur, _) => Task.FromResult<IReadOnlyList<AiImageInput>>(new[]
        {
            new AiImageInput(new byte[] { 1 }, "image/jpeg", "[Timestamp: 0.00s]"),
            new AiImageInput(new byte[] { 2 }, "image/jpeg", "[Timestamp: 0.50s]"),
        });
    }

    [Fact]
    public void Parse_KeepsLinesInsideThePart_AndDropsLinesPastIt()
    {
        string json = """[{"start":1,"end":30,"text":"way too long"},{"start":9,"end":10,"text":"past the end"}]""";
        int id = 1;
        Assert.True(CommentaryService.TryParseCommentaryResponse(json, 20.0, 28.0, ref id, out var lines));
        Assert.Single(lines);
        Assert.Equal(21.0, lines[0].SourceStartSec, 3);
        Assert.Equal(28.0, lines[0].SourceEndSec, 3);
    }

    [Fact]
    public void TryParse_FalseForUnreadable_TrueForEmptyArray()
    {
        int id = 1;
        Assert.False(CommentaryService.TryParseCommentaryResponse("{oops", 0, 8, ref id, out _));
        Assert.True(CommentaryService.TryParseCommentaryResponse("[]", 0, 8, ref id, out var none));
        Assert.Empty(none);
    }

    [Fact]
    public void ReadableOnScreen_LengthensLinesInFastForward()
    {
        var tl = OutputTimeline.Create(20000, new[] { new SpeedSegment(10000, 20000, 4.0) });
        var line = new CaptionLine(1, 112.0, 113.2, "quick one");
        var fixedLines = CommentaryService.EnsureReadableOnScreen(new[] { line }, tl, 100.0, 100.0, 120.0);
        double outLen = tl.SourceToOutput(fixedLines[0].SourceEndSec - 100) - tl.SourceToOutput(fixedLines[0].SourceStartSec - 100);
        Assert.True(outLen >= CommentaryService.MinReadableOutputSec - 0.01, $"on screen {outLen:0.00}s");
    }

    [Fact]
    public void ReadableOnScreen_NeverRunsIntoNextLineOrPastRange()
    {
        var tl = OutputTimeline.Create(20000, new[] { new SpeedSegment(0, 20000, 4.0) });
        var a = new CaptionLine(1, 1.0, 1.4, "first");
        var b = new CaptionLine(2, 2.0, 3.0, "second");
        var r = CommentaryService.EnsureReadableOnScreen(new[] { a, b }, tl, 0, 0, 2.5);
        Assert.True(r[0].SourceEndSec <= 2.0 + 1e-6);
        Assert.True(r[1].SourceEndSec <= 2.5 + 1e-6);
    }

    [Fact]
    public void DescribePlayback_ReportsSlowFastAndCut()
    {
        var tl = OutputTimeline.Create(20000, new[] { new SpeedSegment(2000, 4000, 0.5), new SpeedSegment(4000, 6000, 2.0) });
        string? notes = CommentaryService.DescribePlayback(tl, 50.0, 50.0, 58.0);
        Assert.NotNull(notes);
        Assert.Contains("0.5x", notes);
        Assert.Contains("2x", notes);
        Assert.Contains("2.0s to 4.0s", notes);
        Assert.Null(CommentaryService.DescribePlayback(OutputTimeline.Create(20000, null), 0, 0, 8));
    }

    [Fact]
    public void MergeSegment_ReplacesOnlyInsideTheRange()
    {
        var existing = new CaptionTrack(Lines: new[]
        {
            new CaptionLine(1, 1, 3, "before"),
            new CaptionLine(2, 11, 13, "inside"),
            new CaptionLine(3, 9, 12, "crosses the edge"),
            new CaptionLine(4, 25, 27, "after"),
        });
        var generated = new CaptionTrack(CaptionStyle.PopIn, Lines: new[] { new CaptionLine(1, 10.5, 12, "new one") });
        var merged = CommentaryService.MergeSegment(existing, generated, 10, 20);
        Assert.Equal(new[] { "before", "crosses the edge", "new one", "after" }, merged.Lines!.Select(l => l.Text));
        Assert.Equal(10.0, merged.Lines![1].SourceEndSec, 3);
        Assert.Equal(new[] { 1, 2, 3, 4 }, merged.Lines!.Select(l => l.Id));
        Assert.Equal(CaptionStyle.PopIn, merged.Style);
    }

    [Fact]
    public async Task Generate_AddsSegmentStart_AndRetriesUnreadablePartOnce()
    {
        var provider = new SequenceProvider("not json", """[{"start":0.5,"end":2.5,"text":"Got him"}]""");
        string video = Path.Combine(Path.GetTempPath(), $"fvs_c_{Guid.NewGuid():N}.mp4");
        File.WriteAllBytes(video, new byte[] { 0 });
        try
        {
            var req = new CommentaryRequest(video, 42.0, 5.0, AiVendor.Anthropic, "m", Provider: provider);
            var result = await CommentaryService.GenerateCommentaryWithReportAsync(req, "k");
            Assert.Equal(0, result.FailedChunks);
            Assert.Equal(2, provider.Calls);
            Assert.Equal(42.5, result.Track.Lines![0].SourceStartSec, 3);
        }
        finally { File.Delete(video); }
    }

    [Fact]
    public async Task Generate_CountsPartsThatStillFail()
    {
        var provider = new SequenceProvider("bad", "bad", """[{"start":0.5,"end":2,"text":"ok"}]""");
        string video = Path.Combine(Path.GetTempPath(), $"fvs_c_{Guid.NewGuid():N}.mp4");
        File.WriteAllBytes(video, new byte[] { 0 });
        try
        {
            var req = new CommentaryRequest(video, 0, 15.0, AiVendor.Anthropic, "m", Provider: provider, Parallelism: 1);
            var result = await CommentaryService.GenerateCommentaryWithReportAsync(req, "k");
            Assert.Equal(2, result.TotalChunks);
            Assert.Equal(1, result.FailedChunks);
            Assert.Single(result.Track.Lines!);
        }
        finally { File.Delete(video); }
    }

    private static MomentCandidate Moment(int id, double ev, MomentKind kind, string text, double conf = 0.8, double dur = 2.0)
        => new(new CaptionLine(id, ev, ev + dur, text, null, conf), ev, kind);

    private static readonly TimeSpanSec[] Shots = { new(7.6, 9.2), new(10.0, 12.2) };
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Generate_AnOptionalInspectionTimeKeepsTheWholeStoryAndOnlyWritesInsideTheSelection(bool fortnite)
    {
        string work = Path.Combine(FreeVideoStudio.Testing.TestArtifactDirectory.SuiteWork(FreeVideoStudio.Testing.TestOutputSuite.Name), "EditorialReplay");
        Directory.CreateDirectory(work);
        string? footage = Environment.GetEnvironmentVariable(fortnite ? "FVS_REPLAY_WATER_CLIP" : "FVS_REPLAY_PEDESTRIANS");
        string video = footage ?? Path.Combine(work, fortnite ? "water.mp4" : "junction.avi");
        if (footage == null) File.WriteAllBytes(video, [0]);
        var oldFrames = CommentaryService.FrameSamplerForTests;
        var oldStills = CommentaryService.StillSamplerForTests;
        var oldSound = CommentarySound.ProbeForTests;
        var oldPlan = CommentaryService.ViaPlanOverride;
        var log = new List<string>();
        try
        {
            CommentaryService.ViaPlanOverride = _ => true;
            CommentaryService.StillSamplerForTests = footage == null ? (_, _, _) => Task.FromResult<byte[]?>([1]) : null;
            CommentaryService.FrameSamplerForTests = footage == null ? (_, _, _, _) => Task.FromResult<IReadOnlyList<AiImageInput>>([new([1], "image/jpeg", "0 s")]) : null;
            CommentarySound.ProbeForTests = footage == null ? (_, _, _, _) => Task.FromResult(fortnite
                ? new SoundEvidence([new(2.90, 9.25), new(11.45, 12.15)], SoundEvidenceSource.Measured)
                : new SoundEvidence([], SoundEvidenceSource.NoSoundTrack)) : null;
            string story = fortnite
                ? """{"summary":"The player crosses the water before taking off.","beats":[{"start":20,"end":34,"phase":"build-up","what":"Crossing the water."}],"highlights":[{"t":23,"why":"takes the water route","kind":"decision"}]}"""
                : """{"summary":"Pedestrians cross a junction.","beats":[{"start":0,"end":60,"phase":"beginning","what":"People take different paths."}],"highlights":[]}""";
            string part = fortnite
                ? """[{"start":3,"end":5,"event":3,"moment":"decision","text":"Taking the water.","confidence":0.9}]"""
                : """[{"start":15,"end":17,"event":15,"moment":"observation","text":"They cut across the grass.","confidence":0.9}]""";
            double start = fortnite ? 20 : 40, whole = fortnite ? 90 : 60;
            var timeline = OutputTimeline.Create(whole * 1000, null, cuts: fortnite ? [new(40, 42)] : null);
            var request = new CommentaryRequest(video, start, 20, AiVendor.Anthropic, "controlled-replay",
                Profile: fortnite ? CommentaryProfile.Fortnite : CommentaryProfile.Everyday,
                Personality: CommentaryPersonality.FromPreset(fortnite ? CommentaryPreset.HypeStreamer : CommentaryPreset.ChillFriend),
                ForVoice: true, Timeline: timeline, Examine: new(0, whole));
            foreach (string? hint in new[] { null, fortnite ? "Optional inspection time: 44 s in the whole video. Verify independently." : "Optional inspection time: 20 s in the whole video. Verify independently." })
            {
                var provider = new SequenceProvider(story, part);
                var result = await CommentaryService.GenerateCommentaryWithReportAsync(request with { Provider = provider, CustomNotes = hint },
                    "fixture", consoleLog: s => { lock (log) log.Add(s); });
                var line = Assert.Single(result.Track.Lines!);
                Assert.Equal(fortnite ? "Taking the water." : "They cut across the grass.", line.Text);
                Assert.Equal(fortnite ? 29.4 : 55, line.SourceStartSec, 2);
                Assert.InRange(line.SourceEndSec, line.SourceStartSec + 1, start + 20);
                Assert.True(line.LimitVoiceToLine);
                Assert.Equal(2, provider.Calls);
            }
        }
        finally
        {
            CommentaryService.FrameSamplerForTests = oldFrames;
            CommentaryService.StillSamplerForTests = oldStills;
            CommentarySound.ProbeForTests = oldSound;
            CommentaryService.ViaPlanOverride = oldPlan;
            File.WriteAllLines(Path.Combine(work, fortnite ? "water.txt" : "junction.txt"), log);
        }
    }
    [Fact]
    public void QuietSyllablesOverSteadyGameNoise_AreNotEvidenceOfSilence()
    {
        int rate = CommentarySound.Rate;
        var mixed = new float[rate * 5];
        for (int i = 0; i < mixed.Length; i++)
        {
            double t = i / (double)rate;
            double syllables = t is >= 1 and < 3 ? Math.Pow(Math.Max(0, Math.Sin(2 * Math.PI * 3 * t)), 2) : 0;
            mixed[i] = (float)(0.19 * Math.Sin(2 * Math.PI * 460 * t) + 0.12 * Math.Sin(2 * Math.PI * 731 * t)
                + syllables * (0.04 * Math.Sin(2 * Math.PI * 180 * t) + 0.025 * Math.Sin(2 * Math.PI * 900 * t)));
        }
        var spans = CommentarySound.Detect(mixed, rate);
        Assert.Empty(spans);
        Assert.Contains("Quiet speech can be masked", CommentarySound.DescribeForPrompt(new(spans, SoundEvidenceSource.Measured), 0, 5));
    }
    [Fact]
    public void WaterCrossingCanWaitForMeasuredSoundOnlyWhileItsStoryBeatIsStillCurrent()
    {
        var candidate = Moment(1, 23, MomentKind.Decision, "Taking the water.");
        var mix = CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer);
        var context = new EditorialContext(mix, true, 20, 36, 0,
            Highlights: [new(23, "enters water", "decision")], Beats: [new(20, 34, "action", "crossing the water")],
            Sound: new SoundEvidence([new(22.90, 29.25), new(31.45, 32.15)], SoundEvidenceSource.Measured),
            Profile: CommentaryProfile.Fortnite);
        EditorialDecision Select(EditorialContext c) => CommentaryEditorial.Decide([candidate], c, CommentaryChattiness.Normal);
        var after = Assert.Single(Select(context).Kept);
        Assert.Equal(29.40, after.Line.SourceStartSec, 3);
        Assert.InRange(after.Line.SourceEndSec, 30.9, 31.30);
        Assert.Equal(6.4, after.MovedBySec, 3);
        Assert.Null(CommentaryEditorial.FindSlot(candidate, candidate.Kind, context, [new(25, 26)]));
        foreach (var c in new[] { context with { Profile = CommentaryProfile.Everyday },
            context with { Sound = context.Sound! with { Source = SoundEvidenceSource.Heard } },
            context with { Highlights = [] }, context with { RangeEndSec = 30 },
            context with { SceneBreaks = [30] }, context with { Kills = [30] },
            context with { Beats = [new(20, 30, "action", "the crossing")] } })
            Assert.Empty(Select(c).Kept);
        Assert.Contains("past the delay limit", Assert.Single(Select(context with { Profile = CommentaryProfile.OtherGame }).LeftOut).Reason);
    }

    [Theory]
    [InlineData(false, SoundEvidenceSource.Heard)]
    [InlineData(true, SoundEvidenceSource.Heard)]
    [InlineData(false, SoundEvidenceSource.Measured)]
    [InlineData(true, SoundEvidenceSource.Measured)]
    public void DamageEscapeHeal_TheLineWaitsForTheRecovery_AndTheShockwaveStaysClear(bool voice, SoundEvidenceSource source)
    {
        var ctx = new EditorialContext(CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer), voice, 0, 30, 0,
            Sound: new SoundEvidence(Shots, source));
        var d = CommentaryEditorial.Decide(new[]
        {
            Moment(1, 8.0, MomentKind.Danger, "Taking hits from the left"),
            Moment(2, 10.0, MomentKind.Escape, "That shockwave bought me time to heal"),
        }, ctx, CommentaryChattiness.Normal);
        var kept = Assert.Single(d.Kept);
        Assert.Equal(2, kept.Line.Id);
        Assert.Equal(10.0, kept.EventSec, 3);
        Assert.InRange(kept.Line.SourceStartSec, 12.2 + CommentaryEditorial.SoundPadSec, 13.0);
        Assert.Equal(12.4, kept.Line.SourceStartSec, 3);
        Assert.Equal(voice ? 15.5 : 14.4, kept.Line.SourceEndSec, 3);
        Assert.True(kept.Line.SourceEndSec <= 17.0);
        foreach (var s in Shots) Assert.True(kept.Line.SourceEndSec <= s.Start || kept.Line.SourceStartSec >= s.End);
        double need = voice ? 7 / AiCommentaryPrompts.SpokenWordsPerSecond + 0.3 : CommentaryService.MinReadableOutputSec;
        Assert.True(kept.Line.SourceEndSec - kept.Line.SourceStartSec >= need - 1e-6);
        Assert.Contains(d.LeftOut, l => l.Line.Id == 1);
    }

    [Fact]
    public void WithoutSoundEvidence_TheLineStaysAtItsMoment()
    {
        var ctx = new EditorialContext(CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer), false, 0, 30, 0, Sound: SoundEvidence.Unknown);
        var kept = Assert.Single(CommentaryEditorial.Decide(new[] { Moment(2, 10.0, MomentKind.Escape, "Out of there") }, ctx, CommentaryChattiness.Normal).Kept);
        Assert.Equal(10.0, kept.Line.SourceStartSec, 3);
    }

    private static float[] Noise(double sec, double amp, int seed = 7)
    {
        var rng = new Random(seed);
        var s = new float[(int)(sec * CommentarySound.Rate)];
        for (int i = 0; i < s.Length; i++) s[i] = (float)((rng.NextDouble() * 2 - 1) * amp);
        return s;
    }

    private static void Tone(float[] buf, double from, double to, double amp, bool syllables = false)
    {
        for (int i = (int)(from * CommentarySound.Rate); i < (int)(to * CommentarySound.Rate) && i < buf.Length; i++)
        {
            double t = i / (double)CommentarySound.Rate;
            if (syllables && (t - from) % 0.3 >= 0.2) continue;
            buf[i] += (float)(amp * Math.Sin(2 * Math.PI * 300 * t));
        }
    }

    [Fact]
    public void PictureOnly_AQuietConversationIsFoundOnThisPc_AndTheLineWaitsForThePause()
    {
        var audio = Noise(16, 0.0003);
        Tone(audio, 2, 8, 0.01, syllables: true);
        Tone(audio, 10, 14, 0.01, syllables: true);
        var spans = CommentarySound.Detect(audio, CommentarySound.Rate);
        Assert.Equal(2, spans.Count);
        Assert.InRange(spans[0].Start, 1.9, 2.1);
        Assert.InRange(spans[0].End, 7.9, 8.1);
        var sound = new SoundEvidence(spans, SoundEvidenceSource.Measured);
        var ctx = new EditorialContext(CommentaryPersonality.FromPreset(CommentaryPreset.ChillFriend), false, 0, 16, 0, Sound: sound);
        var kept = Assert.Single(CommentaryEditorial.Decide(new[] { Moment(1, 4, MomentKind.Surprise, "She did not expect that answer") }, ctx, CommentaryChattiness.Normal).Kept);
        Assert.True(kept.Line.SourceStartSec >= spans[0].End + CommentaryEditorial.SoundPadSec - 1e-6);
        Assert.True(kept.Line.SourceEndSec <= spans[1].Start - CommentaryEditorial.SoundPadSec + 1e-6);
        var voiced = ctx with { ForVoice = true };
        var d = CommentaryEditorial.Decide(new[] { Moment(1, 4, MomentKind.Surprise, "She really did not expect that answer from him today") }, voiced, CommentaryChattiness.Normal);
        Assert.Empty(d.Kept);
        Assert.Contains("no clear moment", Assert.Single(d.LeftOut).Reason);
    }

    [Fact]
    public void PictureOnly_AnImportantQuietSoundIsProtected_ButLoudSteadyFootageLeavesGaps()
    {
        var quiet = Noise(10, 0.0001);
        Tone(quiet, 5.0, 5.15, 0.003);
        var click = Assert.Single(CommentarySound.Detect(quiet, CommentarySound.Rate));
        Assert.InRange(click.Start, 4.95, 5.05);
        var ctx = new EditorialContext(CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer), false, 0, 10, 0,
            Sound: new SoundEvidence(new[] { click }, SoundEvidenceSource.Measured));
        var kept = Assert.Single(CommentaryEditorial.Decide(new[] { Moment(1, 4.9, MomentKind.Surprise, "What was that?") }, ctx, CommentaryChattiness.Normal).Kept);
        Assert.True(kept.Line.SourceStartSec >= click.End + CommentaryEditorial.SoundPadSec - 1e-6);

        var loud = Noise(20, 0.3);
        Tone(loud, 9.0, 9.3, 1.0);
        var bang = Assert.Single(CommentarySound.Detect(loud, CommentarySound.Rate));
        Assert.InRange(bang.Start, 8.9, 9.1);
        var loudCtx = ctx with { RangeEndSec = 20, Sound = new SoundEvidence(new[] { bang }, SoundEvidenceSource.Measured) };
        Assert.Equal(3.0, Assert.Single(CommentaryEditorial.Decide(new[] { Moment(1, 3, MomentKind.Danger, "Engines everywhere") }, loudCtx, CommentaryChattiness.Normal).Kept).Line.SourceStartSec, 3);
        Assert.Empty(CommentarySound.Detect(Noise(5, 0.0), CommentarySound.Rate));
    }

    [Fact]
    public void AClipWithNoUsableGap_GetsNoLine()
    {
        var sound = new SoundEvidence(new[] { new TimeSpanSec(0, 20) }, SoundEvidenceSource.Heard);
        var ctx = new EditorialContext(CommentaryPersonality.FromPreset(CommentaryPreset.RoastMe), false, 0, 20, 0, Sound: sound);
        var d = CommentaryEditorial.Decide(new[] { Moment(1, 6, MomentKind.Mistake, "Walked straight into the door", 0.9) }, ctx, CommentaryChattiness.Busy);
        Assert.Empty(d.Kept);
        Assert.Contains("no clear moment", Assert.Single(d.LeftOut).Reason);
    }

    [Fact]
    public void SpeedEditedClips_AreJudgedOnTheFinishedClock()
    {
        var fast = OutputTimeline.Create(40000, new[] { new SpeedSegment(0, 40000, 4.0) });
        var mix = CommentaryPersonality.FromPreset(CommentaryPreset.ChillFriend);
        EditorialContext Ctx(OutputTimeline? tl) => new(mix, false, 0, 40, 0, tl,
            Beats: new[] { new StoryBeat(0, 40, "beginning", "a long run across the map") });
        var remark = new[] { Moment(1, 16, MomentKind.Observation, "Still running, huh") };
        Assert.Single(CommentaryEditorial.Decide(remark, Ctx(null), CommentaryChattiness.Normal).Kept);
        var sped = CommentaryEditorial.Decide(remark, Ctx(fast), CommentaryChattiness.Normal);
        Assert.Empty(sped.Kept);
        Assert.Contains("only 4.0 s", Assert.Single(sped.LeftOut).Reason);
        var hit = Assert.Single(CommentaryEditorial.Decide(new[] { Moment(2, 20, MomentKind.Danger, "Ouch", dur: 1.0) }, Ctx(fast), CommentaryChattiness.Normal).Kept).Line;
        Assert.True(fast.SourceToOutput(hit.SourceEndSec) - fast.SourceToOutput(hit.SourceStartSec) >= mix.MinReadableSec - 0.01);
    }

    [Fact]
    public void NarrationNeverSpillsIntoTheNextClip()
    {
        var ctx = new EditorialContext(CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer), true, 0, 20, 0, SceneBreaks: new[] { 10.0 });
        var d = CommentaryEditorial.Decide(new[] { Moment(1, 8.5, MomentKind.Escape, "Made it out of the storm just barely there") }, ctx, CommentaryChattiness.Normal);
        Assert.Empty(d.Kept);
        var shortLine = Assert.Single(CommentaryEditorial.Decide(new[] { Moment(1, 8.5, MomentKind.Escape, "Made it out") }, ctx, CommentaryChattiness.Normal).Kept).Line;
        Assert.True(shortLine.SourceEndSec <= 10.0 + 1e-6);
    }

    [Fact]
    public void AHearingProviderReturnsSoundsAndEventTimes()
    {
        int id = 1;
        Assert.True(CommentaryService.TryParseCandidates(
            """{"lines":[{"start":2,"end":4,"text":"Out!","event":0.2,"moment":"Escape"}],"sounds":[{"start":0,"end":1.5,"what":"shockwave"}]}""",
            10, 20, ref id, out var c, out var heard));
        var m = Assert.Single(c);
        Assert.Equal(10.2, m.EventSec, 3);
        Assert.Equal(12.0, m.Line.SourceStartSec, 3);
        Assert.Equal(MomentKind.Escape, m.Kind);
        Assert.Equal(SoundEvidenceSource.Heard, heard!.Source);
        Assert.Equal(new TimeSpanSec(10, 11.5), Assert.Single(heard.Protected));
        Assert.True(CommentaryService.TryParseCandidates("""[{"start":1,"end":2,"text":"Hi"}]""", 0, 8, ref id, out var plain, out var none));
        Assert.Null(none);
        Assert.Equal(MomentKind.Unspecified, plain[0].Kind);
        Assert.Equal(1.0, plain[0].EventSec, 3);
    }

    [Fact]
    public async Task PictureOnlyRun_TellsTheAiWhereThePcHeardSound_AndPlacesTheLineAfterIt()
    {
        string video = Path.Combine(FreeVideoStudio.Testing.TestArtifactDirectory.SuiteWork(FreeVideoStudio.Testing.TestOutputSuite.Name), "editorial_sound.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(video)!);
        File.WriteAllBytes(video, new byte[] { 0 });
        CommentarySound.ProbeForTests = (_, _, _, _) => Task.FromResult(new SoundEvidence(new[] { new TimeSpanSec(2.0, 6.0) }, SoundEvidenceSource.Measured));
        try
        {
            var provider = new RecordingProvider("""[{"start":2,"end":4,"text":"Did not see that coming","event":2,"moment":"surprise"}]""");
            var result = await CommentaryService.GenerateCommentaryWithReportAsync(
                new CommentaryRequest(video, 0, 10, AiVendor.Anthropic, "m", Provider: provider), "k");
            Assert.Contains("found talking or sounds that may matter at: 2.0–6.0 s", provider.Prompts[0]);
            Assert.Contains("Separate WHEN something happens", provider.Prompts[0]);
            var line = Assert.Single(result.Track.Lines!);
            Assert.True(line.SourceStartSec >= 6.0 + CommentaryEditorial.SoundPadSec - 1e-6);
        }
        finally { CommentarySound.ProbeForTests = null; }
    }

    [Theory]
    [InlineData(0.2, false)]
    [InlineData(0.5, false)]
    [InlineData(1.0, true)]
    public void PictureOnly_SpeechUnderSteadyGameNoise_IsProtectedOnlyWhenClearlyLouderThanTheNoise(double speechAmp, bool found)
    {
        var mix = Noise(20, 0.3, seed: 11);
        Tone(mix, 8.0, 12.0, speechAmp, syllables: true);
        var spans = CommentarySound.Detect(mix, CommentarySound.Rate);
        Assert.Equal(found, spans.Any(s => s.Start < 12.0 && s.End > 8.0));
        Assert.DoesNotContain(spans, s => s.End < 7.5 || s.Start > 12.5);
    }

    [Theory]
    [InlineData(1, "Stream map 0:a:0 matches no streams. Output file does not contain any stream", true, 0, SoundEvidenceSource.NoSoundTrack)]
    [InlineData(0, "", true, 0, SoundEvidenceSource.NoSoundTrack)]
    [InlineData(1, "Invalid data found when processing input", false, 0, SoundEvidenceSource.Unknown)]
    [InlineData(-1, "timed out", false, 0, SoundEvidenceSource.Unknown)]
    [InlineData(0, "", false, 0, SoundEvidenceSource.Unknown)]
    [InlineData(0, "", true, 16000, SoundEvidenceSource.Measured)]
    public void SoundCheck_TellsAFailedCheckApartFromAClipWithNoSoundTrack(int exit, string err, bool exists, long bytes, SoundEvidenceSource expected)
    {
        Assert.Equal(expected, CommentarySound.Classify(exit, err, exists, bytes));
    }

    [Theory]
    [InlineData(SoundEvidenceSource.Unknown, true)]
    [InlineData(SoundEvidenceSource.NoSoundTrack, false)]
    public async Task FailedSoundCheck_IsToldToTheAiAndTheUser_ButAClipWithoutSoundIsNot(SoundEvidenceSource source, bool warned)
    {
        string video = Path.Combine(FreeVideoStudio.Testing.TestArtifactDirectory.SuiteWork(FreeVideoStudio.Testing.TestOutputSuite.Name), "editorial_unknown_sound.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(video)!);
        File.WriteAllBytes(video, new byte[] { 0 });
        CommentarySound.ProbeForTests = (_, _, _, _) => Task.FromResult(new SoundEvidence(Array.Empty<TimeSpanSec>(), source));
        try
        {
            var provider = new RecordingProvider("""[{"start":2,"end":4,"text":"Did not see that coming","event":2,"moment":"surprise"}]""");
            var result = await CommentaryService.GenerateCommentaryWithReportAsync(
                new CommentaryRequest(video, 0, 10, AiVendor.Anthropic, "m", Provider: provider), "k");
            Assert.Single(result.Track.Lines!);
            Assert.Equal(warned, (result.ContextNote ?? "").Contains(CommentarySound.UnknownSoundNote));
            Assert.Equal(warned, provider.Prompts[0].Contains("Nobody could check this clip's sound", StringComparison.Ordinal));
            Assert.Equal(!warned, provider.Prompts[0].Contains("no sound track", StringComparison.OrdinalIgnoreCase));
        }
        finally { CommentarySound.ProbeForTests = null; }
    }

    [Fact]
    public async Task Rewrite_PicksTheBestAlternativeThatDoesNotRepeatOrForceAJoke_WithVoiceOnOrOff()
    {
        string video = Path.Combine(FreeVideoStudio.Testing.TestArtifactDirectory.SuiteWork(FreeVideoStudio.Testing.TestOutputSuite.Name), "editorial_rewrite.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(video)!);
        File.WriteAllBytes(video, new byte[] { 0 });
        foreach (bool voice in new[] { false, true })
        {
            var provider = new RecordingProvider("""
                [{"start":0,"end":2,"text":"Healing behind the wall again","event":0,"moment":"breather","confidence":0.9},
                 {"start":0,"end":2,"text":"I totally whiffed that","event":0,"moment":"mistake","confidence":0.5},
                 {"start":0,"end":2,"text":"Shield is back, pushing now","event":0,"moment":"decision","confidence":0.8}]
                """);
            var req = new CommentaryRequest(video, 4, 2.5, AiVendor.Anthropic, "m", Provider: provider, RewriteOf: "old line",
                ForVoice: voice, OtherLines: new[] { "Healing behind the wall" },
                Personality: CommentaryPersonality.FromPreset(CommentaryPreset.RoastMe));
            var result = await CommentaryService.GenerateCommentaryWithReportAsync(req, "k");
            var line = Assert.Single(result.Track.Lines!);
            Assert.Equal("Shield is back, pushing now", line.Text);
            Assert.Equal(4.0, line.SourceStartSec, 3);
            Assert.Contains("1 to 3 different lines", provider.Prompts[0]);
            Assert.Contains("- Healing behind the wall", provider.Prompts[0]);
            Assert.Equal(voice, provider.Prompts[0].Contains("Spoken voice", StringComparison.Ordinal));
        }
    }

    private sealed class RecordingProvider : IAiVisionProvider
    {
        private readonly string _answer;
        public readonly List<string> Prompts = new();
        public RecordingProvider(string answer) => _answer = answer;
        public AiVendor Vendor => AiVendor.Anthropic;
        public string DefaultModel => "m";
        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images,
            AiVideoInput? video, string jsonSchema, AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null,
            Action<string>? userLog = null, CancellationToken ct = default)
        {
            lock (Prompts) Prompts.Add(prompt);
            return Task.FromResult(_answer);
        }
    }

    private sealed class SequenceProvider : IAiVisionProvider
    {
        private readonly Queue<string> _answers;
        public int Calls;
        public SequenceProvider(params string[] answers) => _answers = new Queue<string>(answers);
        public AiVendor Vendor => AiVendor.Anthropic;
        public string DefaultModel => "m";
        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images,
            AiVideoInput? video, string jsonSchema, AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null,
            Action<string>? userLog = null, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(_answers.Count > 0 ? _answers.Dequeue() : "[]");
        }
    }
}
