using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Text;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public static class KokoroVocab
{
    public const int MaxPhonemeTokens = 510;

    public const long PadId = 0;

    private static readonly (char Symbol, int Id)[] Entries =
    [
        (';', 1), (':', 2), (',', 3), ('.', 4), ('!', 5), ('?', 6), ('—', 9), ('…', 10), ('"', 11), ('(', 12), (')', 13),
        ('“', 14), ('”', 15), (' ', 16), ('\u0303', 17), ('ʣ', 18), ('ʥ', 19), ('ʦ', 20), ('ʨ', 21),
        ('ᵝ', 22), ('ꭧ', 23), ('A', 24), ('I', 25), ('O', 31), ('Q', 33), ('S', 35), ('T', 36), ('W', 39), ('Y', 41),
        ('ᵊ', 42), ('a', 43), ('b', 44), ('c', 45), ('d', 46), ('e', 47), ('f', 48), ('h', 50), ('i', 51), ('j', 52), ('k', 53),
        ('l', 54), ('m', 55), ('n', 56), ('o', 57), ('p', 58), ('q', 59), ('r', 60), ('s', 61), ('t', 62), ('u', 63), ('v', 64),
        ('w', 65), ('x', 66), ('y', 67), ('z', 68), ('ɑ', 69), ('ɐ', 70), ('ɒ', 71), ('æ', 72), ('β', 75),
        ('ɔ', 76), ('ɕ', 77), ('ç', 78), ('ɖ', 80), ('ð', 81), ('ʤ', 82), ('ə', 83), ('ɚ', 85),
        ('ɛ', 86), ('ɜ', 87), ('ɟ', 90), ('ɡ', 92), ('ɥ', 99), ('ɨ', 101), ('ɪ', 102), ('ʝ', 103),
        ('ɯ', 110), ('ɰ', 111), ('ŋ', 112), ('ɳ', 113), ('ɲ', 114), ('ɴ', 115), ('ø', 116), ('ɸ', 118),
        ('θ', 119), ('œ', 120), ('ɹ', 123), ('ɾ', 125), ('ɻ', 126), ('ʁ', 128), ('ɽ', 129), ('ʂ', 130),
        ('ʃ', 131), ('ʈ', 132), ('ʧ', 133), ('ʊ', 135), ('ʋ', 136), ('ʌ', 138), ('ɣ', 139), ('ɤ', 140),
        ('χ', 142), ('ʎ', 143), ('ʒ', 147), ('ʔ', 148), ('ˈ', 156), ('ˌ', 157), ('ː', 158), ('ʰ', 162),
        ('ʲ', 164), ('↓', 169), ('→', 171), ('↗', 172), ('↘', 173), ('ᵻ', 177),
    ];

    private static readonly FrozenDictionary<char, int> Ids = BuildIds();

    public static int Count => Entries.Length;

    public static bool Contains(char symbol) => Ids.ContainsKey(symbol);

    public static bool TryGetId(char symbol, out int id) => Ids.TryGetValue(symbol, out id);

    public static string KeepKnown(string phonemes)
    {
        if (string.IsNullOrEmpty(phonemes)) return string.Empty;
        var sb = new StringBuilder(phonemes.Length);
        foreach (char c in phonemes)
            if (Ids.ContainsKey(c)) sb.Append(c);
        return sb.ToString();
    }

    public static long[] Encode(string phonemes, out int dropped)
    {
        dropped = 0;
        var ids = new List<long>(Math.Min(phonemes?.Length ?? 0, MaxPhonemeTokens) + 2) { PadId };
        if (!string.IsNullOrEmpty(phonemes))
        {
            foreach (char c in phonemes)
            {
                if (!Ids.TryGetValue(c, out int id))
                {
                    dropped++;
                    continue;
                }
                if (ids.Count - 1 >= MaxPhonemeTokens)
                    throw new ArgumentException($"Phoneme text is longer than {MaxPhonemeTokens} tokens; split it first.", nameof(phonemes));
                ids.Add(id);
            }
        }
        ids.Add(PadId);
        return ids.ToArray();
    }

    public static IReadOnlyList<string> SplitForModel(string phonemes, int maxTokens = MaxPhonemeTokens)
    {
        if (maxTokens < 16) throw new ArgumentOutOfRangeException(nameof(maxTokens));
        string known = KeepKnown(phonemes).Trim();
        var parts = new List<string>();
        int start = 0;
        while (start < known.Length)
        {
            int remaining = known.Length - start;
            if (remaining <= maxTokens)
            {
                AddPart(parts, known.Substring(start));
                break;
            }
            int cut = LastBreak(known, start, start + maxTokens, ".!?…;:");
            if (cut < 0) cut = LastBreak(known, start, start + maxTokens, ",—");
            if (cut < 0) cut = LastBreak(known, start, start + maxTokens, " ");
            int end = cut < 0 ? start + maxTokens : cut + 1;
            AddPart(parts, known.Substring(start, end - start));
            start = end;
        }
        return parts;
    }

    private static int LastBreak(string s, int start, int limitExclusive, string breaks)
    {
        for (int i = limitExclusive - 1; i > start; i--)
            if (breaks.IndexOf(s[i]) >= 0) return i;
        return -1;
    }

    private static void AddPart(List<string> parts, string part)
    {
        string trimmed = part.Trim();
        if (trimmed.Length > 0) parts.Add(trimmed);
    }

    private static FrozenDictionary<char, int> BuildIds()
    {
        var d = new Dictionary<char, int>(Entries.Length);
        foreach (var (symbol, id) in Entries) d.Add(symbol, id);
        return d.ToFrozenDictionary();
    }
}
