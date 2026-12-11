using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public sealed record PhonemizedText(string Phonemes, IReadOnlyList<string> GuessedWords, IReadOnlyList<string>? Stressed = null, IReadOnlyList<string>? AlreadyStressed = null);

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

    public const string RulesTag = "VOICEG2P_02";

    private static readonly Dictionary<string, string> StrongForms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = "ˈA", ["an"] = "ˈæn", ["the"] = "ðˈi", ["to"] = "tˈu", ["of"] = "ˈʌv", ["and"] = "ˈænd",
    };

    public PhonemizedText Phonemize(string text, IReadOnlyList<CaptionPronunciation>? hints = null, IReadOnlyList<string>? emphasis = null)
    {
        var guessed = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return new PhonemizedText(string.Empty, guessed);

        var held = new List<(string Phonemes, bool Locked, string Source)>();
        string Hold(string phonemes, bool locked, string source)
        {
            held.Add((phonemes, locked, source));
            return " " + (char)(0xE000 + held.Count - 1) + " ";
        }
        string s = OverridePattern().Replace(text, m => held.Count >= 0x1000 ? m.Groups[1].Value
            : Hold(KokoroVocab.KeepKnown(IpaToMisaki.Convert(m.Groups[2].Value)), true, m.Groups[1].Value));
        s = s.Replace('’', '\'').Replace('‘', '\'').Replace("...", "…", StringComparison.Ordinal)
             .Replace("--", "—", StringComparison.Ordinal).Replace('–', '—');
        s = SpokenNumbers.Expand(s);

        var hintMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (hints != null)
            foreach (var h in hints)
            {
                string ph = string.Join(" ", (h.Ipa ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => KokoroVocab.KeepKnown(IpaToMisaki.Convert(p))).Where(p => p.Length > 0));
                string word = (h.Word ?? string.Empty).Trim();
                if (ph.Length == 0 || word.Length == 0) continue;
                if (word.Contains(' '))
                {
                    if (word.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(_user.ContainsKey) || held.Count >= 0x1000) continue;
                    s = Regex.Replace(s, @"(?<![\p{L}\p{M}'])" + Regex.Escape(word).Replace("\\ ", @"\s+") + @"(?![\p{L}\p{M}])",
                        _ => Hold(ph, false, word), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                }
                else hintMap.TryAdd(word, ph);
            }

        var items = new List<(bool IsWord, string Value, string Source, bool Locked)>();
        foreach (Match m in TokenPattern().Matches(s))
        {
            string token = m.Value;
            char first = token[0];
            if (first is >= '' and <= '')
            {
                var h = held[first - 0xE000];
                items.Add((true, h.Phonemes, h.Source, h.Locked));
                continue;
            }
            if (!char.IsLetter(first))
            {
                items.Add((false, token, token, false));
                continue;
            }
            string word = token.Trim('\'');
            if (word.Length == 0) continue;
            if (_user.TryGetValue(word, out string? custom))
            {
                items.Add((true, UserValue(custom), word, true));
                continue;
            }
            string ph = hintMap.TryGetValue(token, out string? hinted) || hintMap.TryGetValue(word, out hinted) ? hinted
                : HintedPossessive(word, hintMap) is { } possessive ? possessive
                : WeakForms.TryGetValue(word, out string? weak) ? weak
                : WordToPhonemes(word, guessed);
            items.Add((true, ph, word, false));
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (emphasis != null)
            foreach (var e in emphasis)
                foreach (var part in (e ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (CaptionTimeline.EmphasisKey(part) is { Length: > 0 } k) keys.Add(k);
        var stressed = new List<string>();
        var already = new List<string>();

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
            if (!item.Locked && string.Equals(item.Source, "the", StringComparison.OrdinalIgnoreCase))
                value = i + 1 < items.Count && items[i + 1].IsWord && StartsWithVowelSound(items[i + 1].Value) ? "ði" : "ðə";
            if (keys.Count > 0 && !item.Locked && Emphasised(item.Source, keys))
            {
                string strong = Stress(item.Source, value);
                (strong == value ? already : stressed).Add(item.Source);
                value = strong;
            }
            AppendWord(sb, value);
        }
        return new PhonemizedText(sb.ToString().Trim(), guessed, stressed, already);
    }

    private static bool Emphasised(string source, HashSet<string> keys)
    {
        foreach (var part in source.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (keys.Contains(CaptionTimeline.EmphasisKey(part))) return true;
        return false;
    }

    public static string Stress(string word, string phonemes)
    {
        if (StrongForms.TryGetValue(word, out string? strong)) return strong;
        if (phonemes.Contains('ˈ')) return phonemes;
        int secondary = phonemes.IndexOf('ˌ');
        if (secondary >= 0) return phonemes.Remove(secondary, 1).Insert(secondary, "ˈ");
        return phonemes.Length == 0 ? phonemes : "ˈ" + phonemes;
    }

    private static string? HintedPossessive(string word, Dictionary<string, string> hintMap)
    {
        if (word.Length < 3 || !word.EndsWith("'s", StringComparison.OrdinalIgnoreCase)) return null;
        return hintMap.TryGetValue(word[..^2], out string? stem) ? stem + Plural(stem) : null;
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

    internal static bool IsAcronym(string word)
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
