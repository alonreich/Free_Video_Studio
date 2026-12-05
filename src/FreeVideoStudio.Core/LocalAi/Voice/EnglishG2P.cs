using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public sealed record PhonemizedText(string Phonemes, IReadOnlyList<string> GuessedWords);

public sealed partial class EnglishG2P
{
    private static readonly Dictionary<string, string> CoreWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["the"] = "ðə", ["a"] = "ə", ["an"] = "ən", ["to"] = "tə", ["of"] = "əv", ["and"] = "ænd", ["i"] = "ˈI",
        ["you"] = "jˈu", ["he"] = "hˈi", ["she"] = "ʃˈi", ["we"] = "wˈi", ["they"] = "ðˈA", ["it"] = "ˈɪt",
        ["is"] = "ˈɪz", ["are"] = "ˈɑɹ", ["was"] = "wˈʌz", ["were"] = "wˈɜɹ", ["be"] = "bˈi", ["my"] = "mˈI",
        ["your"] = "jˈʊɹ", ["our"] = "ˈWəɹ", ["their"] = "ðˈɛɹ", ["this"] = "ðˈɪs", ["that"] = "ðˈæt",
        ["there"] = "ðˈɛɹ", ["what"] = "wˈʌt", ["who"] = "hˈu", ["one"] = "wˈʌn", ["two"] = "tˈu", ["do"] = "dˈu",
        ["does"] = "dˈʌz", ["go"] = "ɡˈO", ["so"] = "sˈO", ["no"] = "nˈO", ["me"] = "mˈi", ["have"] = "hˈæv",
        ["has"] = "hˈæz", ["on"] = "ˈɑn", ["in"] = "ˈɪn", ["at"] = "ˈæt", ["for"] = "fˈɔɹ", ["with"] = "wˈɪð",
        ["from"] = "fɹˈʌm", ["by"] = "bˈI", ["not"] = "nˈɑt", ["i'm"] = "ˈIm", ["it's"] = "ˈɪts", ["i'll"] = "ˈIl",
        ["don't"] = "dˈOnt", ["can't"] = "kˈænt", ["let's"] = "lˈɛts", ["get"] = "ɡˈɛt", ["got"] = "ɡˈɑt",
        ["push"] = "pˈʊʃ", ["put"] = "pˈʊt", ["here"] = "hˈɪɹ", ["now"] = "nˈW", ["out"] = "ˈWt", ["down"] = "dˈWn",
    };

    private static readonly Dictionary<string, string> WeakForms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = "ɐ", ["an"] = "ən",
    };

    private const string VowelSounds = "AIOWYiuæɛɪɑʌəɔɜʊᵻᵊɐ";

    private static bool StartsWithVowelSound(string phonemes)
    {
        foreach (char c in phonemes)
        {
            if (c is 'ˈ' or 'ˌ') continue;
            return VowelSounds.IndexOf(c) >= 0;
        }
        return false;
    }

    private readonly IPronunciationLexicon _lexicon;
    private readonly Dictionary<string, string> _user;

    public EnglishG2P(IPronunciationLexicon lexicon, IReadOnlyDictionary<string, string>? userDictionary = null)
    {
        _lexicon = lexicon ?? throw new ArgumentNullException(nameof(lexicon));
        _user = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (userDictionary != null)
            foreach (var kv in userDictionary)
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    _user[kv.Key.Trim()] = kv.Value.Trim();
    }

    public PhonemizedText Phonemize(string text, IReadOnlyList<CaptionPronunciation>? hints = null)
    {
        var guessed = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return new PhonemizedText(string.Empty, guessed);

        var overrides = new List<string>();
        string s = OverridePattern().Replace(text, m =>
        {
            if (overrides.Count >= 0x1000) return m.Groups[1].Value;
            overrides.Add(KokoroVocab.KeepKnown(IpaToMisaki.Convert(m.Groups[2].Value)));
            return " " + (char)(0xE000 + overrides.Count - 1) + " ";
        });
        s = s.Replace('’', '\'').Replace('‘', '\'').Replace("...", "…", StringComparison.Ordinal)
             .Replace("--", "—", StringComparison.Ordinal).Replace('–', '—');
        s = SpokenNumbers.Expand(s);

        var hintMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (hints != null)
            foreach (var h in hints)
            {
                string ph = KokoroVocab.KeepKnown(IpaToMisaki.Convert(h.Ipa));
                if (ph.Length > 0 && !string.IsNullOrWhiteSpace(h.Word)) hintMap.TryAdd(h.Word.Trim(), ph);
            }

        var items = new List<(bool IsWord, string Value, string Source)>();
        foreach (Match m in TokenPattern().Matches(s))
        {
            string token = m.Value;
            char first = token[0];
            if (first is >= '\uE000' and <= '\uEFFF')
            {
                items.Add((true, overrides[first - 0xE000], string.Empty));
                continue;
            }
            if (!char.IsLetter(first))
            {
                items.Add((false, token, token));
                continue;
            }
            string word = token.Trim('\'');
            if (word.Length == 0) continue;
            string ph = _user.TryGetValue(word, out string? custom) ? UserValue(custom)
                : hintMap.TryGetValue(token, out string? hinted) || hintMap.TryGetValue(word, out hinted) ? hinted
                : WeakForms.TryGetValue(word, out string? weak) ? weak
                : WordToPhonemes(word, guessed);
            items.Add((true, ph, word));
        }

        var sb = new StringBuilder(s.Length * 2);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!item.IsWord)
            {
                AppendPunctuation(sb, item.Value);
                continue;
            }
            string value = item.Value;
            if (string.Equals(item.Source, "the", StringComparison.OrdinalIgnoreCase) && !_user.ContainsKey("the"))
                value = i + 1 < items.Count && items[i + 1].IsWord && StartsWithVowelSound(items[i + 1].Value) ? "ði" : "ðə";
            AppendWord(sb, value);
        }
        return new PhonemizedText(sb.ToString().Trim(), guessed);
    }

    public string WordToPhonemes(string word, List<string>? guessed = null)
    {
        if (_user.TryGetValue(word, out string? custom)) return UserValue(custom);
        if (_lexicon.TryGet(word, out string exact) && word.ToUpperInvariant() != word) return exact;
        if (IsAcronym(word))
        {
            return _lexicon.TryGetExact(word, out string acr) ? acr : EnglishLetterToSound.SpellLetters(word);
        }
        if (_lexicon.TryGet(word, out string any)) return any;
        if (CoreWords.TryGetValue(word, out string? core)) return core;
        string? derived = Derived(word);
        if (derived != null) return derived;
        guessed?.Add(word);
        return EnglishLetterToSound.Guess(word);
    }

    private string? Derived(string word)
    {
        string lower = word.ToLowerInvariant();
        if (lower.EndsWith("'s", StringComparison.Ordinal) && Known(lower[..^2], out string baseS)) return baseS + Plural(baseS);
        if (lower.Length > 4 && lower.EndsWith("ies", StringComparison.Ordinal) && Known(lower[..^3] + "y", out string baseY)) return baseY + "z";
        if (lower.Length > 3 && lower.EndsWith('s') && !lower.EndsWith("ss", StringComparison.Ordinal) && Known(lower[..^1], out string baseP)) return baseP + Plural(baseP);
        if (lower.Length > 4 && lower.EndsWith("ing", StringComparison.Ordinal))
        {
            string stem = lower[..^3];
            if (Known(stem, out string a) || Known(stem + "e", out a) || (stem.Length > 2 && stem[^1] == stem[^2] && Known(stem[..^1], out a)))
                return a + "ɪŋ";
        }
        if (lower.Length > 3 && lower.EndsWith("ed", StringComparison.Ordinal))
        {
            string stem = lower[..^2];
            if (Known(stem, out string b) || Known(stem + "e", out b) || (stem.Length > 2 && stem[^1] == stem[^2] && Known(stem[..^1], out b)))
                return b + PastTense(b);
        }
        return null;
    }

    private bool Known(string word, out string phonemes)
    {
        if (_lexicon.TryGet(word, out phonemes)) return true;
        if (CoreWords.TryGetValue(word, out string? core)) { phonemes = core; return true; }
        phonemes = string.Empty;
        return false;
    }

    private static string Plural(string phonemes)
    {
        char last = LastSound(phonemes);
        if ("szʃʒʧʤ".IndexOf(last) >= 0) return "ᵻz";
        return "pkfθt".IndexOf(last) >= 0 ? "s" : "z";
    }

    private static string PastTense(string phonemes)
    {
        char last = LastSound(phonemes);
        if (last is 't' or 'd') return "ᵻd";
        return "pkfθsʃʧ".IndexOf(last) >= 0 ? "t" : "d";
    }

    private static char LastSound(string phonemes)
    {
        for (int i = phonemes.Length - 1; i >= 0; i--)
            if (phonemes[i] is not ('ˈ' or 'ˌ')) return phonemes[i];
        return '\0';
    }

    private string UserValue(string value)
    {
        if (!RespellingPattern().IsMatch(value)) return KokoroVocab.KeepKnown(IpaToMisaki.Convert(value));
        var sb = new StringBuilder();
        foreach (string part in value.Split(['-', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            string ph = (_lexicon.TryGet(part, out string known) ? known : CoreWords.TryGetValue(part, out string? core) ? core : EnglishLetterToSound.Guess(part))
                .Replace("ˈ", "", StringComparison.Ordinal).Replace("ˌ", "", StringComparison.Ordinal);
            bool loud = part.Length > 1 && part.ToUpperInvariant() == part;
            sb.Append(loud ? "ˈ" + ph : ph);
        }
        string joined = sb.ToString();
        return joined.Contains('ˈ') ? joined : "ˈ" + joined;
    }

    private static bool IsAcronym(string word)
    {
        if (word.Length is < 2 or > 5) return false;
        foreach (char c in word)
            if (!char.IsUpper(c) || c > 'Z') return false;
        return true;
    }

    private static void AppendWord(StringBuilder sb, string phonemes)
    {
        if (phonemes.Length == 0) return;
        if (sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '(') sb.Append(' ');
        sb.Append(phonemes);
    }

    private static void AppendPunctuation(StringBuilder sb, string token)
    {
        char p = token[0];
        if (p is '"' or '“' or '”' || !KokoroVocab.Contains(p)) return;
        while (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
        if (p == '(')
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append('(');
            return;
        }
        if (sb.Length == 0 || sb[^1] == '(') return;
        sb.Append(p).Append(' ');
    }

    [GeneratedRegex(@"\[([^\]\[]{1,64})\]\(/([^/()]{1,96})/\)", RegexOptions.CultureInvariant)]
    private static partial Regex OverridePattern();

    [GeneratedRegex(@"[\uE000-\uEFFF]|\p{L}[\p{L}\p{M}']*|[.,!?;:—…""()“”]", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"^[A-Za-z' -]+$", RegexOptions.CultureInvariant)]
    private static partial Regex RespellingPattern();
}
