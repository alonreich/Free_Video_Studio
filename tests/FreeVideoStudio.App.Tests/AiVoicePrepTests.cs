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
    private const string CaptionSchemaSha256 = "99C72D0E5047491E7BAE53081A2900C911DE65D554DDBE386A353EA0E3B65DBF";

    private static string Sha(string s) => System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    [Fact]
    public void CaptionsOnly_SchemaIsUnchanged_AndCarriesNoVoiceFields()
    {
        Assert.Equal(CaptionSchemaSha256, Sha(AiCommentaryPrompts.CommentaryJsonSchema));
        Assert.DoesNotContain("pron", AiCommentaryPrompts.CommentaryJsonSchema);
        Assert.Same(AiCommentaryPrompts.CommentaryJsonSchema, AiCommentaryPrompts.SchemaFor(false));
        Assert.False(new CommentaryRequest("v.mp4", 0, 10, AiVendor.Google, null).ForVoice);
    }

    public static IEnumerable<object[]> PromptCases()
    {
        yield return new object[] { new CommentaryPersonality(2, 0, 2, 0), AiGameProfile.Fortnite, "English", true };
        yield return new object[] { new CommentaryPersonality(0, 0, 2, 4), AiGameProfile.FirstPerson, "English", false };
        yield return new object[] { new CommentaryPersonality(3, 4, 2, 0), AiGameProfile.ThirdPerson, "Hebrew", true };
    }

    [Theory]
    [MemberData(nameof(PromptCases))]
    public void CaptionsOnly_PromptIsByteIdenticalWithVoiceOff(CommentaryPersonality mix, AiGameProfile profile, string language, bool hears)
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
        string off = AiCommentaryPrompts.BuildPrompt(mix, AiGameProfile.Fortnite, "English");
        string on = AiCommentaryPrompts.BuildPrompt(mix, AiGameProfile.Fortnite, "English", forVoice: true);
        Assert.StartsWith(off, on);
        Assert.Contains("Spoken voice", on);
        Assert.Contains("\"pron\"", on);
        Assert.Contains("2.5 words per second", on);
        Assert.Contains("\"pron\"", AiCommentaryPrompts.SchemaFor(true));
        using var _ = JsonDocument.Parse(AiCommentaryPrompts.SchemaFor(true));
    }
}
