using System.Collections.Generic;
using System.Linq;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiVoiceSwitchTests
{
    private static AiCommentaryOptionsViewModel Vm(bool offered, string lastVoice = "")
        => AiCommentaryOptionsViewModel.FromSettings(new AppSettings { AiCommentaryLastVoice = lastVoice }, false, null, CommentaryProfile.OtherGame, offered);

    [Fact]
    public void NotOffered_TheSwitchIsHidden_AndTheResultIsCaptionsOnly()
    {
        var vm = Vm(offered: false, lastVoice: "Male");
        Assert.False(vm.CanSpeak);
        Assert.Equal(CaptionVoice.Off, vm.ToResult().Voice);
        Assert.Equal("Generate written AI commentary captions (no voice is created)", vm.GenerateTip);
    }

    [Fact]
    public void Offered_OffByDefault_FemaleFirst_AndRemembered()
    {
        var vm = Vm(offered: true);
        Assert.True(vm.CanSpeak);
        Assert.False(vm.Speak);
        Assert.True(vm.IsFemaleVoice);
        Assert.Equal(CaptionVoice.Off, vm.ToResult().Voice);

        vm.Speak = true;
        vm.IsMaleVoice = true;
        var r = vm.ToResult();
        Assert.Equal(CaptionVoice.Male, r.Voice);
        Assert.Equal(CaptionVoice.Male, r.SpeakChoice);
        Assert.Contains("male", vm.GenerateTip);

        var again = Vm(offered: true, lastVoice: r.SpeakChoice.ToString());
        Assert.True(again.Speak);
        Assert.True(again.IsMaleVoice);
    }

    [Theory]
    [InlineData("Hebrew")]
    [InlineData("Spanish")]
    [InlineData("Japanese")]
    public void CaptionsAreEnglishOnly_OldLanguageChoicesComeBackAsEnglish(string language)
    {
        Assert.Equal(["English"], AiCommentaryOptionsViewModel.Languages);
        var vm = AiCommentaryOptionsViewModel.FromSettings(new AppSettings { AiCommentaryLastLanguage = language, AiCommentaryLastVoice = "Female" },
            false, null, CommentaryProfile.OtherGame, voiceOffered: true);
        Assert.Equal("English", vm.Language);
        vm.Language = language;
        Assert.Equal("English", vm.Language);
        Assert.True(vm.CanSpeak);
        Assert.Equal("English", vm.ToResult().Language);
        Assert.Equal(CaptionVoice.Female, vm.ToResult().Voice);
    }

    [Fact]
    public void Shortener_PromptNamesEveryLineAndLimit_AndKeepsOnlyShortEnoughAnswers()
    {
        var asked = new List<LineToShorten> { new(3, "Two of them on the ridge, rotating left right now guys", 5), new(7, "Storm is closing in fast", 3) };
        string prompt = VoiceLineShortener.BuildPrompt("English", asked);
        Assert.Contains("id 3, at most 5 words", prompt);
        Assert.Contains("id 7, at most 3 words", prompt);
        var parsed = VoiceLineShortener.Parse("{\"lines\":[{\"id\":3,\"text\":\"Two on the ridge, rotating\"},{\"id\":7,\"text\":\"The storm is really closing in on me\"},{\"id\":99,\"text\":\"x\"}]}", asked);
        Assert.Equal("Two on the ridge, rotating", Assert.Single(parsed).Value);
        Assert.Empty(VoiceLineShortener.Parse("not json", asked));
    }

    [Fact]
    public void Shortener_ApplyKeepsTimesAndVoice_AndRespreadsWords()
    {
        var track = new CaptionTrack(Voice: CaptionVoice.Female, Lines: [new CaptionLine(1, 2, 4, "a much too long line here", Pronunciations: [new("Zyra", "zˈIɹə")])]);
        var applied = VoiceLineShortener.Apply(track, new Dictionary<int, string> { [1] = "short line" });
        var line = Assert.Single(applied.Lines!);
        Assert.Equal("short line", line.Text);
        Assert.Equal((2.0, 4.0), (line.SourceStartSec, line.SourceEndSec));
        Assert.Equal(2, line.Words!.Count);
        Assert.Null(line.Pronunciations);
        Assert.Equal(CaptionVoice.Female, applied.Voice);
    }

    [Fact]
    public void Shortener_LimitFollowsTheSpokenPace()
    {
        Assert.Equal(5, VoiceLineShortener.MaxWordsFor(2.0));
        Assert.Equal(VoiceLineShortener.MinWords, VoiceLineShortener.MaxWordsFor(0.2));
    }

    [Fact]
    public void Shortener_PicksOnlyLinesFlaggedTooLong()
    {
        var track = new CaptionTrack(Voice: CaptionVoice.Female, Lines: [new CaptionLine(1, 1, 2, "one two three four five six seven"), new CaptionLine(2, 5, 7, "fine")]);
        var timeline = OutputTimeline.Create(10_000, null);
        var build = new NarrationBuild(null, [new NarrationLineResult(1, 1, 1, 1.12f, true, true, null), new NarrationLineResult(2, 5, 1, 1f, false, false, null)], 0);
        var pick = Assert.Single(VoiceLineShortener.Pick(track, build, timeline));
        Assert.Equal(1, pick.Id);
        Assert.InRange(pick.MaxWords, VoiceLineShortener.MinWords, 6);
    }
}
