using System;
using System.Linq;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class CommentaryPersonalityTests
{
    private static string Prompt(CommentaryPersonality mix, string language = "English", System.Collections.Generic.IReadOnlyList<double>? kills = null, string? rewrite = null)
        => AiCommentaryPrompts.BuildPrompt(mix, CommentaryProfile.Fortnite, language, canHearAudio: false, killTimesInPart: kills, rewriteOf: rewrite);

    [Fact]
    public void Presets_SetTheFourSliders_AndHypeStreamerIsTheFirstStyle()
    {
        var vm = AiCommentaryOptionsViewModel.FromSettings(new AppSettings(), hasSelectedSegment: false, null, CommentaryProfile.OtherGame);
        Assert.Equal(CommentaryPreset.HypeStreamer, vm.Preset);
        Assert.Equal(CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer), vm.Personality with { Chattiness = CommentaryChattiness.Normal, AllowSwearing = false });
        Assert.False(vm.IsAdvancedOpen);
        Assert.True(vm.IsLower && vm.IsOutlineLook && vm.IsMedium && vm.IsNormalChat && !vm.AllowSwearing);

        vm.IsCoach = true;
        Assert.Equal(4, vm.Personality.Tactical);
        vm.Tactical = 1;
        Assert.Equal(CommentaryPreset.Coach, vm.Preset);
        Assert.Equal(1, vm.Personality.Tactical);
    }

    [Fact]
    public void EveryChoiceIsRemembered_ButAdvancedAlwaysOpensClosed()
    {
        var s = new AppSettings
        {
            AiCommentaryLastPreset = "RoastMe",
            AiCommentaryLastFunny = 4,
            AiCommentaryLastSarcastic = 2,
            AiCommentaryLastEnergy = 0,
            AiCommentaryLastTactical = 3,
            AiCommentaryLastPosition = "Middle",
            AiCommentaryLastLook = "Box",
            AiCommentaryLastSize = "Large",
            AiCommentaryLastChattiness = "Quiet",
            AiCommentaryLastAllowSwearing = true,
            AiCommentaryLastLanguage = "Hebrew",
            AiCommentaryLastStyle = "PopIn",
        };
        var vm = AiCommentaryOptionsViewModel.FromSettings(s, hasSelectedSegment: false, CaptionTone.Hype, CommentaryProfile.OtherGame);
        Assert.True(vm.IsRoastMe);
        Assert.Equal(new CommentaryPersonality(4, 2, 0, 3, CommentaryChattiness.Quiet, true), vm.Personality);
        Assert.True(vm.IsMiddle && vm.IsBoxLook && vm.IsLarge && vm.IsQuiet && vm.IsPlainLines);
        Assert.Equal("English", vm.Language);
        Assert.False(vm.IsAdvancedOpen);

        var r = vm.ToResult();
        Assert.Equal(CaptionPosition.Middle, r.Position);
        Assert.Equal(CaptionLook.Box, r.Look);
        Assert.Equal(CaptionSize.Large, r.Size);
        Assert.Equal(CommentaryPreset.RoastMe, r.Preset);
    }

    [Fact]
    public void TheMixReachesThePromptAsWords_NotNumbers()
    {
        string p = Prompt(new CommentaryPersonality(Funny: 3, Sarcastic: 0, Energy: 0, Tactical: 4));
        Assert.Contains("Funny (A lot)", p);
        Assert.Contains("Sarcastic (Off): none at all", p);
        Assert.Contains("Energy (Calm): very calm", p);
        Assert.Contains("Tactical (Max)", p);
        Assert.DoesNotContain("technical", p, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Tactical01_EveryReasonMustBeSeen_AndHighTacticalAllowsLongerLines()
    {
        string tactical = Prompt(new CommentaryPersonality(0, 0, 2, 4));
        Assert.Contains("NEVER invent thoughts, hopes, plans or feelings", tactical);
        Assert.Contains("at most 12 words", tactical);
        Assert.Contains("at least 2.0 seconds", tactical);

        string none = Prompt(new CommentaryPersonality(2, 0, 2, 0));
        Assert.DoesNotContain("NEVER invent thoughts", none);
        Assert.Contains("at most 8 words", none);
    }

    [Fact]
    public void Tactical03_KillMarksAreFacts_ForTheirPartOnly()
    {
        Assert.Null(CommentaryService.KillTimesForPart(null, 0, 8));
        Assert.Equal([1.5, 6.0], CommentaryService.KillTimesForPart([11.5, 16.0, 30.0], 10, 18));
        Assert.Empty(CommentaryService.KillTimesForPart([30.0], 10, 18)!);

        string withKills = Prompt(CommentaryPersonality.FromPreset(CommentaryPreset.Coach), kills: [1.5, 6.0]);
        Assert.Contains("1.5s, 6.0s", withKills);
        Assert.Contains("Do not claim any other elimination", withKills);
        Assert.Contains("found NO eliminations", Prompt(CommentaryPersonality.FromPreset(CommentaryPreset.Coach), kills: []));
        Assert.DoesNotContain("Kill tracker", Prompt(CommentaryPersonality.FromPreset(CommentaryPreset.Coach)));
    }

    [Fact]
    public void Swearing_IsOffByDefault_ChattinessAndRewriteAndHebrewReachThePrompt()
    {
        Assert.Contains("no swearing", Prompt(CommentaryPersonality.FromPreset(CommentaryPreset.RoastMe)));
        Assert.Contains("Casual swearing is allowed", Prompt(CommentaryPersonality.FromPreset(CommentaryPreset.RoastMe) with { AllowSwearing = true }));
        Assert.Contains("Write FEW lines", Prompt(new CommentaryPersonality(1, 1, 1, 1, CommentaryChattiness.Quiet)));
        Assert.Contains("Talk often", Prompt(new CommentaryPersonality(1, 1, 1, 1, CommentaryChattiness.Busy)));
        Assert.Contains("replace: \"old line\"", Prompt(new CommentaryPersonality(1, 1, 1, 1), rewrite: "old line"));
        Assert.Contains("Hebrew letters", Prompt(new CommentaryPersonality(1, 1, 1, 1), language: "Hebrew"));
    }

    [Fact]
    public void OldToneCallersStillWork_AndTheTrackKeepsADominantTone()
    {
        Assert.Contains("Energy (Max hype)", AiCommentaryPrompts.BuildPrompt(CaptionTone.Hype, CommentaryProfile.OtherGame, "English"));
        Assert.Equal(CaptionTone.Tactical, CommentaryPersonality.FromPreset(CommentaryPreset.Coach).DominantTone);
        Assert.Equal(CaptionTone.Funny, CommentaryPersonality.FromPreset(CommentaryPreset.RoastMe).DominantTone);
        Assert.Equal(CaptionTone.Hype, CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer).DominantTone);
        Assert.Equal(CaptionTone.Chill, CommentaryPersonality.FromPreset(CommentaryPreset.ChillFriend).DominantTone);
        Assert.Equal(CaptionTone.Chill, new CommentaryPersonality(0, 0, 0, 0).DominantTone);
    }

    private static MomentCandidate Moment(int id, double ev, MomentKind kind, string text, double conf = 0.8)
        => new(new CaptionLine(id, ev, ev + 2, text, null, conf), ev, kind);

    private static readonly MomentCandidate[] Crowded =
    {
        Moment(1, 30, MomentKind.Escape, "Slid out of that just in time"),
        Moment(2, 31, MomentKind.Payoff, "Taking the left side paid off"),
        Moment(3, 32, MomentKind.Breather, "Deep breath behind the rock"),
        Moment(4, 33, MomentKind.Mistake, "Emptied a whole clip into the wall"),
        Moment(5, 50, MomentKind.Surprise, "Did not see that coming at all"),
    };

    private static EditorialContext Sequence(CommentaryPersonality mix)
        => new(mix, false, 0, 60, 0, Highlights: new[] { new StoryHighlight(50, "third team appears", "surprise") });

    [Theory]
    [InlineData(CommentaryPreset.HypeStreamer, MomentKind.Escape)]
    [InlineData(CommentaryPreset.Coach, MomentKind.Payoff)]
    [InlineData(CommentaryPreset.ChillFriend, MomentKind.Breather)]
    [InlineData(CommentaryPreset.RoastMe, MomentKind.Mistake)]
    public void EachStyle_PicksItsOwnMomentFromTheSameCrowdedStretch_AndAllShareTheOutstandingOne(CommentaryPreset preset, MomentKind expected)
    {
        var mix = CommentaryPersonality.FromPreset(preset);
        var ranked = CommentaryEditorial.Rank(Crowded, Sequence(mix));
        Assert.Equal(MomentKind.Surprise, ranked[0].Kind);
        Assert.Equal(expected, ranked.First(r => r.Kind != MomentKind.Surprise).Kind);
        var kept = CommentaryEditorial.Decide(Crowded, Sequence(mix), CommentaryChattiness.Normal).Kept;
        Assert.Equal(new[] { expected, MomentKind.Surprise }, kept.Select(k => k.Kind).ToArray());
    }

    [Fact]
    public void ChangingStyleAlone_NeverRaisesHowOftenLinesAppear()
    {
        var counts = Enum.GetValues<CommentaryPreset>()
            .Select(p => CommentaryEditorial.Decide(Crowded, Sequence(CommentaryPersonality.FromPreset(p)), CommentaryChattiness.Normal).Kept.Count)
            .Distinct().ToList();
        Assert.Single(counts);
        var vm = AiCommentaryOptionsViewModel.FromSettings(new AppSettings(), hasSelectedSegment: false, null, CommentaryProfile.OtherGame);
        vm.IsQuiet = true;
        foreach (CommentaryPreset p in Enum.GetValues<CommentaryPreset>())
        {
            vm.ApplyPreset(p);
            Assert.Equal(CommentaryChattiness.Quiet, vm.Personality.Chattiness);
        }
        Assert.Equal(CommentaryChattiness.Normal, CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer).Chattiness);
        Assert.Equal(CommentaryChattiness.Normal, CommentaryPersonality.FromPreset(CommentaryPreset.RoastMe).Chattiness);
    }

    [Fact]
    public void ACustomSliderMix_IsHonouredInTheChoice_NotSnappedToTheNearestStyle()
    {
        var coach = CommentaryPersonality.FromPreset(CommentaryPreset.Coach);
        var calmCoach = coach with { Energy = 0, Tactical = 3 };
        var keptCoach = CommentaryEditorial.Decide(Crowded, Sequence(coach), CommentaryChattiness.Normal).Kept;
        var keptCalm = CommentaryEditorial.Decide(Crowded, Sequence(calmCoach), CommentaryChattiness.Normal).Kept;
        Assert.Contains(keptCoach, k => k.Kind == MomentKind.Payoff);
        Assert.Contains(keptCalm, k => k.Kind == MomentKind.Breather);
        Assert.Equal(keptCoach.Count, keptCalm.Count);
        Assert.Contains(MomentKind.Decision, CommentaryEditorial.Focus(calmCoach));
        Assert.Contains(MomentKind.Breather, CommentaryEditorial.Focus(calmCoach));
    }

    [Fact]
    public void EverydayVideos_GetTheSameEditorialRules_InWitnessWords()
    {
        foreach (CommentaryPreset p in Enum.GetValues<CommentaryPreset>())
        {
            string focus = CommentaryEditorial.DescribeFocus(CommentaryPersonality.FromPreset(p), CommentaryProfile.Everyday);
            Assert.False(string.IsNullOrEmpty(focus));
            Assert.DoesNotContain("player", focus, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("game", focus, StringComparison.OrdinalIgnoreCase);
        }
        string prompt = AiCommentaryPrompts.BuildPrompt(CommentaryPersonality.FromPreset(CommentaryPreset.ChillFriend), CommentaryProfile.Everyday, "English", canHearAudio: true);
        Assert.Contains("why someone is going somewhere", prompt);
        Assert.Contains("\"sounds\"", prompt);
        var everyday = new EditorialContext(CommentaryPersonality.FromPreset(CommentaryPreset.ChillFriend), false, 0, 30, 0,
            Beats: new[] { new StoryBeat(0, 30, "beginning", "a family walks to the park") },
            Sound: new SoundEvidence(new[] { new TimeSpanSec(11, 14) }, SoundEvidenceSource.Heard));
        var d = CommentaryEditorial.Decide(new[]
        {
            Moment(1, 5, MomentKind.Detail, "Someone stops to tie a shoe"),
            Moment(2, 12, MomentKind.Detail, "The dog is pulling ahead"),
        }, everyday, CommentaryChattiness.Normal);
        var kept = Assert.Single(d.Kept);
        Assert.Equal(2, kept.Line.Id);
        Assert.True(kept.Line.SourceStartSec >= 14 + CommentaryEditorial.SoundPadSec - 1e-6);
    }

    [Fact]
    public void Rewrite_TheCaptionCueHasARightClickMenu()
    {
        string lane = System.IO.File.ReadAllText(RepoRoot.SourcePath("src", "FreeVideoStudio.App", "GranularSpeedEditorWindow.CaptionsLane.cs"));
        Assert.Contains("centerBody.ContextMenu = BuildCaptionContextMenu", lane);
        Assert.Contains("Rewrite this line", lane);
        Assert.Contains("RewriteOf: oldText", lane);
    }
}
