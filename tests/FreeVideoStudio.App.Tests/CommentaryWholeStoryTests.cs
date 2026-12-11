using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Project;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class CommentaryWholeStoryTests
{
    private const string StoryJson = """
{"summary":"I take a hit and my shield breaks, I heal behind a rock, then I win the fight.",
 "events":[{"t":30,"what":"takes a hit and the shield breaks"},{"t":44,"what":"heals behind a rock"},{"t":55,"what":"wins the fight"}],
 "beats":[{"start":0,"end":35,"phase":"build-up","what":"I rotate and take a hit."},{"start":35,"end":50,"phase":"suspense","what":"I hide and heal."},{"start":50,"end":60,"phase":"climax","what":"I win the final fight."}],
 "highlights":[{"t":30,"why":"shield breaks"},{"t":44,"why":"heal"}]}
""";

    private sealed record Call(string Prompt, string Schema, IReadOnlyList<string> Labels);

    private sealed class RecordingProvider : IAiVisionProvider
    {
        public readonly List<Call> Calls = new();
        public bool StoryFails;
        public AiVendor Vendor => AiVendor.Anthropic;
        public string DefaultModel => "m";
        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images,
            AiVideoInput? video, string jsonSchema, AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null,
            Action<string>? userLog = null, CancellationToken ct = default)
        {
            lock (Calls) Calls.Add(new Call(prompt, jsonSchema, images.Select(i => i.Label ?? "").ToList()));
            if (jsonSchema == CommentaryStoryBuilder.StoryJsonSchema)
                return StoryFails
                    ? throw new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.Overloaded, "busy")
                    : Task.FromResult(StoryJson);
            return Task.FromResult("[{\"start\":-3,\"end\":30,\"event\":0,\"moment\":\"decision\",\"text\":\"line " + Guid.NewGuid().ToString("N")[..6] + "\"}]");
        }
        public Call Story => Calls.Single(c => c.Schema == CommentaryStoryBuilder.StoryJsonSchema);
        public IReadOnlyList<Call> Parts => Calls.Where(c => c.Schema != CommentaryStoryBuilder.StoryJsonSchema).ToList();
    }

    private static string Video(string name)
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "CommentaryWholeStory");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, new byte[] { 1 });
        return path;
    }

    private static async Task<(CommentaryResult Result, RecordingProvider Provider, List<(string Path, double Sec)> Stills)> RunAsync(
        CommentaryRequest request, bool storyFails = false)
    {
        CommentaryService.FrameSamplerForTests ??= (_, _, _, _) => Task.FromResult<IReadOnlyList<AiImageInput>>(new[]
        {
            new AiImageInput(new byte[] { 1 }, "image/jpeg", "[Timestamp: 0.00s]"),
        });
        var stills = new ConcurrentBag<(string, double)>();
        byte salt = (byte)Random.Shared.Next(1, 250);
        CommentaryService.StillSamplerForTests = (path, sec, _) =>
        {
            stills.Add((path, sec));
            return Task.FromResult<byte[]?>(new byte[] { salt, (byte)(sec * 4), (byte)path.Length });
        };
        try
        {
            var provider = new RecordingProvider { StoryFails = storyFails };
            var result = await CommentaryService.GenerateCommentaryWithReportAsync(request with { Provider = provider }, "k");
            return (result, provider, stills.OrderBy(s => s.Item2).ToList());
        }
        finally
        {
            CommentaryService.StillSamplerForTests = null;
        }
    }

    private static double LabelSec(string label)
        => double.Parse(label.Replace("[t=", "").Replace("s]", ""), CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(null)]
    [InlineData("Optional local inspection time: 4 s in the whole video. Verify independently and look for other events.")]
    public async Task Selection_after_a_damage_event_sees_the_earlier_hit_but_writes_only_inside_the_selection(string? inspectionHint)
    {
        string v = Video("single.mp4");
        var request = new CommentaryRequest(v, 40, 10, AiVendor.Anthropic, "m", Profile: CommentaryProfile.Fortnite,
            Examine: new CommentaryExamine(0, 60), CustomNotes: inspectionHint);
        var (result, provider, stills) = await RunAsync(request);

        var story = provider.Story;
        Assert.Contains(story.Labels, l => LabelSec(l) < 35);
        Assert.Contains(story.Labels, l => LabelSec(l) > 55);
        Assert.True(story.Labels.Count(l => LabelSec(l) is >= 32 and <= 58) >= 16, "dense pictures around the selection");
        Assert.Contains("ONLY for 40.0 s to 50.0 s", story.Prompt);
        Assert.Contains(stills, s => s.Sec < 35);

        var part = Assert.Single(provider.Parts);
        Assert.Contains("Already seen by the viewer", part.Prompt);
        Assert.Contains("takes a hit and the shield breaks", part.Prompt);
        Assert.Contains("heals behind a rock", part.Prompt);
        Assert.DoesNotContain("wins the fight", part.Prompt);
        Assert.DoesNotContain("win the final fight", part.Prompt);
        Assert.DoesNotContain("win the fight", part.Prompt);

        var lines = result.Track.Lines!;
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.True(l.SourceStartSec >= 40 - 1e-6 && l.SourceEndSec <= 50 + 1e-6, $"{l.SourceStartSec}-{l.SourceEndSec}"));
        Assert.Equal(CommentaryProfile.Fortnite, result.Track.Profile);
        Assert.Null(result.ContextNote);

        var existing = new CaptionTrack(Lines: new[]
        {
            new CaptionLine(1, 10, 12, "early"),
            new CaptionLine(2, 38, 41, "touches the start"),
            new CaptionLine(3, 49, 53, "touches the end"),
            new CaptionLine(4, 55, 57, "late"),
        });
        var merged = CommentaryService.MergeSegment(existing, result.Track, 40, 50);
        Assert.Contains(merged.Lines!, l => l.Text == "early" && l.SourceStartSec == 10 && l.SourceEndSec == 12);
        Assert.Contains(merged.Lines!, l => l.Text == "late" && l.SourceStartSec == 55);
        Assert.Contains(merged.Lines!, l => l.Text == "touches the start" && l.SourceEndSec == 40);
        Assert.Contains(merged.Lines!, l => l.Text == "touches the end" && l.SourceStartSec == 50);
        Assert.All(merged.Lines!.Where(l => l.Text.StartsWith("line ", StringComparison.Ordinal)),
            l => Assert.True(l.SourceStartSec >= 40 && l.SourceEndSec <= 50));
    }

    private static readonly MergeEditorClip[] Clips =
    {
        new(0, Guid.NewGuid(), "a", 0, 20_000, 0, 20_000_000, 0, 0),
        new(1, Guid.NewGuid(), "b", 20_000, 40_000, 100_000_000, 120_000_000, 0, 0),
    };

    private static MergeEditorClip[] ClipsAt(string a, string b) => Clips.Select((c, i) => c with { Path = i == 0 ? a : b }).ToArray();

    [Fact]
    public async Task Merged_selection_past_a_clip_boundary_sees_the_earlier_clip_and_writes_only_in_its_block()
    {
        string a = Video("merge_a.mp4"), b = Video("merge_b.mp4");
        var clips = ClipsAt(a, b);
        var pieces = GranularSpeedEditorWindow.MergePieces(clips, 0, 22, 8);
        var request = new CommentaryRequest(b, 22, 8, AiVendor.Anthropic, "m", Pieces: pieces,
            Examine: GranularSpeedEditorWindow.WholeEditExamine(0, 40, clips, 0));
        var (result, provider, stills) = await RunAsync(request);
        Assert.Contains(stills, s => s.Path == a && s.Sec < 20);
        Assert.Contains(stills, s => s.Path == b && s.Sec >= 100);
        Assert.Contains("2 clips joined", provider.Story.Prompt);
        Assert.All(result.Track.Lines!, l => Assert.True(l.SourceStartSec >= 22 && l.SourceEndSec <= 30));

        double shift = 102 - 22;
        var local = new CommentaryRequest(b, 102, 8, AiVendor.Anthropic, "m", TimelineOffsetSec: shift,
            Examine: GranularSpeedEditorWindow.WholeEditExamine(0, 40, clips, shift));
        var (localResult, _, localStills) = await RunAsync(local);
        Assert.Contains(localStills, s => s.Path == a && s.Sec is >= 0 and < 20);
        Assert.DoesNotContain(localStills, s => s.Path == a && s.Sec >= 20);
        Assert.Contains(localStills, s => s.Path == b && s.Sec is >= 100 and < 120);
        Assert.All(localResult.Track.Lines!, l => Assert.True(l.SourceStartSec >= 102 && l.SourceEndSec <= 110));
    }

    [Fact]
    public async Task Cut_footage_never_reaches_the_story_and_a_speed_change_reaches_the_writer()
    {
        string v = Video("cutspeed.mp4");
        var timeline = OutputTimeline.Create(60_000, new[] { new SpeedSegment(42_000, 46_000, 2.0) }, 1.0, 0, null,
            new[] { new OutputTimeline.Cut(10, 20) });
        var request = new CommentaryRequest(v, 40, 10, AiVendor.Anthropic, "m", Timeline: timeline, TimelineOffsetSec: 0,
            Examine: new CommentaryExamine(0, 60));
        var (_, provider, stills) = await RunAsync(request);
        Assert.DoesNotContain(stills, s => s.Sec > 10.01 && s.Sec < 19.99);
        Assert.DoesNotContain(provider.Story.Labels, l => LabelSec(l) is > 10.01 and < 19.99);
        Assert.Contains("Footage the editor removed is not shown", provider.Story.Prompt);
        Assert.Contains("plays at 2x", Assert.Single(provider.Parts).Prompt);
    }

    [Fact]
    public async Task Single_line_rewrite_looks_at_the_whole_video_and_returns_a_line_inside_its_slot()
    {
        string v = Video("rewrite.mp4");
        var request = new CommentaryRequest(v, 44, 2, AiVendor.Anthropic, "m", RewriteOf: "old words",
            Examine: new CommentaryExamine(0, 60));
        Assert.True(CommentaryService.WillBuildStory(request));
        var (result, provider, _) = await RunAsync(request);
        Assert.Contains(provider.Story.Labels, l => LabelSec(l) < 35);
        var part = Assert.Single(provider.Parts);
        Assert.Contains("REWRITE", part.Prompt);
        Assert.Contains("takes a hit and the shield breaks", part.Prompt);
        var line = Assert.Single(result.Track.Lines!);
        Assert.True(line.SourceStartSec >= 44 && line.SourceEndSec <= 46);
        Assert.False(CommentaryService.WillBuildStory(request with { Examine = null }));
    }

    [Theory]
    [InlineData(CommentaryProfile.Fortnite)]
    [InlineData(CommentaryProfile.OtherGame)]
    [InlineData(CommentaryProfile.Everyday)]
    public async Task Each_profile_reaches_the_story_and_the_writer(CommentaryProfile profile)
    {
        string v = Video($"profile_{profile}.mp4");
        var request = new CommentaryRequest(v, 40, 10, AiVendor.Anthropic, "m", Profile: profile, ForVoice: true,
            Personality: new CommentaryPersonality(3, 3, 3, 3), KillTimesSec: new[] { 45.0 }, Examine: new CommentaryExamine(0, 60));
        var (result, provider, _) = await RunAsync(request);
        string story = provider.Story.Prompt, part = Assert.Single(provider.Parts).Prompt;
        string shorten = VoiceLineShortener.BuildPrompt("English", new[] { new LineToShorten(1, "a b c d e f", 3) }, profile);
        Assert.Equal(profile, result.Track.Profile);
        foreach (string p in new[] { story, part, shorten })
        {
            if (profile == CommentaryProfile.Fortnite) continue;
            Assert.DoesNotContain("Fortnite", p);
            Assert.DoesNotContain("Victory Royale", p);
            Assert.DoesNotContain("storm", p, StringComparison.OrdinalIgnoreCase);
        }
        if (profile == CommentaryProfile.Fortnite)
        {
            Assert.Contains("Fortnite", story);
            Assert.Contains("Fortnite", part);
            Assert.Contains("Fortnite", shorten);
        }
        if (profile == CommentaryProfile.Everyday)
            foreach (string p in new[] { story, part, shorten })
            {
                Assert.DoesNotContain("gamer", p, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("gameplay", p, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("kill", p, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("enemy", p, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("the player", p, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("NOT a video game", p.Contains("NOT a video game") ? p : story);
            }
        if (profile == CommentaryProfile.Everyday) Assert.Contains("witness", part);
        if (profile != CommentaryProfile.Everyday) Assert.Contains("eliminations by YOU", part);
    }

    [Fact]
    public async Task Overview_failure_still_writes_and_says_the_context_is_reduced()
    {
        string v = Video("overviewfail.mp4");
        var (result, provider, _) = await RunAsync(new CommentaryRequest(v, 40, 10, AiVendor.Anthropic, "m",
            Examine: new CommentaryExamine(0, 60)), storyFails: true);
        Assert.Equal(CommentaryService.ReducedContextNote(true), result.ContextNote);
        Assert.Contains("only know about the part you selected", result.ContextNote);
        Assert.NotEmpty(result.Track.Lines!);
        Assert.DoesNotContain("THE WHOLE VIDEO'S STORY", Assert.Single(provider.Parts).Prompt);
    }

    [Fact]
    public void Estimate_and_approval_text_count_what_is_examined()
    {
        var selection = new CommentaryRequest("v.mp4", 40, 10, AiVendor.Anthropic, "m", Examine: new CommentaryExamine(0, 60));
        int stills = CommentaryService.StoryStillCount(selection);
        Assert.True(stills > CommentaryStoryBuilder.MaxStills, $"{stills}");
        Assert.Equal(stills, CommentaryStoryBuilder.StoryStillTimes(selection).Count);
        Assert.Equal(0, CommentaryService.StoryStillCount(selection with { Examine = null }));
        var withStory = AiCostEstimator.EstimateCommentary(AiVendor.Anthropic, "m", 10, storyStills: stills);
        var without = AiCostEstimator.EstimateCommentary(AiVendor.Anthropic, "m", 10);
        Assert.True(withStory.EstimatedInputTokens > without.EstimatedInputTokens);
        var rewriteWith = AiCostEstimator.EstimateCommentary(AiVendor.Anthropic, "m", 2, isRewrite: true, storyStills: stills);
        Assert.True(rewriteWith.EstimatedInputTokens > AiCostEstimator.EstimateCommentary(AiVendor.Anthropic, "m", 2, isRewrite: true).EstimatedInputTokens);
        string line = GranularSpeedEditorWindow.ExamineLine(stills, 60, 10, true, 1);
        Assert.Contains("whole edited video", line);
        Assert.Contains("only for the 10 s you chose", line);
        Assert.Contains("3 clips joined", GranularSpeedEditorWindow.ExamineLine(stills, 60, 10, true, 3));
    }

    [Fact]
    public void Two_projects_keep_their_own_profile_and_older_ones_fall_back()
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "CommentaryProfileProjects");
        Directory.CreateDirectory(dir);
        string video = Video("proj.mp4");
        ProjectDocument Doc(CommentaryProfile? p) => new()
        {
            Source = SourceClip.Probe(video, 20_000, 1920, 1080, 60),
            Title = "p",
            Captions = new CaptionTrack(Lines: new[] { new CaptionLine(1, 1, 2, "hi") }, Profile: p),
        };
        string fortnite = Path.Combine(dir, "fortnite.fvsproj"), everyday = Path.Combine(dir, "everyday.fvsproj"), older = Path.Combine(dir, "older.fvsproj");
        Assert.True(ProjectStore.Save(Doc(CommentaryProfile.Fortnite), fortnite).Success);
        Assert.True(ProjectStore.Save(Doc(CommentaryProfile.Everyday), everyday).Success);
        Assert.True(ProjectStore.Save(Doc(null), older).Success);
        var f = ProjectStore.Load(fortnite, out _, out _)!.Captions;
        var e = ProjectStore.Load(everyday, out _, out _)!.Captions;
        var o = ProjectStore.Load(older, out _, out _)!.Captions;
        Assert.Equal(CommentaryProfile.Fortnite, f!.Profile);
        Assert.Equal(CommentaryProfile.Everyday, e!.Profile);
        Assert.Null(o!.Profile);
        Assert.DoesNotContain("\"profile\"", File.ReadAllText(older));

        Assert.Equal(CommentaryProfile.Fortnite, CommentaryProfiles.InitialFor(f, "Everyday"));
        Assert.Equal(CommentaryProfile.Everyday, CommentaryProfiles.InitialFor(e, "Fortnite"));
        Assert.Equal(CommentaryProfile.Fortnite, CommentaryProfiles.InitialFor(o, "Fortnite"));
        Assert.Equal(CommentaryProfile.OtherGame, CommentaryProfiles.InitialFor(o, ""));
        Assert.Equal(CommentaryProfile.OtherGame, CommentaryProfiles.InitialFor(null, "nonsense"));

        var edl = new MergeEdl { Captions = Doc(CommentaryProfile.Everyday).Captions };
        Assert.Equal(CommentaryProfile.Everyday, MergeEdl.FromJson(edl.ToJson())!.Captions!.Profile);
        Assert.Equal(CommentaryProfile.Fortnite, CaptionTrackJson.Read(CaptionTrackJson.Write(f))!.Profile);
    }

    [Fact]
    public void Profile_is_independent_of_Smart_Zoom_and_HUD()
    {
        var settings = new AppSettings { AiTrackingGameProfile = AiGameProfile.Fortnite, AiCommentaryLastProfile = "Everyday" };
        var vm = AiCommentaryOptionsViewModel.FromSettings(settings, false, null, CommentaryProfiles.InitialFor(null, settings.AiCommentaryLastProfile));
        Assert.True(vm.IsEveryday);
        vm.IsOtherGame = true;
        Assert.Equal(CommentaryProfile.OtherGame, vm.ToResult().Profile);
        string vmSrc = File.ReadAllText(RepoRoot.SourcePath("src", "FreeVideoStudio.App", "ViewModels", "AiCommentaryOptionsViewModel.cs"));
        Assert.DoesNotContain("AiTrackingGameProfile", vmSrc);
        Assert.Contains("s.AiCommentaryLastProfile = r.Profile.ToString();", vmSrc);
        foreach (string f in new[] { "GranularSpeedEditorWindow.AiCommentary.cs", "GranularSpeedEditorWindow.CaptionsLane.cs" })
            Assert.DoesNotContain("AiTrackingGameProfile", File.ReadAllText(RepoRoot.SourcePath("src", "FreeVideoStudio.App", f)));
        foreach (string f in new[] { Path.Combine("Infrastructure", "MaskOverlayManager.cs"), Path.Combine("ViewModels", "SettingsViewModel.cs"), "GranularSpeedEditorWindow.AiZoom.cs" })
            Assert.DoesNotContain("AiCommentaryLastProfile", File.ReadAllText(RepoRoot.SourcePath("src", "FreeVideoStudio.App", f)));
    }
}
