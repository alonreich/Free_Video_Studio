using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class VoiceFitOrderTests
{
    private static string Work(string name)
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "VoiceFitOrder", name + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private const double SecPerWord = 0.4;
    [Fact]
    public void GeneratedVoiceEndsInsideItsCheckedWindowBeforeDialogue()
    {
        var timeline = OutputTimeline.Create(40_000, null, 2);
        var mix = CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer);
        var context = new EditorialContext(mix, true, 4, 12, 0, timeline,
            Sound: new SoundEvidence([new TimeSpanSec(8, 12)], SoundEvidenceSource.Heard));
        var original = new CaptionLine(1, 4, 7, "Get behind cover.");
        var chosen = Assert.Single(CommentaryEditorial.Decide([new(original, 4, MomentKind.Escape)], context, CommentaryChattiness.Normal).Kept);
        var track = new CaptionTrack(Voice: CaptionVoice.Female, Lines: [chosen.Line, new CaptionLine(2, 28, 30, "Clear.")]);
        track = CaptionTrackJson.Read(CaptionTrackJson.Write(track))!;
        string cache = Work("dialogue");
        SpeakLine speaker = (text, _, _, speed, _) => Enumerable.Repeat(0.2f,
            (int)((text == original.Text ? 3.0 : 0.7) * KokoroVoice.SampleRate / speed)).ToArray();
        var legacy = track with { Lines = [original, track.Lines![1]] };
        Assert.NotEqual(NarrationService.Signature(legacy), NarrationService.Signature(track));
        var baseline = NarrationBuilder.Build(legacy, timeline, cache, speaker, CancellationToken.None)!;
        Assert.True(NarrationBuilder.TryReadWav(baseline.Take!.Path, out var wav));
        int rate = KokoroVoice.SampleRate;
        double end = 2 + (Array.FindLastIndex(wav, 6 * rate - 1, 6 * rate, x => Math.Abs(x) > 0.001) + 1) / (double)rate;
        Assert.Equal(5.0, end, 3);
        var build = NarrationBuilder.Build(track, timeline, cache, speaker, CancellationToken.None)!;
        Assert.Equal(28, build.Take!.StartSec);
        var pick = Assert.Single(VoiceLineShortener.Pick(track, build, timeline));
        var shorter = VoiceLineShortener.Apply(track, VoiceLineShortener.Parse("""{"lines":[{"id":1,"text":"Cover!"}]}""", [pick]));
        var fitted = NarrationBuilder.Build(shorter, timeline, cache, speaker, CancellationToken.None)!;
        Assert.Equal("Cover!", shorter.Lines![0].Text);
        Assert.Equal(0.7, fitted.Lines[0].Seconds, 3);
        Assert.False(fitted.Lines[0].Trimmed);
        Assert.True(NarrationBuilder.TryReadWav(fitted.Take!.Path, out wav));
        end = 2 + (Array.FindLastIndex(wav, 6 * rate - 1, 6 * rate, x => Math.Abs(x) > 0.001) + 1) / (double)rate;
        Assert.Equal(2.7, end, 3);
    }

    private static float[] PerWord(string text, float speed)
        => Enumerable.Range(0, (int)(SpokenWords.Count(text) * SecPerWord / speed * KokoroVoice.SampleRate)).Select(i => 0.25f * MathF.Sin(i * 0.05f)).ToArray();

    [Fact]
    public void ALineThatDoesNotFitNaturally_GetsFewerWordsFirst_ThenSpeaksAtNormalSpeed_AndShowsExactlyWhatItSays()
    {
        string cache = Work("order");
        var timeline = OutputTimeline.Create(20_000, null, 1.0, 0);
        var line = new CaptionLine(1, 2.0, 4.5, "Okay okay we push him now before he heals up", ["push"], Pronunciations: [new("heals", "hˈilz")]);
        var track = new CaptionTrack(Voice: CaptionVoice.Male, Lines: [line, new CaptionLine(2, 5.0, 7.0, "Nice.")]);
        var heard = new List<(string Text, float Speed, string? Emphasis)>();
        SpeakLine speak = (text, _, emphasis, speed, _) => { heard.Add((text, speed, emphasis?.FirstOrDefault())); return PerWord(text, speed); };

        var first = NarrationBuilder.Build(track, timeline, cache, speak, CancellationToken.None)!;
        var r = first.Lines.Single(l => l.LineId == 1);
        Assert.Equal(10 * SecPerWord, r.NaturalSec, 2);
        Assert.True(r.NeedsShorterText);
        Assert.True(r.Speed > 1f);

        var pick = Assert.Single(VoiceLineShortener.Pick(track, first, timeline));
        Assert.Equal(1, pick.Id);
        Assert.Equal((int)Math.Floor(NarrationFit.Budget(2.5, 0.5) / SecPerWord), pick.MaxWords);
        Assert.Equal(new[] { "push", "heals" }, pick.Keep);
        Assert.Contains("(keep: push, heals)", VoiceLineShortener.BuildPrompt("English", [pick]));

        var answer = VoiceLineShortener.Parse("{\"lines\":[{\"id\":1,\"text\":\"Push now, before he heals!\"}]}", [pick]);
        var fitted = VoiceLineShortener.Apply(track, answer);
        var shown = fitted.Lines!.Single(l => l.Id == 1);
        Assert.Equal(["push"], shown.Emphasis);
        Assert.Equal("heals", Assert.Single(shown.Pronunciations!).Word);

        heard.Clear();
        var second = NarrationBuilder.Build(fitted, timeline, cache, speak, CancellationToken.None)!;
        var after = second.Lines.Single(l => l.LineId == 1);
        Assert.Equal(1f, after.Speed);
        Assert.False(after.NeedsShorterText);
        Assert.False(after.Trimmed);
        var spoken = Assert.Single(heard);
        Assert.Equal(shown.Text, spoken.Text);
        Assert.Equal("push", spoken.Emphasis);
        Assert.Equal(shown.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries), shown.Words!.Select(w => w.Text));
    }

    [Fact]
    public void Shortener_CountsWordsAsSaid_AndUsesTheMeasuredPaceWhenItHasOne()
    {
        Assert.Equal(7, VoiceLineShortener.WordCount("SMG at 30 HP"));
        Assert.Equal(SpokenWords.PerSecond, VoiceLineShortener.MeasuredRate("go go go", 0));
        Assert.Equal(3.0, VoiceLineShortener.MeasuredRate("go go go", 1.0), 6);
        Assert.Equal(VoiceLineShortener.MaxMeasuredRate, VoiceLineShortener.MeasuredRate("go go go go go go", 0.5));
        var asked = new List<LineToShorten> { new(1, "SMG spray at 30 HP was way too close", 5) };
        Assert.Empty(VoiceLineShortener.Parse("{\"lines\":[{\"id\":1,\"text\":\"SMG at 30 HP\"}]}", asked));
        Assert.Single(VoiceLineShortener.Parse("{\"lines\":[{\"id\":1,\"text\":\"Way too close!\"}]}", asked));
    }

    [Fact]
    public void Shortener_KeepsOnlyWholeWordHintsAndEmphasis()
    {
        var track = new CaptionTrack(Voice: CaptionVoice.Female, Lines:
            [new CaptionLine(1, 1, 3, "Jo is joking about Siobhan's loot again", ["Jo", "loot"], Pronunciations: [new("Jo", "ʤˈO"), new("Siobhan", "ʃɪˈvɔn")])]);
        var line = VoiceLineShortener.Apply(track, new Dictionary<int, string> { [1] = "Joking about Siobhan's loot" }).Lines!.Single();
        Assert.Equal(["loot"], line.Emphasis);
        Assert.Equal("Siobhan", Assert.Single(line.Pronunciations!).Word);
    }

    [Fact]
    public void ReviewWarning_CountsAbbreviationsAndNumbersAsSaid()
    {
        Assert.True(VoiceLineShortener.TooLongToSay("SMG SMG at 30 HP", 2.0));
        Assert.False(VoiceLineShortener.TooLongToSay("Go go go!", 2.0));
        Assert.True(VoiceLineShortener.TooLongToSay("Wait… wait… go go go now", 2.0));
        Assert.NotNull(AiCaptionReviewWindow.Warning(new CaptionLine(1, 0, 2, "SMG SMG at 30 HP"), speaks: true, Array.Empty<int>()));
        Assert.Null(AiCaptionReviewWindow.Warning(new CaptionLine(1, 0, 2, "SMG SMG at 30 HP"), speaks: false, Array.Empty<int>()));
    }

    [Fact]
    public void PreviewSignature_ChangesWhenOnlyTheStressedWordChanges()
    {
        var track = new CaptionTrack(Voice: CaptionVoice.Male, Lines: [new CaptionLine(1, 1, 3, "I didn't say he took it", ["took"])]);
        var stressed = track with { Lines = [track.Lines![0] with { Emphasis = ["he"] }] };
        Assert.NotEqual(NarrationService.Signature(track), NarrationService.Signature(stressed));
    }

    [Fact]
    public void VoicePrompt_TellsTheAiHowWordsArePausesAndStressAreHeard_OnlyWhenTheVoiceIsOn()
    {
        var mix = new CommentaryPersonality(2, 0, 2, 0);
        string off = AiCommentaryPrompts.BuildPrompt(mix, CommentaryProfile.Fortnite, "English");
        string on = AiCommentaryPrompts.BuildPrompt(mix, CommentaryProfile.Fortnite, "English", forVoice: true);
        Assert.StartsWith(off, on);
        Assert.DoesNotContain("each letter counts", off);
        Assert.Contains("each letter counts", on);
        Assert.Contains("clearly stop for a moment", on);
        Assert.Contains("the voice stresses small words listed there", on);
    }
}
