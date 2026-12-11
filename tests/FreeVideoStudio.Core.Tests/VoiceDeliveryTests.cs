using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class VoiceDeliveryTests
{
    private static string Work(string name)
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "VoiceDelivery", name + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static EnglishG2P G2P(IReadOnlyDictionary<string, string>? user = null)
        => new(new PronunciationLexicon(new Dictionary<string, string>
        {
            ["didn't"] = "dˈɪdᵊnt", ["say"] = "sˈA", ["he"] = "hi", ["took"] = "tˈʊk", ["loot"] = "lˈut", ["siobhan"] = "sˈIəbən",
            ["waits"] = "wˈAts", ["storm"] = "stˈɔɹm",
        }), user);

    private static float[] Tone(double seconds) => Enumerable.Range(0, (int)(seconds * KokoroVoice.SampleRate)).Select(i => 0.25f * MathF.Sin(i * 0.05f)).ToArray();

    private static float[] PerWord(string text, float speed) => Tone(SpokenWords.Count(text) * 0.35 / speed);

    [Theory]
    [InlineData("go go go", 3)]
    [InlineData("Okay okay okay, go go go, push him now before he heals up again!", 14)]
    [InlineData("I'm in, he's up", 4)]
    [InlineData("SMG at 30 HP", 7)]
    [InlineData("1v1 me", 4)]
    [InlineData("one-tap", 2)]
    [InlineData("[Siobhan](/ʃɪˈvɔn/) waits", 2)]
    [InlineData("", 0)]
    public void SpokenWords_CountsShortRepeatedAndMultiWordExpressionsAsSaid(string text, int expected)
        => Assert.Equal(expected, SpokenWords.Count(text));

    [Fact]
    public void SpokenWords_EstimateAddsEveryIntentionalPauseButNotATrailingOne()
    {
        Assert.Equal(3 / SpokenWords.PerSecond + SpokenWords.LeadInSec + 2 * KokoroSynthesizer.EllipsisPauseSec, SpokenWords.EstimateSec("Wait… wait... now"), 9);
        Assert.Equal(KokoroSynthesizer.DashPauseSec, SpokenWords.PauseSec("Hold it — now"), 9);
        Assert.Equal(0, SpokenWords.PauseSec("Hold it…"));
        Assert.Equal(0, SpokenWords.PauseSec("…hold it"));
    }

    [Fact]
    public void Emphasis_StressesAWordTheEngineWouldLeaveUnstressed()
    {
        var plain = G2P().Phonemize("I didn't say he took the loot.");
        var he = G2P().Phonemize("I didn't say he took the loot.", emphasis: ["he"]);
        Assert.Contains(" hi ", plain.Phonemes);
        Assert.Contains(" ˈhi ", he.Phonemes);
        Assert.Equal(["he"], he.Stressed);
        Assert.Equal(plain.Phonemes.Replace(" hi ", " ˈhi "), he.Phonemes);
        Assert.Contains("ðˈi", G2P().Phonemize("take the loot", emphasis: ["the"]).Phonemes);
        Assert.StartsWith("ˈA ", G2P().Phonemize("a storm", emphasis: ["A"]).Phonemes);
    }

    [Fact]
    public void Emphasis_OnAnAlreadyStressedWord_SendsNoIgnoredInstruction()
    {
        var plain = G2P().Phonemize("I didn't say he took the loot.");
        var loot = G2P().Phonemize("I didn't say he took the loot.", emphasis: ["loot!"]);
        Assert.Equal(plain.Phonemes, loot.Phonemes);
        Assert.Equal(["loot"], loot.AlreadyStressed);
        Assert.Empty(loot.Stressed!);
    }

    [Fact]
    public void Pronunciation_UserOverridesBeatHints_HintsBeatTheWordList_AndEmphasisNeverRewritesAUserOverride()
    {
        var hint = new[] { new CaptionPronunciation("Siobhan", "ʃɪˈvɔn") };
        Assert.Equal("sˈIəbən wˈAts", G2P().Phonemize("Siobhan waits").Phonemes);
        Assert.Equal("ʃɪˈvɔn wˈAts", G2P().Phonemize("Siobhan waits", hint).Phonemes);
        var user = new Dictionary<string, string> { ["Siobhan"] = "ʃɪvɔn" };
        var withUser = G2P(user).Phonemize("Siobhan waits", hint, ["Siobhan"]);
        Assert.Equal("ʃɪvɔn wˈAts", withUser.Phonemes);
        Assert.Empty(withUser.Stressed!);
        Assert.Equal("ʃˈɪvɑn wˈAts", G2P(user).Phonemize("[Siobhan](/ʃˈɪvɑn/) waits", hint, ["Siobhan"]).Phonemes);
        Assert.Equal("ʃɪˈvɔnz wˈAts", G2P().Phonemize("Siobhan's waits", hint).Phonemes);
    }

    [Fact]
    public void Pronunciation_AMultiWordHintIsUsedForThePhrase_UnlessTheUserOverridesOneOfItsWords()
    {
        var hint = new[] { new CaptionPronunciation("Chug Splash", "ʧˈʌɡ splˈæʃ") };
        Assert.Equal("ʧˈʌɡ splˈæʃ stˈɔɹm", G2P().Phonemize("chug  splash storm", hint).Phonemes);
        Assert.DoesNotContain("ʧˈʌɡ splˈæʃ", G2P(new Dictionary<string, string> { ["chug"] = "ʧɝɡ" }).Phonemize("Chug Splash storm", hint).Phonemes);
    }

    [Fact]
    public void Pauses_EllipsisAndDashBecomeRealSilences_TrailingMarksDoNot()
    {
        var segments = KokoroSynthesizer.PauseSegments("wˈAt… wˈAt… nˈW pˈʊʃ!");
        Assert.Equal(new[] { ("wˈAt…", 0.35), ("wˈAt…", 0.35), ("nˈW pˈʊʃ!", 0.0) }, segments.ToArray());
        Assert.Equal(("hˈOld—", KokoroSynthesizer.DashPauseSec), KokoroSynthesizer.PauseSegments("hˈOld— nˈW")[0]);
        Assert.Single(KokoroSynthesizer.PauseSegments("hˈOld ˈɪt…"));
        Assert.Single(KokoroSynthesizer.PauseSegments("hˈOld, ˈɪt."));
    }

    [Fact]
    public void Timing_ModelSilenceIsTrimmedSoTheFitMeasuresSpeech()
    {
        int rate = KokoroVoice.SampleRate;
        var wave = new float[(int)(0.3 * rate)].Concat(Tone(0.5)).Concat(new float[(int)(0.5 * rate)]).ToArray();
        var trimmed = KokoroSynthesizer.TrimSilence(wave, KokoroSynthesizer.LeadPadSec, KokoroSynthesizer.TailPadSec);
        Assert.InRange(trimmed.Length / (double)rate, 0.5 + 0.04 + 0.12 - 0.01, 0.5 + 0.04 + 0.12 + 0.01);
        Assert.Same(wave, KokoroSynthesizer.TrimSilence(wave, 1, 1));
    }

    [Fact]
    public void Cache_EmphasisHintsAndDeliveryRulesAreInTheKey_AndOnlyTheChangedLineIsSpokenAgain()
    {
        string a = NarrationBuilder.LineKey("he took it", null, null, NarratorVoice.Male, 1f);
        Assert.NotEqual(a, NarrationBuilder.LineKey("he took it", null, ["he"], NarratorVoice.Male, 1f));
        Assert.NotEqual(a, NarrationBuilder.LineKey("he took it", [new("took", "tˈʊk")], null, NarratorVoice.Male, 1f));
        Assert.Equal(NarrationBuilder.LineKey("he took it", null, ["He"], NarratorVoice.Male, 1f), NarrationBuilder.LineKey("he took it", null, ["he!"], NarratorVoice.Male, 1f));

        string cache = Work("emph");
        var timeline = OutputTimeline.Create(30_000, null, 1.0, 0);
        var heard = new List<(string Text, string? Emphasis)>();
        SpeakLine speak = (text, _, emphasis, speed, _) => { heard.Add((text, emphasis?.FirstOrDefault())); return PerWord(text, speed); };
        var track = new CaptionTrack(Voice: CaptionVoice.Male, Lines:
            [new CaptionLine(1, 1, 4, "I didn't say he took it.", ["took"]), new CaptionLine(2, 10, 13, "Storm is closing.")]);
        NarrationBuilder.Build(track, timeline, cache, speak, CancellationToken.None);
        Assert.Equal(2, heard.Count);
        heard.Clear();
        var stressed = track with { Lines = [track.Lines![0] with { Emphasis = ["he"] }, track.Lines[1]] };
        Assert.Null(NarrationBuilder.Build(stressed, timeline, cache, null, CancellationToken.None));
        var rebuilt = NarrationBuilder.Build(stressed, timeline, cache, speak, CancellationToken.None)!;
        Assert.Equal(1, rebuilt.Synthesized);
        Assert.Equal(("I didn't say he took it.", "he"), Assert.Single(heard));
    }

    [Fact]
    public void TightLine_RepeatedShortWordsInTwoSeconds_IsFlaggedForFewerWords_ThenSpedUpAndFadedAtTheEdge()
    {
        string text = "Okay okay okay, go go go, push him now before he heals up again!";
        var track = new CaptionTrack(Voice: CaptionVoice.Female, Lines: [new CaptionLine(1, 0, 2.2, text, ["push"])]);
        var timeline = OutputTimeline.Create(2_200, null, 1.0, 0);
        var heard = new List<string>();
        var build = NarrationBuilder.Build(track, timeline, Work("tight"), (t, _, _, speed, _) => { heard.Add(t); return PerWord(t, speed); }, CancellationToken.None)!;
        var line = Assert.Single(build.Lines);
        Assert.Equal(14 * 0.35, line.NaturalSec, 2);
        Assert.True(line.NeedsShorterText);
        Assert.Equal(NarrationFit.MaxSpeedUp, line.Speed);
        Assert.True(line.Trimmed);
        Assert.Equal(2.2, line.Seconds, 2);
        Assert.All(heard, t => Assert.Equal(text, t));
    }

    [Fact]
    public void ReviewEdits_KeepHintsAndEmphasisOnlyForWholeWordsStillInTheLine()
    {
        Assert.True(CaptionReviewEdits.ContainsWord("Siobhan's loot", "Siobhan"));
        Assert.True(CaptionReviewEdits.ContainsWord("grab the Chug Splash now", "chug splash"));
        Assert.False(CaptionReviewEdits.ContainsWord("Joking around", "Jo"));
        Assert.False(CaptionReviewEdits.ContainsWord("the atom", "at"));
        var track = new CaptionTrack(Voice: CaptionVoice.Male, Lines:
            [new CaptionLine(1, 1, 3, "Jo took the loot", ["Jo", "loot"], Pronunciations: [new("Jo", "ʤˈO")])]);
        var edited = CaptionReviewEdits.SetText(track, 1, "Joking about the loot");
        Assert.Equal(["loot"], edited.Lines![0].Emphasis);
        Assert.Null(edited.Lines[0].Pronunciations);
    }
}
