using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

[CollectionDefinition("Commentary reuse", DisableParallelization = true)]
public sealed class CommentaryReuseCollection
{
}

[Collection("Commentary reuse")]
public sealed class CommentaryReuseTests
{
    private const string StoryJson = """
{"summary":"I take a hit, escape behind a rock, climb the hill and shoot down from it.",
 "events":[{"t":12,"what":"takes a hit"},{"t":14,"what":"escapes behind a rock"},{"t":30,"what":"climbs the hill"},{"t":45,"what":"shoots down from the hill"}],
 "beats":[{"start":0,"end":20,"phase":"build-up","what":"hit and escape"},{"start":20,"end":40,"phase":"suspense","what":"climb"},{"start":40,"end":60,"phase":"climax","what":"fight from the hill"}],
 "highlights":[{"t":12,"why":"hit","kind":"danger"},{"t":14,"why":"escape","kind":"escape"},{"t":45,"why":"uses the height","kind":"payoff","explains":30}]}
""";

    private sealed class Provider : IAiVisionProvider
    {
        public readonly ConcurrentQueue<(bool Story, string Prompt)> Calls = new();
        public Func<CancellationToken, Task>? BeforeStoryAnswer;
        public AiVendor Vendor { get; init; } = AiVendor.Anthropic;
        public string DefaultModel => "m";
        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public async Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images,
            AiVideoInput? video, string jsonSchema, AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null,
            Action<string>? userLog = null, CancellationToken ct = default)
        {
            bool story = jsonSchema == CommentaryStoryBuilder.StoryJsonSchema;
            Calls.Enqueue((story, prompt));
            if (story)
            {
                if (BeforeStoryAnswer != null) await BeforeStoryAnswer(ct);
                return StoryJson;
            }
            await Task.Yield();
            return "[{\"start\":1,\"end\":3,\"event\":0.8,\"moment\":\"danger\",\"confidence\":0.8,\"text\":\"line " + Guid.NewGuid().ToString("N")[..6] + "\"}]";
        }
        public int Stories => Calls.Count(c => c.Story);
        public IReadOnlyList<string> PartPrompts => Calls.Where(c => !c.Story).Select(c => c.Prompt).ToList();
    }

    private sealed class Rig : IDisposable
    {
        private readonly Func<string, double, double, CancellationToken, Task<IReadOnlyList<AiImageInput>>>? _oldFrames = CommentaryService.FrameSamplerForTests;
        private readonly Func<AiVendor, bool>? _oldPlan = CommentaryService.ViaPlanOverride;
        public int PartExtractions;
        public int StillExtractions;
        public int SoundChecks;
        public int ActivePartExtractions;
        public Func<string, double, CancellationToken, Task>? OnPartExtraction;

        public Rig()
        {
            CommentaryEvidence.Clear();
            CommentaryEvidence.EnabledForTests = true;
            CommentaryService.ViaPlanOverride = _ => false;
            CommentaryService.FrameSamplerForTests = async (path, start, dur, ct) =>
            {
                Interlocked.Increment(ref PartExtractions);
                Interlocked.Increment(ref ActivePartExtractions);
                try
                {
                    if (OnPartExtraction != null) await OnPartExtraction(path, start, ct);
                    return Enumerable.Range(0, (int)Math.Round(dur * 2)).Select(i =>
                        new AiImageInput(new byte[] { 7, (byte)i, (byte)start }, "image/jpeg", $"[Timestamp: {i * 0.5:0.00}s]")).ToList();
                }
                finally { Interlocked.Decrement(ref ActivePartExtractions); }
            };
            CommentaryService.StillSamplerForTests = (path, sec, _) =>
            {
                Interlocked.Increment(ref StillExtractions);
                return Task.FromResult<byte[]?>(new byte[] { 9, (byte)(sec * 4), (byte)new FileInfo(path).Length }.Concat(BitConverter.GetBytes(StringComparer.Ordinal.GetHashCode(path))).ToArray());
            };
            CommentarySound.ProbeForTests = (_, _, _, _) =>
            {
                Interlocked.Increment(ref SoundChecks);
                return Task.FromResult(new SoundEvidence(Array.Empty<TimeSpanSec>(), SoundEvidenceSource.Measured));
            };
        }

        public void Reset()
        {
            PartExtractions = 0;
            StillExtractions = 0;
            SoundChecks = 0;
        }

        public void Dispose()
        {
            CommentaryService.FrameSamplerForTests = _oldFrames;
            CommentaryService.ViaPlanOverride = _oldPlan;
            CommentaryService.StillSamplerForTests = null;
            CommentarySound.ProbeForTests = null;
            CommentaryEvidence.EnabledForTests = false;
            CommentaryEvidence.Clear();
        }
    }

    private static string Video(string name, int bytes = 1)
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "CommentaryReuse", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, Enumerable.Repeat((byte)1, bytes).ToArray());
        return path;
    }

    private static CommentaryRequest Whole(string video, CommentaryPersonality? style = null, OutputTimeline? timeline = null)
        => new(video, 0, 60, AiVendor.Anthropic, "m", Profile: CommentaryProfile.Fortnite,
            Personality: style ?? CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer),
            Timeline: timeline ?? OutputTimeline.Create(60_000, null), Examine: new CommentaryExamine(0, 60));

    private static async Task<(CommentaryResult Result, Provider Provider)> Run(CommentaryRequest request, CancellationToken ct = default, Provider? provider = null)
    {
        provider ??= new Provider();
        var result = await CommentaryService.GenerateCommentaryWithReportAsync(request with { Provider = provider }, "k", cancellationToken: ct);
        return (result, provider);
    }

    [Fact]
    public async Task Repeat_run_reuses_story_pictures_part_media_and_sound_but_still_asks_for_lines()
    {
        using var rig = new Rig();
        string v = Video("repeat.mp4");
        var (first, p1) = await Run(Whole(v));
        int parts = CommentaryStoryBuilder.PlanParts(Whole(v)).Count;
        Assert.Equal(1, p1.Stories);
        Assert.Equal(parts, p1.PartPrompts.Count);
        Assert.Equal(CommentaryStoryBuilder.StoryStillTimes(Whole(v)).Count, rig.StillExtractions);
        Assert.Equal(parts, rig.PartExtractions);
        Assert.Equal(parts, rig.SoundChecks);
        Assert.NotEmpty(first.Track.Lines!);
        Assert.Equal(0, CommentaryService.StoryStillCount(Whole(v)));

        rig.Reset();
        var (second, p2) = await Run(Whole(v));
        Assert.Equal(0, p2.Stories);
        Assert.Equal(parts, p2.PartPrompts.Count);
        Assert.Equal(0, rig.StillExtractions);
        Assert.Equal(0, rig.PartExtractions);
        Assert.Equal(0, rig.SoundChecks);
        Assert.Contains(p2.PartPrompts, p => p.Contains("takes a hit", StringComparison.Ordinal));
        Assert.NotEmpty(second.Track.Lines!);
        Assert.True(CommentaryEvidence.Stats.StoriesReused >= 1);
    }

    [Fact]
    public async Task Changed_style_reuses_the_facts_but_asks_again_with_its_own_focus()
    {
        using var rig = new Rig();
        string v = Video("style.mp4");
        var hype = CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer);
        var coach = CommentaryPersonality.FromPreset(CommentaryPreset.Coach);
        var (_, p1) = await Run(Whole(v, hype));
        rig.Reset();
        var (_, p2) = await Run(Whole(v, coach));
        Assert.Equal(0, p2.Stories);
        Assert.Equal(p1.PartPrompts.Count, p2.PartPrompts.Count);
        Assert.Equal(0, rig.StillExtractions + rig.PartExtractions + rig.SoundChecks);
        string hypeFocus = CommentaryEditorial.DescribeFocus(hype, CommentaryProfile.Fortnite);
        string coachFocus = CommentaryEditorial.DescribeFocus(coach, CommentaryProfile.Fortnite);
        Assert.NotEqual(hypeFocus, coachFocus);
        Assert.All(p1.PartPrompts, p => Assert.Contains(hypeFocus, p));
        Assert.All(p2.PartPrompts, p => Assert.Contains(coachFocus, p));
    }

    [Fact]
    public async Task Narrower_selection_keeps_the_whole_story_and_writes_only_inside_it()
    {
        using var rig = new Rig();
        string v = Video("select.mp4");
        await Run(Whole(v));
        rig.Reset();
        var narrow = Whole(v) with { StartSec = 20, DurationSec = 10 };
        var (result, p) = await Run(narrow);
        Assert.Equal(0, p.Stories);
        Assert.Equal(0, rig.StillExtractions);
        Assert.Equal(CommentaryStoryBuilder.PlanParts(narrow).Count, rig.PartExtractions);
        var prompt = Assert.Single(p.PartPrompts);
        Assert.Contains("Already seen by the viewer", prompt);
        Assert.Contains("takes a hit", prompt);
        Assert.Contains("escapes behind a rock", prompt);
        Assert.All(result.Track.Lines!, l => Assert.True(l.SourceStartSec >= 20 - 1e-6 && l.SourceEndSec <= 30 + 1e-6, $"{l.SourceStartSec}-{l.SourceEndSec}"));
    }

    [Fact]
    public async Task Block_at_the_videos_own_speed_keeps_the_story_for_the_selection_it_marks()
    {
        using var rig = new Rig();
        string v = Video("block.mp4");
        var cuts = new[] { new OutputTimeline.Cut(22, 24) };
        OutputTimeline Edit(double blockSpeed) => OutputTimeline.Create(60_000,
            new[] { new SpeedSegment(20_000, 30_000, blockSpeed) }, cuts: cuts);
        await Run(Whole(v, timeline: OutputTimeline.Create(60_000, null, cuts: cuts)));

        rig.Reset();
        var (_, marked) = await Run(Whole(v, timeline: Edit(1.0)) with { StartSec = 20, DurationSec = 10 });
        Assert.Equal(0, marked.Stories);
        Assert.Equal(0, rig.StillExtractions);
        Assert.Single(marked.PartPrompts);

        var (_, faster) = await Run(Whole(v, timeline: Edit(2.0)) with { StartSec = 20, DurationSec = 10 });
        Assert.Equal(1, faster.Stories);

        string Signature(OutputTimeline t) => CommentaryEvidence.EditSignature(t, 0, 0, 60);
        Assert.Equal(Signature(OutputTimeline.Create(60_000, null, cuts: cuts)), Signature(Edit(1.0)));
        Assert.NotEqual(Signature(OutputTimeline.Create(60_000, null)), Signature(Edit(1.0)));
        Assert.NotEqual(Signature(OutputTimeline.Create(60_000, null)),
            Signature(OutputTimeline.Create(60_000, new[] { new SpeedSegment(25_000, 27_000, 0) })));
    }

    [Fact]
    public async Task Cut_speed_clip_order_footage_and_company_changes_ask_for_a_new_story()
    {
        using var rig = new Rig();
        string v = Video("edit.mp4", 4);
        await Run(Whole(v));

        rig.Reset();
        var cut = OutputTimeline.Create(60_000, null, cuts: new[] { new OutputTimeline.Cut(10, 12) });
        var (_, afterCut) = await Run(Whole(v, timeline: cut));
        Assert.Equal(1, afterCut.Stories);
        Assert.Equal(0, rig.StillExtractions);
        Assert.Equal(0, rig.PartExtractions);

        var speed = OutputTimeline.Create(60_000, new[] { new SpeedSegment(20_000, 30_000, 2.0) });
        var (_, afterSpeed) = await Run(Whole(v, timeline: speed));
        Assert.Equal(1, afterSpeed.Stories);

        var (_, otherModel) = await Run(Whole(v) with { Model = "other-model" });
        Assert.Equal(1, otherModel.Stories);

        rig.Reset();
        File.WriteAllBytes(v, new byte[] { 2, 2, 2, 2, 2, 2, 2 });
        var (_, newFootage) = await Run(Whole(v));
        Assert.Equal(1, newFootage.Stories);
        Assert.Equal(CommentaryStoryBuilder.StoryStillTimes(Whole(v)).Count, rig.StillExtractions);
        Assert.Equal(CommentaryStoryBuilder.PlanParts(Whole(v)).Count, rig.PartExtractions);

        string a = Video("a.mp4"), b = Video("b.mp4");
        CommentaryRequest Joined(params CommentaryPiece[] pieces) => new(a, 0, 40, AiVendor.Anthropic, "m", Profile: CommentaryProfile.Fortnite,
            Pieces: pieces, Examine: new CommentaryExamine(0, 40, pieces));
        var (_, ab) = await Run(Joined(new CommentaryPiece(a, 0, 0, 20), new CommentaryPiece(b, 0, 20, 20)));
        var (_, abAgain) = await Run(Joined(new CommentaryPiece(a, 0, 0, 20), new CommentaryPiece(b, 0, 20, 20)));
        var (_, ba) = await Run(Joined(new CommentaryPiece(b, 0, 0, 20), new CommentaryPiece(a, 0, 20, 20)));
        Assert.Equal(1, ab.Stories);
        Assert.Equal(0, abAgain.Stories);
        Assert.Equal(1, ba.Stories);

        Assert.NotEqual(CommentaryService.PartMediaKey(AiVendor.Google, v, 0, 30), CommentaryService.PartMediaKey(AiVendor.Anthropic, v, 0, 30));
        Assert.NotEqual(CommentaryService.StoryFactKey(Whole(v), AiVendor.Anthropic, "m"), CommentaryService.StoryFactKey(Whole(v), AiVendor.OpenAI, "m"));
    }

    [Fact]
    public async Task Cancelled_run_keeps_no_partial_media_or_story_and_leaves_nothing_running()
    {
        using var rig = new Rig();
        string v = Video("cancel.mp4");
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.OnPartExtraction = async (_, _, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
        };
        var provider = new Provider { BeforeStoryAnswer = async ct => { await started.Task.WaitAsync(TimeSpan.FromSeconds(10)); cts.Cancel(); ct.ThrowIfCancellationRequested(); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(Whole(v), cts.Token, provider));
        Assert.Equal(0, rig.ActivePartExtractions);
        Assert.True(rig.PartExtractions >= 1, "parts were being prepared while the AI looked at the story");

        rig.Reset();
        rig.OnPartExtraction = null;
        var (result, p) = await Run(Whole(v));
        Assert.Equal(1, p.Stories);
        Assert.Equal(CommentaryStoryBuilder.PlanParts(Whole(v)).Count, rig.PartExtractions);
        Assert.NotEmpty(result.Track.Lines!);
    }

    [Fact]
    public async Task Failed_preparation_is_reported_and_never_kept()
    {
        using var rig = new Rig();
        string v = Video("fail.mp4");
        bool failing = true;
        rig.OnPartExtraction = (_, start, _) => failing && start >= 9 && start < 10
            ? throw new InvalidOperationException("FFmpeg could not read this part")
            : Task.CompletedTask;
        var noStory = Whole(v) with { StoryFirst = false, Examine = null };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(noStory));
        Assert.Contains("FFmpeg could not read this part", ex.Message);
        Assert.Equal(0, rig.ActivePartExtractions);

        failing = false;
        rig.Reset();
        var (result, _) = await Run(noStory);
        Assert.NotEmpty(result.Track.Lines!);
        Assert.True(rig.PartExtractions >= 1, "the failed part is prepared again, not taken from the cache");
    }

    [Fact]
    public async Task Overlapping_runs_prepare_each_part_once()
    {
        using var rig = new Rig();
        string v = Video("overlap.mp4");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.OnPartExtraction = (_, _, ct) => gate.Task.WaitAsync(ct);
        var one = Run(Whole(v));
        var two = Run(Whole(v, CommentaryPersonality.FromPreset(CommentaryPreset.RoastMe)));
        await Task.Delay(200);
        gate.SetResult();
        var results = await Task.WhenAll(one, two);
        Assert.Equal(CommentaryStoryBuilder.PlanParts(Whole(v)).Count, rig.PartExtractions);
        Assert.Equal(CommentaryStoryBuilder.StoryStillTimes(Whole(v)).Count, rig.StillExtractions);
        Assert.Equal(CommentaryStoryBuilder.PlanParts(Whole(v)).Count, rig.SoundChecks);
        Assert.All(results, r => Assert.NotEmpty(r.Result.Track.Lines!));
        Assert.True(CommentaryEvidence.Stats.Joined >= 1);
    }

    [Fact]
    public async Task Parts_are_prepared_while_the_story_request_is_out()
    {
        using var rig = new Rig();
        string v = Video("prefetch.mp4");
        var partPrepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.OnPartExtraction = (_, _, _) => { partPrepared.TrySetResult(); return Task.CompletedTask; };
        bool preparedBeforeAnswer = false;
        var provider = new Provider
        {
            BeforeStoryAnswer = async ct =>
            {
                await partPrepared.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                preparedBeforeAnswer = true;
            },
        };
        var (result, p) = await Run(Whole(v), provider: provider);
        Assert.True(preparedBeforeAnswer);
        Assert.Equal(1, p.Stories);
        Assert.Equal(CommentaryStoryBuilder.PlanParts(Whole(v)).Count, rig.PartExtractions);
        Assert.NotEmpty(result.Track.Lines!);
    }

    [Fact]
    public void Evidence_cache_stays_inside_its_memory_budget()
    {
        CommentaryEvidence.Clear();
        CommentaryEvidence.EnabledForTests = true;
        try
        {
            long chunk = CommentaryEvidence.MaxBytes / 4 + 1;
            for (int i = 0; i < 8; i++)
            {
                int n = i;
                CommentaryEvidence.GetAsync(CommentaryEvidence.Kind.PartMedia, "budget-" + n,
                    _ => Task.FromResult(new byte[1]), _ => chunk, _ => true, CancellationToken.None).GetAwaiter().GetResult();
            }
            Assert.True(CommentaryEvidence.CachedBytes <= CommentaryEvidence.MaxBytes, $"{CommentaryEvidence.CachedBytes}");
        }
        finally
        {
            CommentaryEvidence.EnabledForTests = false;
            CommentaryEvidence.Clear();
        }
    }
}
