using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiVoicePrepTests
{
    private const string CaptionSchemaSha256 = "36B47459DD71E47B913958A7BFD6F95DC0C77E0C8BFB389165B302BB11E68C7A";

    private static string Sha(string s) => System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    [Fact]
    public void CaptionsOnly_SchemaIsUnchanged_AndCarriesNoVoiceFields()
    {
        Assert.Equal(CaptionSchemaSha256, Sha(AiCommentaryPrompts.CommentaryJsonSchema));
        Assert.DoesNotContain("pron", AiCommentaryPrompts.CommentaryJsonSchema);
        Assert.Same(AiCommentaryPrompts.CommentaryJsonSchema, AiCommentaryPrompts.SchemaFor(false));
        Assert.Same(AiCommentaryPrompts.CommentaryJsonSchema, AiCommentaryPrompts.SchemaFor(false, hearsSound: false));
        Assert.DoesNotContain("pron", AiCommentaryPrompts.SchemaFor(false, hearsSound: true));
        Assert.Contains("\"sounds\"", AiCommentaryPrompts.SchemaFor(false, hearsSound: true));
        using var _ = JsonDocument.Parse(AiCommentaryPrompts.SchemaFor(true, hearsSound: true));
        Assert.False(new CommentaryRequest("v.mp4", 0, 10, AiVendor.Google, null).ForVoice);
    }

    public static IEnumerable<object[]> PromptCases()
    {
        yield return new object[] { new CommentaryPersonality(2, 0, 2, 0), CommentaryProfile.Fortnite, "English", true };
        yield return new object[] { new CommentaryPersonality(0, 0, 2, 4), CommentaryProfile.OtherGame, "English", false };
        yield return new object[] { new CommentaryPersonality(3, 4, 2, 0), CommentaryProfile.OtherGame, "Hebrew", true };
    }

    [Theory]
    [MemberData(nameof(PromptCases))]
    public void CaptionsOnly_PromptIsByteIdenticalWithVoiceOff(CommentaryPersonality mix, CommentaryProfile profile, string language, bool hears)
    {
        string before = AiCommentaryPrompts.BuildPrompt(mix, profile, language, "notes", "slow 0.5x", hears, new[] { 1.5 }, null, "story");
        string off = AiCommentaryPrompts.BuildPrompt(mix, profile, language, "notes", "slow 0.5x", hears, new[] { 1.5 }, null, "story", forVoice: false);
        Assert.Equal(before, off);
        Assert.DoesNotContain("Spoken voice", off);
        Assert.DoesNotContain("\"pron\"", off);
    }

    [Fact]
    public void VoiceOn_AddsOnlyTheVoiceRulesAfterTheCaptionPrompt()
    {
        var mix = new CommentaryPersonality(2, 0, 2, 0);
        string off = AiCommentaryPrompts.BuildPrompt(mix, CommentaryProfile.Fortnite, "English");
        string on = AiCommentaryPrompts.BuildPrompt(mix, CommentaryProfile.Fortnite, "English", forVoice: true);
        Assert.StartsWith(off, on);
        Assert.Contains("Spoken voice", on);
        Assert.Contains("\"pron\"", on);
        Assert.Contains("2.5 words per second", on);
        Assert.Contains("\"pron\"", AiCommentaryPrompts.SchemaFor(true));
        using var _ = JsonDocument.Parse(AiCommentaryPrompts.SchemaFor(true));
    }
}
