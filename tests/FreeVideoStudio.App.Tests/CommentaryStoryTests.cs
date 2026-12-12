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

public sealed class CommentaryStoryTests
{
    private const string StoryJson = """{"summary":"I land, loot, get pushed by two players and win the final fight.","highlights":[{"t":14,"why":"two players push"},{"t":25,"why":"final fight"}],"beats":[{"start":0,"end":10,"phase":"beginning","what":"I land and loot."},{"start":10,"end":20,"phase":"Rising tension","what":"Two players push me."},{"start":20,"end":30,"phase":"climax","what":"I win the final fight."}]}""";

    [Fact]
    public void Joined_clips_are_split_per_clip_and_keep_their_place_on_the_joined_timeline()
    {
        var r = new CommentaryRequest("a.mp4", 0, 30, AiVendor.Anthropic, null,
            Pieces: new[] { new CommentaryPiece("a.mp4", 5, 0, 12), new CommentaryPiece("b.mp4", 100, 12, 18) });
        var parts = CommentaryStoryBuilder.PlanParts(r);
        Assert.Contains(parts, p => p.Path == "a.mp4" && p.Start == 0 && p.SourceStartSec == 5);
        Assert.Contains(parts, p => p.Path == "b.mp4" && p.Start == 12 && p.SourceStartSec == 100);
        Assert.All(parts.Where(p => p.Path == "a.mp4"), p => Assert.True(p.End <= 12.001));
        Assert.All(parts.Where(p => p.Path == "b.mp4"), p => Assert.True(p.Start >= 12 && p.End <= 30.001));
        Assert.Equal((Path: "b.mp4", SourceSec: 103.0), CommentaryStoryBuilder.Locate(r, 15));
    }

    [Fact]
    public void A_single_video_plans_the_same_parts_as_before()
    {
        var r = new CommentaryRequest("a.mp4", 7, 45, AiVendor.Google, null);
        var parts = CommentaryStoryBuilder.PlanParts(r);
        var old = CommentaryService.PlanChunksFor(AiVendor.Google, 45);
        Assert.Equal(old.Count, parts.Count);
        for (int i = 0; i < old.Count; i++)
        {
            Assert.Equal(old[i].Start, parts[i].Start, 6);
            Assert.Equal(7 + old[i].Start, parts[i].SourceStartSec, 6);
        }
    }

    [Fact]
    public void Story_stills_spread_over_the_whole_video_with_a_cap()
    {
        var t = CommentaryStoryBuilder.StillTimes(600);
        Assert.Equal(CommentaryStoryBuilder.MaxStills, t.Count);
        Assert.True(t[0] < 30 && t[^1] > 570);
        Assert.Equal(2, CommentaryStoryBuilder.StillTimes(7.0).Count);
    }

    [Fact]
    public void Story_answer_is_read_and_its_phases_named()
    {
        Assert.True(CommentaryStoryBuilder.TryParse(StoryJson, 30, out var story));
        Assert.Equal(3, story!.Beats.Count);
        Assert.Equal("build-up", story.Beats[1].Phase);
        Assert.False(CommentaryStoryBuilder.TryParse("[1,2]", 30, out _));
        Assert.False(CommentaryStoryBuilder.TryParse("not json", 30, out _));
        Assert.Equal("suspense", CommentaryStoryBuilder.NormalizePhase("Suspense"));
        Assert.Equal("ending", CommentaryStoryBuilder.NormalizePhase("resolution"));
    }

    [Fact]
    public void Part_notes_place_the_part_inside_the_plot_with_before_and_after()
    {
        CommentaryStoryBuilder.TryParse(StoryJson, 30, out var story);
        string notes = CommentaryStoryBuilder.Notes(story, 11, 19);
        Assert.Contains("THIS PART", notes);
        Assert.Contains("This part is the build-up", notes);
        Assert.Contains("Just before: I land and loot.", notes);
        Assert.Contains("Coming next: the climax (build toward it without saying what happens).", notes);
        Assert.DoesNotContain("win the final fight", notes);
        Assert.Contains("not as separate pictures", notes);
        Assert.Equal(string.Empty, CommentaryStoryBuilder.Notes(null, 0, 5));
    }

    [Fact]
    public void Story_prompt_asks_for_the_whole_plot_and_forbids_inventing()
    {
        string p = CommentaryStoryBuilder.BuildPrompt(CommentaryProfile.Fortnite, "duo match", 12, 90, 3);
        Assert.Contains("from the start to the end and back again", p);
        Assert.Contains("3 clips joined into one video", p);
        Assert.Contains("beginning, build-up, suspense, climax, ending", p);
        Assert.Contains("Do not invent", p);
        Assert.Contains("duo match", p);
    }

    [Fact]
    public void Merge_pieces_follow_the_clips_and_the_range()
    {
        var clips = new[]
        {
            new MergeEditorClip(0, Guid.NewGuid(), "a.mp4", 0, 10_000, 2_000_000, 12_000_000, 0, 0),
            new MergeEditorClip(1, Guid.NewGuid(), "b.mp4", 10_000, 25_000, 0, 15_000_000, 0, 0),
        };
        var pieces = GranularSpeedEditorWindow.MergePieces(clips, 0, 0, 25);
        Assert.Equal(2, pieces.Count);
        Assert.Equal(new CommentaryPiece("a.mp4", 2, 0, 10), pieces[0]);
        Assert.Equal(new CommentaryPiece("b.mp4", 0, 10, 15), pieces[1]);
        var partial = GranularSpeedEditorWindow.MergePieces(clips, 0, 5, 10);
        Assert.Equal(7, partial[0].SourceStartSec, 3);
        Assert.Equal(5, partial[1].DurationSec, 3);
    }

    [Fact]
    public async Task Whole_joined_video_gets_one_story_pass_first_then_every_part_knows_the_plot()
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "CommentaryStory");
        Directory.CreateDirectory(dir);
        string a = Path.Combine(dir, "a.mp4"), b = Path.Combine(dir, "b.mp4");
        File.WriteAllBytes(a, new byte[] { 1 });
        File.WriteAllBytes(b, new byte[] { 1 });
        var stillPaths = new ConcurrentBag<string>();
        CommentaryService.FrameSamplerForTests ??= (_, _, _, _) => Task.FromResult<IReadOnlyList<AiImageInput>>(new[]
        {
            new AiImageInput(new byte[] { 1 }, "image/jpeg", "[Timestamp: 0.00s]"),
        });
        CommentaryService.StillSamplerForTests = (path, _, _) => { stillPaths.Add(path); return Task.FromResult<byte[]?>(new byte[] { 1 }); };
        try
        {
            var provider = new StoryProvider();
            var r = new CommentaryRequest(a, 0, 30, AiVendor.Anthropic, "m", Provider: provider,
                Pieces: new[] { new CommentaryPiece(a, 0, 0, 12), new CommentaryPiece(b, 0, 12, 18) });
            var result = await CommentaryService.GenerateCommentaryWithReportAsync(r, "k");
            Assert.Equal(CommentaryStoryBuilder.StoryJsonSchema, provider.Calls[0].Schema);
            Assert.Contains(a, stillPaths);
            Assert.Contains(b, stillPaths);
            var partCalls = provider.Calls.Skip(1).ToList();
            Assert.Equal(CommentaryStoryBuilder.PlanParts(r).Count, partCalls.Count);
            Assert.All(partCalls, c => Assert.Contains("THE WHOLE VIDEO'S STORY", c.Prompt));
            Assert.Contains(result.Track.Lines!, l => l.SourceStartSec >= 12);
        }
        finally
        {
            CommentaryService.StillSamplerForTests = null;
        }
    }

    [Fact]
    public async Task Rewrites_and_test_runs_without_a_still_sampler_skip_the_story_pass()
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "CommentaryStory");
        Directory.CreateDirectory(dir);
        string a = Path.Combine(dir, "solo.mp4");
        File.WriteAllBytes(a, new byte[] { 1 });
        CommentaryService.FrameSamplerForTests ??= (_, _, _, _) => Task.FromResult<IReadOnlyList<AiImageInput>>(new[]
        {
            new AiImageInput(new byte[] { 1 }, "image/jpeg", "[Timestamp: 0.00s]"),
        });
        var provider = new StoryProvider();
        await CommentaryService.GenerateCommentaryWithReportAsync(new CommentaryRequest(a, 0, 30, AiVendor.Anthropic, "m", Provider: provider), "k");
        Assert.DoesNotContain(provider.Calls, c => c.Schema == CommentaryStoryBuilder.StoryJsonSchema);
    }

    [Fact]
    public void Merger_wipe_notice_names_the_change_and_the_undo()
    {
        Assert.Contains("order", VideoMergerWindow.CaptionWipeMessage);
        Assert.Contains("wiped", VideoMergerWindow.CaptionWipeMessage);
        Assert.Contains("Ctrl+Z", VideoMergerWindow.CaptionWipeMessage);
        string source = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "VideoMergerWindow.CaptionGuard.cs"));
        Assert.DoesNotContain("AskAsync", source);
    }

    [Fact]
    public void Story_highlights_become_key_moments_for_the_part()
    {
        Assert.True(CommentaryStoryBuilder.TryParse(StoryJson, 30, out var story));
        Assert.Equal(2, story!.KeyMoments.Count);
        string notes = CommentaryStoryBuilder.Notes(story, 10, 20);
        Assert.Contains("KEY MOMENTS IN THIS PART", notes);
        Assert.Contains("4.0 s (two players push)", notes);
        Assert.Contains("Do NOT fill quiet stretches", notes);
        Assert.Contains("NO key moment", CommentaryStoryBuilder.Notes(story, 0, 9));
        Assert.Contains("highlights", CommentaryStoryBuilder.StoryJsonSchema);
    }

    [Fact]
    public void Pacing_keeps_strong_lines_apart_and_drops_repeats()
    {
        static MomentCandidate L(int id, double s, string text, double conf = 0.7) => new(new CaptionLine(id, s, s + 1.5, text, null, conf), s, MomentKind.Unspecified);
        var lines = new[]
        {
            L(1, 0, "landing on the roof"), L(2, 2, "grabbing some loot"), L(3, 4, "enemy on the left", 0.9),
            L(4, 6.5, "enemy on the left again"), L(5, 12, "knocked him down", 0.95), L(6, 14, "reloading now"),
        };
        EditorialContext Ctx(CommentaryChattiness c) => new(new CommentaryPersonality(1, 0, 4, 1, c), true, 0, 30, 0, Kills: new[] { 12.2 });
        var kept = CommentaryEditorial.Decide(lines, Ctx(CommentaryChattiness.Normal), CommentaryChattiness.Normal).Kept;
        Assert.Contains(kept, k => k.Line.Id == 5 && k.Line.SourceStartSec == 12);
        Assert.Contains(kept, k => k.Line.Id == 3);
        Assert.DoesNotContain(kept, k => k.Line.Id == 4);
        for (int i = 1; i < kept.Count; i++) Assert.True(kept[i].Line.SourceStartSec - kept[i - 1].Line.SourceStartSec >= CommentaryPacing.MinGapSec(CommentaryChattiness.Normal) - 1e-6);
        var quiet = CommentaryEditorial.Decide(lines, Ctx(CommentaryChattiness.Quiet), CommentaryChattiness.Quiet).Kept;
        var busy = CommentaryEditorial.Decide(lines, Ctx(CommentaryChattiness.Busy), CommentaryChattiness.Busy).Kept;
        Assert.True(quiet.Count <= kept.Count && kept.Count <= busy.Count);
        Assert.True(CommentaryPacing.Similar("enemy on the left", "enemy on the left again"));
        Assert.False(CommentaryPacing.Similar("knocked him down", "storm closing fast"));
    }

    private static MomentCandidate M(int id, double ev, MomentKind kind, string text, double conf = 0.8, double dur = 2.0)
        => new(new CaptionLine(id, ev, ev + dur, text, null, conf), ev, kind);

    private static EditorialContext Walk(CommentaryPersonality? mix = null, IReadOnlyList<StoryBeat>? beats = null, IReadOnlyList<StoryHighlight>? highlights = null, double end = 60)
        => new(mix ?? CommentaryPersonality.FromPreset(CommentaryPreset.ChillFriend), false, 0, end, 0,
            Highlights: highlights, Beats: beats ?? new[] { new StoryBeat(0, end, "beginning", "walks across the field") });

    [Fact]
    public void A_climb_that_a_later_moment_explains_may_be_named_but_a_reason_the_video_never_shows_is_dropped()
    {
        var climb = new[] { M(1, 6, MomentKind.Setup, "Climbing up here for the high ground") };
        var payoff = new[] { new StoryHighlight(28, "fires down from the top", "payoff", 6) };
        var timingOnly = new[] { new StoryHighlight(28, "fires down from the top", "payoff") };
        Assert.Empty(CommentaryEditorial.Decide(climb, Walk(CommentaryPersonality.FromPreset(CommentaryPreset.Coach), highlights: timingOnly), CommentaryChattiness.Normal).Kept);
        var withPayoff = CommentaryEditorial.Decide(climb, Walk(CommentaryPersonality.FromPreset(CommentaryPreset.Coach), highlights: payoff), CommentaryChattiness.Normal);
        Assert.Equal(6, Assert.Single(withPayoff.Kept).Line.SourceStartSec, 3);
        var noPayoff = CommentaryEditorial.Decide(climb, Walk(CommentaryPersonality.FromPreset(CommentaryPreset.Coach)), CommentaryChattiness.Normal);
        Assert.Empty(noPayoff.Kept);
        Assert.Contains("never shows", Assert.Single(noPayoff.LeftOut).Reason);
    }

    [Fact]
    public void A_dull_walk_makes_one_remark_eligible_after_about_ten_seconds_and_the_next_needs_another_quiet_stretch()
    {
        var c = new[]
        {
            M(1, 6, MomentKind.Observation, "Scenic route again"),
            M(2, 14, MomentKind.Observation, "Nice weather for walking"),
            M(3, 19, MomentKind.Observation, "These boots squeak"),
            M(4, 25, MomentKind.Observation, "Clouds rolling over the hills"),
        };
        var d = CommentaryEditorial.Decide(c, Walk(), CommentaryChattiness.Busy);
        Assert.Equal(new[] { 2, 4 }, d.Kept.Select(k => k.Line.Id).ToArray());
        Assert.Contains(d.LeftOut, l => l.Line.Id == 1 && l.Reason.Contains("only 6.0 s"));
        Assert.Contains(d.LeftOut, l => l.Line.Id == 3);
    }

    [Fact]
    public void Ten_quiet_seconds_is_a_threshold_never_a_quota()
    {
        string[] words = { "alpha", "bravo", "charlie", "delta", "echo", "foxtrot", "golf", "hotel", "india", "juliet", "kilo", "lima", "mike", "november", "oscar", "papa", "quebec", "romeo", "sierra", "tango", "uniform", "victor", "whiskey", "xray", "yankee", "zulu", "anchor", "barrel", "candle" };
        var many = words.Select((w, i) => M(i + 1, 2 + 2 * i, MomentKind.Observation, w + " spotted")).ToList();
        var kept = CommentaryEditorial.Decide(many, Walk(), CommentaryChattiness.Busy).Kept;
        Assert.InRange(kept.Count, 1, 6);
        for (int i = 1; i < kept.Count; i++) Assert.True(kept[i].EventSec - kept[i - 1].EventSec >= CommentaryEditorial.QuietEligibleSec - 1e-6);
        var lone = CommentaryEditorial.Decide(new[] { M(1, 40, MomentKind.Observation, "Still walking") }, Walk(), CommentaryChattiness.Busy).Kept;
        Assert.Single(lone);
        Assert.Empty(CommentaryEditorial.Decide(Array.Empty<MomentCandidate>(), Walk(), CommentaryChattiness.Busy).Kept);
    }

    [Fact]
    public void Quiet_suspense_is_left_to_build_but_the_same_remark_in_a_calm_build_up_is_allowed()
    {
        var remark = new[] { M(1, 25, MomentKind.Observation, "Awfully quiet in here") };
        var suspense = new[] { new StoryBeat(0, 15, "build-up", "enters the house"), new StoryBeat(15, 40, "suspense", "creeps down the hall") };
        var d = CommentaryEditorial.Decide(remark, Walk(beats: suspense, end: 40), CommentaryChattiness.Normal);
        Assert.Empty(d.Kept);
        Assert.Contains("suspense", Assert.Single(d.LeftOut).Reason);
        var calm = new[] { new StoryBeat(0, 40, "build-up", "walks around the house") };
        Assert.Single(CommentaryEditorial.Decide(remark, Walk(beats: calm, end: 40), CommentaryChattiness.Normal).Kept);
        var release = CommentaryEditorial.Decide(new[]
        {
            M(1, 18, MomentKind.Danger, "Something jumped out"),
            M(2, 27, MomentKind.Breather, "Okay, breathing again"),
        }, Walk(beats: suspense, end: 40), CommentaryChattiness.Normal);
        Assert.Equal(new[] { 1, 2 }, release.Kept.Select(k => k.Line.Id).ToArray());
    }

    [Fact]
    public async Task A_dull_stretch_crossing_two_parts_counts_its_quiet_time_across_the_boundary()
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "CommentaryStory");
        Directory.CreateDirectory(dir);
        string a = Path.Combine(dir, "walk.mp4");
        File.WriteAllBytes(a, new byte[] { 1 });
        CommentaryService.FrameSamplerForTests ??= (_, _, _, _) => Task.FromResult<IReadOnlyList<AiImageInput>>(new[]
        {
            new AiImageInput(new byte[] { 1 }, "image/jpeg", "[Timestamp: 0.00s]"),
        });
        CommentaryService.ViaPlanOverride = _ => false;
        try
        {
            var provider = new PartProvider(n => n switch
            {
                1 => """[{"start":6,"end":8,"text":"Long walk to nowhere","event":6,"moment":"observation"}]""",
                2 => """[{"start":6,"end":8,"text":"Legs must be tired by now","event":6,"moment":"observation"}]""",
                _ => "[]",
            });
            var r = new CommentaryRequest(a, 0, 27, AiVendor.Anthropic, "m", Provider: provider,
                Personality: CommentaryPersonality.FromPreset(CommentaryPreset.ChillFriend));
            var parts = CommentaryStoryBuilder.PlanParts(r);
            Assert.True(parts.Count >= 2 && parts[1].Start > 6 && parts[1].Start < 15);
            var result = await CommentaryService.GenerateCommentaryWithReportAsync(r, "k");
            var line = Assert.Single(result.Track.Lines!);
            Assert.Equal("Legs must be tired by now", line.Text);
            Assert.Equal(parts[1].Start + 6, line.SourceStartSec, 3);
        }
        finally { CommentaryService.ViaPlanOverride = null; }
    }

    private const string HillUsedStory = """{"summary":"I climb the hill, then shoot down at a squad from the top.","beats":[{"start":0,"end":20,"phase":"build-up","what":"climbs the hill"},{"start":20,"end":60,"phase":"climax","what":"fight from the summit"}],"highlights":[{"t":36,"why":"shoots down at the squad from the summit","kind":"payoff","explains":6}]}""";
    private const string HillUnrelatedStory = """{"summary":"I climb the hill; later an elimination happens somewhere else.","beats":[{"start":0,"end":20,"phase":"build-up","what":"climbs the hill"},{"start":20,"end":60,"phase":"climax","what":"an elimination elsewhere"}],"highlights":[{"t":36,"why":"an elimination far away in the kill feed","kind":"payoff"}]}""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_high_ground_reason_is_kept_only_when_the_story_shows_the_summit_being_used(bool summitUsed)
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "CommentaryStory");
        Directory.CreateDirectory(dir);
        string a = Path.Combine(dir, summitUsed ? "hill_used.mp4" : "hill_unrelated.mp4");
        File.WriteAllBytes(a, new byte[] { 1 });
        CommentaryService.FrameSamplerForTests ??= (_, _, _, _) => Task.FromResult<IReadOnlyList<AiImageInput>>(new[]
        {
            new AiImageInput(new byte[] { 1 }, "image/jpeg", "[Timestamp: 0.00s]"),
        });
        byte still = (byte)(summitUsed ? 71 : 72);
        CommentaryService.StillSamplerForTests = (_, _, _) => Task.FromResult<byte[]?>(new byte[] { still, 9, 9 });
        CommentaryService.ViaPlanOverride = _ => false;
        try
        {
            var provider = new PartProvider(n => n == 1
                ? """[{"start":6,"end":8,"text":"Climbing up for the high ground","event":6,"moment":"setup"}]"""
                : "[]", summitUsed ? HillUsedStory : HillUnrelatedStory);
            var r = new CommentaryRequest(a, 0, 20, AiVendor.Anthropic, "m", Profile: CommentaryProfile.Fortnite, Provider: provider,
                Personality: CommentaryPersonality.FromPreset(CommentaryPreset.Coach), KillTimesSec: new[] { 36.0 },
                Examine: new CommentaryExamine(0, 60));
            var log = new List<string>();
            var result = await CommentaryService.GenerateCommentaryWithReportAsync(r, "k", consoleLog: log.Add);
            string part1 = provider.Prompts.First(p => p.Contains("This clip is part 1 of", StringComparison.Ordinal));
            if (summitUsed)
            {
                Assert.True(result.Track.Lines!.Count == 1, string.Join(" | ", log));
                Assert.Equal("Climbing up for the high ground", result.Track.Lines[0].Text);
                Assert.Contains("later shows being used (seconds from the start of THIS clip): 6.0 s", part1);
            }
            else
            {
                Assert.Empty(result.Track.Lines!);
                Assert.Contains("never say why a move is made", part1);
            }
        }
        finally
        {
            CommentaryService.ViaPlanOverride = null;
            CommentaryService.StillSamplerForTests = null;
        }
    }

    [Fact]
    public void A_story_link_must_point_back_in_time_and_near_the_move()
    {
        Assert.True(CommentaryStoryBuilder.TryParse("""{"summary":"s","beats":[],"highlights":[{"t":36,"why":"w","explains":40},{"t":38,"why":"v","explains":6}]}""", 60, out var story));
        Assert.Null(story!.KeyMoments[0].Explains);
        Assert.Equal(6, story.KeyMoments[1].Explains!.Value, 3);
        Assert.Contains("\"explains\"", CommentaryStoryBuilder.StoryJsonSchema);
        Assert.Contains("an unrelated event that merely comes later explains nothing", CommentaryStoryBuilder.BuildPrompt(CommentaryProfile.Fortnite, null, 10, 60, 1));
        var setup = new[] { M(1, 6, MomentKind.Setup, "Climbing up for the high ground") };
        var farLink = new[] { new StoryHighlight(36, "uses a different hill", "payoff", 20) };
        Assert.Empty(CommentaryEditorial.Decide(setup, Walk(CommentaryPersonality.FromPreset(CommentaryPreset.Coach), highlights: farLink), CommentaryChattiness.Normal).Kept);
    }

    [Fact]
    public void Story_highlights_carry_their_kind_and_part_notes_state_the_ten_second_rule()
    {
        const string json = """{"summary":"s","beats":[{"start":0,"end":30,"phase":"suspense","what":"creeps"}],"highlights":[{"t":12,"why":"slips","kind":"Mistake"}]}""";
        Assert.True(CommentaryStoryBuilder.TryParse(json, 30, out var story));
        Assert.Equal("mistake", story!.KeyMoments[0].Kind);
        Assert.Equal(MomentKind.Mistake, CommentaryEditorial.ParseKind(story.KeyMoments[0].Kind));
        Assert.Contains("\"kind\"", CommentaryStoryBuilder.StoryJsonSchema);
        string notes = CommentaryStoryBuilder.Notes(story, 0, 10);
        Assert.Contains("ten seconds", notes);
        Assert.Contains("never required", notes);
    }

    private sealed class PartProvider : IAiVisionProvider
    {
        private readonly Func<int, string> _answer;
        private readonly string? _story;
        public readonly List<string> Prompts = new();
        public PartProvider(Func<int, string> answer, string? story = null) { _answer = answer; _story = story; }
        public AiVendor Vendor => AiVendor.Anthropic;
        public string DefaultModel => "m";
        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images,
            AiVideoInput? video, string jsonSchema, AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null,
            Action<string>? userLog = null, CancellationToken ct = default)
        {
            if (jsonSchema == CommentaryStoryBuilder.StoryJsonSchema) return Task.FromResult(_story ?? "{}");
            lock (Prompts) Prompts.Add(prompt);
            var m = System.Text.RegularExpressions.Regex.Match(prompt, @"This clip is part (\d+) of");
            return Task.FromResult(_answer(m.Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 1));
        }
    }

    [Fact]
    public void A_claude_plan_sends_one_picture_per_second_in_longer_parts()
    {
        CommentaryService.ViaPlanOverride = v => v == AiVendor.Anthropic;
        try
        {
            Assert.Equal(CommentaryService.ClaudePlanPartSec, CommentaryService.PartSecFor(AiVendor.Anthropic));
            Assert.Equal(1.0, CommentaryService.StillsPerSecondFor(AiVendor.Anthropic));
            Assert.Equal(2.0, CommentaryService.StillsPerSecondFor(AiVendor.Google));
            Assert.Equal(4, CommentaryService.PlanChunksFor(AiVendor.Anthropic, 68).Count);
        }
        finally { CommentaryService.ViaPlanOverride = null; }
        string prompt = AiCommentaryPrompts.BuildPrompt(new CommentaryPersonality(2, 0, 2, 0), CommentaryProfile.Fortnite, "English", canHearAudio: false, stillsPerSecond: 1);
        Assert.Contains("still pictures, 1 per second", prompt);
        Assert.Contains("still pictures, 2 per second", AiCommentaryPrompts.BuildPrompt(new CommentaryPersonality(2, 0, 2, 0), CommentaryProfile.Fortnite, "English", canHearAudio: false));
    }

    [Fact]
    public void Voice_volume_is_saved_with_the_captions_and_goes_to_the_voice_track()
    {
        var track = new CaptionTrack(Lines: new[] { new CaptionLine(1, 0, 2, "hi") }, Voice: CaptionVoice.Male, VoiceVolume: 2.2);
        var back = CaptionTrackJson.Read(CaptionTrackJson.Write(track));
        Assert.Equal(2.2, back!.VoiceVolume, 3);
        Assert.Equal(CaptionTrack.DefaultVoiceVolume, CaptionTrackJson.Read(CaptionTrackJson.Write(track with { VoiceVolume = CaptionTrack.DefaultVoiceVolume }))!.VoiceVolume, 3);
        Assert.NotEqual(track, track with { VoiceVolume = 1.0 });
        Assert.Equal(VoiceOverLevel.MaxGain, VoiceOverLevel.Clamp(9));
        Assert.Contains("volume=2.2", VoiceOverLevel.Filter(2.2));
        Assert.Equal(220, GranularSpeedEditorWindow.VoiceVolumePercent(2.2));
    }

    private sealed class StoryProvider : IAiVisionProvider
    {
        private static readonly string[] Words = { "pushing into the tower", "healing behind cover", "third party incoming", "knocked one of them", "storm closing fast", "final circle now", "reloading quickly here", "jumping off the ridge" };
        public readonly List<(string Prompt, string Schema)> Calls = new();
        public AiVendor Vendor => AiVendor.Anthropic;
        public string DefaultModel => "m";
        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images,
            AiVideoInput? video, string jsonSchema, AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null,
            Action<string>? userLog = null, CancellationToken ct = default)
        {
            int n;
            lock (Calls) { Calls.Add((prompt, jsonSchema)); n = Calls.Count; }
            return Task.FromResult(jsonSchema == CommentaryStoryBuilder.StoryJsonSchema
                ? StoryJson
                : "[{\"start\":0.5,\"end\":2.5,\"text\":\"" + Words[n % Words.Length] + "\"}]");
        }
    }
}
