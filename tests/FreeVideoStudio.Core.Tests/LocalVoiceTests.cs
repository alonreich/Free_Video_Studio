using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class LocalVoiceTests
{
    private const string KokoroConfigVocab = """
{";": 1, ":": 2, ",": 3, ".": 4, "!": 5, "?": 6, "—": 9, "…": 10, "\"": 11, "(": 12, ")": 13, "“": 14, "”": 15, " ": 16, "̃": 17, "ʣ": 18, "ʥ": 19, "ʦ": 20, "ʨ": 21, "ᵝ": 22, "ꭧ": 23, "A": 24, "I": 25, "O": 31, "Q": 33, "S": 35, "T": 36, "W": 39, "Y": 41, "ᵊ": 42, "a": 43, "b": 44, "c": 45, "d": 46, "e": 47, "f": 48, "h": 50, "i": 51, "j": 52, "k": 53, "l": 54, "m": 55, "n": 56, "o": 57, "p": 58, "q": 59, "r": 60, "s": 61, "t": 62, "u": 63, "v": 64, "w": 65, "x": 66, "y": 67, "z": 68, "ɑ": 69, "ɐ": 70, "ɒ": 71, "æ": 72, "β": 75, "ɔ": 76, "ɕ": 77, "ç": 78, "ɖ": 80, "ð": 81, "ʤ": 82, "ə": 83, "ɚ": 85, "ɛ": 86, "ɜ": 87, "ɟ": 90, "ɡ": 92, "ɥ": 99, "ɨ": 101, "ɪ": 102, "ʝ": 103, "ɯ": 110, "ɰ": 111, "ŋ": 112, "ɳ": 113, "ɲ": 114, "ɴ": 115, "ø": 116, "ɸ": 118, "θ": 119, "œ": 120, "ɹ": 123, "ɾ": 125, "ɻ": 126, "ʁ": 128, "ɽ": 129, "ʂ": 130, "ʃ": 131, "ʈ": 132, "ʧ": 133, "ʊ": 135, "ʋ": 136, "ʌ": 138, "ɣ": 139, "ɤ": 140, "χ": 142, "ʎ": 143, "ʒ": 147, "ʔ": 148, "ˈ": 156, "ˌ": 157, "ː": 158, "ʰ": 162, "ʲ": 164, "↓": 169, "→": 171, "↗": 172, "↘": 173, "ᵻ": 177}
""";

    [Fact]
    public void Vocab_MatchesKokoroConfigExactly()
    {
        using var doc = JsonDocument.Parse(KokoroConfigVocab);
        int count = 0;
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            Assert.Single(p.Name);
            Assert.True(KokoroVocab.TryGetId(p.Name[0], out int id), $"missing '{p.Name}'");
            Assert.Equal(p.Value.GetInt32(), id);
            count++;
        }
        Assert.Equal(count, KokoroVocab.Count);
    }

    [Fact]
    public void Encode_PadsBothEnds_AndDropsUnknownSymbols()
    {
        long[] ids = KokoroVocab.Encode("hˈɛlO#", out int dropped);
        Assert.Equal(new long[] { 0, 50, 156, 86, 54, 31, 0 }, ids);
        Assert.Equal(1, dropped);
    }

    [Fact]
    public void Encode_RefusesTooLongInput_AndSplitKeepsEveryPartInsideTheLimit()
    {
        string sentence = "ðə plˈAəɹ ɹˈʌnz fˈæst, ðˈɛn ʤˈʌmps. ";
        string longText = string.Concat(Enumerable.Repeat(sentence, 40));
        Assert.Throws<ArgumentException>(() => KokoroVocab.Encode(longText, out _));
        var parts = KokoroVocab.SplitForModel(longText);
        Assert.True(parts.Count > 1);
        Assert.All(parts, p => Assert.InRange(p.Length, 1, KokoroVocab.MaxPhonemeTokens));
        Assert.All(parts, p => KokoroVocab.Encode(p, out _));
        Assert.EndsWith(".", parts[0]);
        Assert.Equal(KokoroVocab.KeepKnown(longText).Replace(" ", ""), string.Concat(parts).Replace(" ", ""));
    }

    [Fact]
    public void Voice_PicksTheStyleRowByTokenCount_AndRejectsDamagedFiles()
    {
        var floats = new float[3 * KokoroVoice.StyleWidth];
        for (int r = 0; r < 3; r++) floats[r * KokoroVoice.StyleWidth] = r + 1;
        byte[] bytes = new byte[floats.Length * 4];
        Buffer.BlockCopy(floats, 0, bytes, 0, bytes.Length);
        var voice = KokoroVoice.FromBytes("test", bytes);
        Assert.Equal(3, voice.RowCount);
        Assert.Equal(2f, voice.StyleFor(1)[0]);
        Assert.Equal(3f, voice.StyleFor(500)[0]);
        Assert.Equal(1f, voice.StyleFor(-4)[0]);
        Assert.Throws<InvalidDataException>(() => KokoroVoice.FromBytes("bad", bytes.AsSpan(0, 100)));
        BitConverter.GetBytes(float.NaN).CopyTo(bytes, 8);
        Assert.Throws<InvalidDataException>(() => KokoroVoice.FromBytes("nan", bytes));
    }

    [Theory]
    [InlineData("I hit 152 damage", "I hit one hundred fifty two damage")]
    [InlineData("1v1 me", "one versus one me")]
    [InlineData("50% shield", "fifty percent shield")]
    [InlineData("2nd place", "second place")]
    [InlineData("21st win", "twenty first win")]
    [InlineData("4x scope", "four ex scope")]
    [InlineData("1,250 coins", "one thousand two hundred fifty coins")]
    [InlineData("2.5 seconds", "two point five seconds")]
    [InlineData("$5.99 skin", "five dollars ninety nine cents skin")]
    [InlineData("back in 1999", "back in nineteen ninety nine")]
    [InlineData("since 2005", "since two thousand five")]
    [InlineData("at 3:05", "at three oh five")]
    [InlineData("me & you", "me and you")]
    [InlineData("12th", "twelfth")]
    public void SpokenNumbers_ExpandTheWayGamersSayThem(string input, string expected)
        => Assert.Equal(expected, SpokenNumbers.Expand(input));

    [Theory]
    [InlineData("/fˈɔɹtnaɪt/", "fˈɔɹtnIt")]
    [InlineData("ˈkeɪ.oʊ", "ˈkAO")]
    [InlineData("dʒʌmp", "ʤʌmp")]
    [InlineData("ˈbɝdɚ", "ˈbɜɹdəɹ")]
    [InlineData("rɪˈspɔːn", "ɹɪˈspɔn")]
    [InlineData("'tʃɛkpɔɪnt", "ˈʧɛkpYnt")]
    public void IpaToMisaki_ConvertsStandardIpaIntoKokorosAlphabet(string ipa, string expected)
    {
        string got = IpaToMisaki.Convert(ipa);
        Assert.Equal(expected, got);
        Assert.Equal(got, KokoroVocab.KeepKnown(got));
    }

    [Fact]
    public void Lexicon_ReadsMisakiFormat_IncludingHeteronymsAndJunk()
    {
        string json = """{"hello":"həlˈO","read":{"DEFAULT":"ɹˈid","VBD":"ɹˈɛd"},"Fortnite":"fˈɔɹtnIt","bad":null,"emoji":"🙂"}""";
        var lex = PronunciationLexicon.Load(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        Assert.Equal(3, lex.Count);
        Assert.True(lex.TryGet("Hello", out string h));
        Assert.Equal("həlˈO", h);
        Assert.True(lex.TryGet("read", out string r));
        Assert.Equal("ɹˈid", r);
        Assert.True(lex.TryGet("FORTNITE", out _));
        Assert.False(lex.TryGet("emoji", out _));
    }

    private static EnglishG2P G2P(IReadOnlyDictionary<string, string>? user = null)
        => new(new PronunciationLexicon(new Dictionary<string, string>
        {
            ["storm"] = "stˈɔɹm", ["enemy"] = "ˈɛnəmi", ["shield"] = "ʃˈild", ["rotate"] = "ɹˈOtAt", ["low"] = "lˈO",
            ["hundred"] = "hˈʌndɹəd", ["fifty"] = "fˈɪfti", ["damage"] = "dˈæmɪʤ", ["US"] = "jˌuˈɛs", ["us"] = "ˈʌs",
        }), user);

    [Fact]
    public void Phonemize_UsesLexicon_KeepsPunctuationForPacing_AndReportsGuesses()
    {
        var result = G2P().Phonemize("Shield's low, rotate! Storm enemies?");
        Assert.Equal("ʃˈildz lˈO, ɹˈOtAt! stˈɔɹm ˈɛnəmiz?", result.Phonemes);
        Assert.Empty(result.GuessedWords);
        var guessed = G2P().Phonemize("Zorblax incoming");
        Assert.Contains("Zorblax", guessed.GuessedWords);
        Assert.Contains("incoming", guessed.GuessedWords);
        Assert.Equal(guessed.Phonemes, KokoroVocab.KeepKnown(guessed.Phonemes));
    }

    [Fact]
    public void Phonemize_OrderIsOverrideThenUserThenAiHintThenLexicon()
    {
        var hints = new[] { new CaptionPronunciation("storm", "stˈɔːrm"), new CaptionPronunciation("Zorblax", "ˈzɔrblæks") };
        var user = new Dictionary<string, string> { ["enemy"] = "ˈɛnɛmi" };
        var result = G2P(user).Phonemize("[Storm](/stˈɜɹm/) storm enemy Zorblax", hints);
        Assert.Equal("stˈɜɹm stˈɔɹm ˈɛnɛmi ˈzɔɹblæks", result.Phonemes);
        Assert.Empty(result.GuessedWords);
    }

    [Fact]
    public void Phonemize_SpellsAcronyms_ButKeepsLexiconCaseMatches()
    {
        Assert.Equal("ˈAʧ pˈi", G2P().WordToPhonemes("HP"));
        Assert.Equal("ˈɛs ˈɛm ʤˈi", G2P().WordToPhonemes("SMG"));
        Assert.Equal("jˌuˈɛs", G2P().WordToPhonemes("US"));
        Assert.Equal("ˈʌs", G2P().WordToPhonemes("us"));
    }

    [Fact]
    public void Phonemize_UsesWeakAAndPicksTheByTheNextSound()
    {
        var g2p = new EnglishG2P(new PronunciationLexicon(new Dictionary<string, string>
        {
            ["a"] = "A", ["the"] = "ði", ["storm"] = "stˈɔɹm", ["enemy"] = "ˈɛnəmi",
        }));
        Assert.Equal("ðə stˈɔɹm, ði ˈɛnəmi ɐ stˈɔɹm", g2p.Phonemize("The storm, the enemy a storm").Phonemes);
        Assert.Equal("ˈA", g2p.Phonemize("[a](/ˈeɪ/)").Phonemes);
    }

    [Fact]
    public void Phonemize_ExpandsNumbersBeforeLookingWordsUp()
        => Assert.Equal("wˈʌn hˈʌndɹəd fˈɪfti dˈæmɪʤ", G2P().Phonemize("150 damage").Phonemes);

    [Fact]
    public void Phonemize_UserRespellingStressesTheCapitalPart()
    {
        var g2p = G2P(new Dictionary<string, string> { ["Fortnite"] = "FORT-nite" });
        string ph = g2p.WordToPhonemes("Fortnite");
        Assert.StartsWith("ˈ", ph);
        Assert.Equal(1, ph.Count(c => c == 'ˈ'));
        Assert.Equal(ph, KokoroVocab.KeepKnown(ph));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!! ... ???")]
    [InlineData("🙂🔥")]
    [InlineData("[broken](/ override")]
    public void Phonemize_NeverThrowsOnOddText_AndOnlyEmitsModelSymbols(string text)
    {
        var result = G2P().Phonemize(text);
        Assert.Equal(result.Phonemes, KokoroVocab.KeepKnown(result.Phonemes));
        Assert.False(result.Phonemes.StartsWith(' '));
    }

    [Fact]
    public void LetterToSound_GivesEveryWordAStressedVowel()
    {
        foreach (string w in new[] { "zorblax", "incoming", "teabag", "cranked", "boxes", "rhythm", "make", "nation" })
        {
            string ph = EnglishLetterToSound.Guess(w);
            Assert.Contains('ˈ', ph);
            Assert.Equal(ph, KokoroVocab.KeepKnown(ph));
        }
        Assert.Equal("mˈAk", EnglishLetterToSound.Guess("make"));
    }

    [Fact]
    public void OrtTensorInput_RejectsShapeThatDoesNotMatchTheData()
    {
        var ok = OrtTensorInput.Int64("input_ids", new long[] { 0, 5, 0 }, 1, 3);
        Assert.Equal(new long[] { 1, 3 }, ok.Shape);
        Assert.Throws<OrtException>(() => OrtTensorInput.Int64("input_ids", new long[] { 0, 5, 0 }, 1, 4));
        Assert.Throws<OrtException>(() => OrtTensorInput.Float("style", new float[256], 1, -256));
    }

    [Fact]
    public void CaptionJson_WritesNoPronKeyWithoutHints_AndRoundTripsHints()
    {
        var plain = new CaptionTrack(Lines: new[] { new CaptionLine(1, 0, 2, "Pushing left!") });
        JsonObject written = CaptionTrackJson.Write(plain)!;
        Assert.DoesNotContain("pron", written.ToJsonString());
        Assert.Equal(plain, CaptionTrackJson.Read(JsonNode.Parse(written.ToJsonString())));

        var hinted = new CaptionTrack(Lines: new[] { new CaptionLine(1, 0, 2, "Fortnite time", Pronunciations: new[] { new CaptionPronunciation("Fortnite", "fˈɔɹtnaɪt") }) });
        var back = CaptionTrackJson.Read(JsonNode.Parse(CaptionTrackJson.Write(hinted)!.ToJsonString()));
        Assert.Equal(hinted, back);
    }

    [Fact]
    public void CaptionJson_IgnoresBadOrOversizedHints()
    {
        var node = JsonNode.Parse("""[{"word":"a","ipa":"ə"},{"word":"","ipa":"x"},{"word":"b"},5,{"word":"c","ipa":"%LONG%"}]""".Replace("%LONG%", new string('a', 200)));
        var list = CaptionTrackJson.ReadPronunciations(node);
        Assert.NotNull(list);
        Assert.Single(list!);
        Assert.Null(CaptionTrackJson.ReadPronunciations(JsonNode.Parse("{}")));
    }
}
