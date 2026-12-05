using System;
using System.Text;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public static class EnglishLetterToSound
{
    private static readonly string[] LetterNames =
    [
        "ˈA", "bˈi", "sˈi", "dˈi", "ˈi", "ˈɛf", "ʤˈi", "ˈAʧ", "ˈI", "ʤˈA", "kˈA", "ˈɛl", "ˈɛm",
        "ˈɛn", "ˈO", "pˈi", "kjˈu", "ˈɑɹ", "ˈɛs", "tˈi", "jˈu", "vˈi", "dˈʌbᵊlju", "ˈɛks", "wˈI", "zˈi",
    ];

    private static readonly (string Graph, string Phones)[] Patterns =
    [
        ("tion", "ʃən"), ("sion", "ʒən"), ("ture", "ʧəɹ"), ("ough", "ʌf"), ("augh", "ɔ"), ("eigh", "A"),
        ("igh", "I"), ("tch", "ʧ"), ("dge", "ʤ"), ("sch", "sk"), ("que", "k"),
        ("ch", "ʧ"), ("sh", "ʃ"), ("th", "θ"), ("ph", "f"), ("wh", "w"), ("ck", "k"), ("ng", "ŋ"), ("qu", "kw"),
        ("gh", "ɡ"), ("kn", "n"), ("wr", "ɹ"),
        ("ee", "i"), ("ea", "i"), ("ie", "i"), ("oo", "u"), ("ou", "W"), ("ai", "A"), ("ay", "A"), ("ey", "A"),
        ("oa", "O"), ("oe", "O"), ("oi", "Y"), ("oy", "Y"), ("au", "ɔ"), ("aw", "ɔ"), ("ew", "ju"), ("ue", "u"),
        ("ar", "ɑɹ"), ("or", "ɔɹ"), ("er", "əɹ"), ("ir", "ɜɹ"), ("ur", "ɜɹ"),
    ];

    private const string Vowels = "aeiouy";

    public static string SpellLetters(string word)
    {
        var sb = new StringBuilder();
        foreach (char ch in word)
        {
            char c = char.ToLowerInvariant(ch);
            if (c is < 'a' or > 'z') continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(LetterNames[c - 'a']);
        }
        return sb.ToString();
    }

    public static string Guess(string word)
    {
        string w = word.ToLowerInvariant();
        var clean = new StringBuilder(w.Length);
        foreach (char c in w) if (c is >= 'a' and <= 'z') clean.Append(c);
        w = clean.ToString();
        if (w.Length == 0) return string.Empty;
        if (!HasVowel(w)) return SpellLetters(w);

        var sb = new StringBuilder(w.Length + 4);
        int i = 0;
        while (i < w.Length)
        {
            if (i == w.Length - 1 && w[i] == 'e' && i > 0 && HasVowel(w[..i])) { i++; continue; }
            if (i == w.Length - 2 && w.EndsWith("le", StringComparison.Ordinal) && i > 0 && !IsVowel(w[i - 1])) { sb.Append("ᵊl"); i += 2; continue; }
            if (i == w.Length - 2 && w.EndsWith("ed", StringComparison.Ordinal) && i > 1)
            {
                char before = w[i - 1];
                sb.Append(before is 't' or 'd' ? "ᵻd" : "pkfsxh".IndexOf(before) >= 0 ? "t" : "d");
                i += 2;
                continue;
            }
            if (TryPattern(w, i, out string phones, out int used))
            {
                sb.Append(phones);
                i += used;
                continue;
            }
            if (i + 1 < w.Length && w[i] == 'o' && w[i + 1] == 'w')
            {
                sb.Append(i + 2 == w.Length ? "O" : "W");
                i += 2;
                continue;
            }
            char c = w[i];
            char next = i + 1 < w.Length ? w[i + 1] : '\0';
            if (IsVowel(c) && c != 'y')
            {
                sb.Append(MagicE(w, i) ? LongVowel(c) : ShortVowel(c));
                i++;
                continue;
            }
            sb.Append(c switch
            {
                'c' => next is 'e' or 'i' or 'y' ? "s" : "k",
                'g' => next is 'e' or 'i' or 'y' && i > 0 ? "ʤ" : "ɡ",
                'y' => i == 0 ? "j" : i == w.Length - 1 ? (SyllableCount(w) == 1 ? "I" : "i") : "ɪ",
                'x' => i == 0 ? "z" : "ks",
                'j' => "ʤ",
                'q' => "k",
                'r' => "ɹ",
                's' => i == w.Length - 1 && i > 0 && "bdgvmnlraeiou".IndexOf(w[i - 1]) >= 0 ? "z" : "s",
                _ => c.ToString(),
            });
            if (i + 1 < w.Length && w[i + 1] == c && !IsVowel(c)) i++;
            i++;
        }
        return Stress(sb.ToString());
    }

    private static bool TryPattern(string w, int i, out string phones, out int used)
    {
        foreach (var (graph, ph) in Patterns)
        {
            if (string.CompareOrdinal(w, i, graph, 0, graph.Length) != 0) continue;
            if ((graph == "kn" || graph == "wr") && i != 0) continue;
            if (graph == "gh" && i != 0) { phones = ""; used = 2; return true; }
            phones = ph;
            used = graph.Length;
            return true;
        }
        phones = string.Empty;
        used = 0;
        return false;
    }

    private static bool MagicE(string w, int i)
    {
        if (i + 2 >= w.Length) return i == w.Length - 1 && w.Length <= 2;
        return !IsVowel(w[i + 1]) && w[i + 2] == 'e' && i + 3 == w.Length;
    }

    private static string LongVowel(char c) => c switch { 'a' => "A", 'e' => "i", 'i' => "I", 'o' => "O", 'u' => "u", _ => "ə" };

    private static string ShortVowel(char c) => c switch { 'a' => "æ", 'e' => "ɛ", 'i' => "ɪ", 'o' => "ɑ", 'u' => "ʌ", _ => "ə" };

    private static bool IsVowel(char c) => Vowels.IndexOf(c) >= 0;

    private static bool HasVowel(string w)
    {
        foreach (char c in w) if (IsVowel(c)) return true;
        return false;
    }

    internal static int SyllableCount(string w)
    {
        int count = 0;
        bool prev = false;
        foreach (char c in w)
        {
            bool v = IsVowel(c);
            if (v && !prev) count++;
            prev = v;
        }
        return count;
    }

    private const string VowelPhones = "AIOWYiuæɛɪɑʌəɔɜʊᵻᵊ";

    private static string Stress(string phones)
    {
        for (int i = 0; i < phones.Length; i++)
            if (VowelPhones.IndexOf(phones[i]) >= 0 && phones[i] != 'ᵊ' && phones[i] != 'ə')
                return phones.Insert(i, "ˈ");
        for (int i = 0; i < phones.Length; i++)
            if (VowelPhones.IndexOf(phones[i]) >= 0)
                return phones.Insert(i, "ˈ");
        return phones;
    }
}
