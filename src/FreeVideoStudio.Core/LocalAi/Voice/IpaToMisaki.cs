using System;
using System.Text;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public static class IpaToMisaki
{
    private static readonly (string From, string To)[] Sequences =
    [
        ("d\u0361ʒ", "ʤ"), ("t\u0361ʃ", "ʧ"), ("dʒ", "ʤ"), ("tʃ", "ʧ"),
        ("eɪ", "A"), ("aɪ", "I"), ("ɑɪ", "I"), ("oʊ", "O"), ("əʊ", "O"),
        ("aʊ", "W"), ("ɑʊ", "W"), ("ɔɪ", "Y"), ("oɪ", "Y"),
        ("ɝ", "ɜɹ"), ("ɚ", "əɹ"), ("ɹ\u0329", "əɹ"),
        ("l\u0329", "ᵊl"), ("n\u0329", "ᵊn"), ("m\u0329", "ᵊm"),
    ];

    private static readonly (char From, string To)[] Singles =
    [
        ('r', "ɹ"), ('ɾ', "ɾ"), ('g', "ɡ"), ('\'', "ˈ"), ('ʹ', "ˈ"), ('′', "ˈ"),
        (',', "ˌ"), ('e', "ɛ"), ('a', "ɑ"), ('o', "O"), ('ɐ', "ə"), ('ɒ', "ɑ"),
        ('ɫ', "l"), ('ʍ', "w"), ('x', "k"), ('y', "j"), ('ɨ', "ᵻ"),
    ];

    private const string Allowed = "bdfhjklmnpstvwzAIOWYɡŋɹʃʒðθʤʧəɑɔɛɜɪʊʌæᵻɾᵊiuˈˌʔ";

    public static string Convert(string ipa)
    {
        if (string.IsNullOrWhiteSpace(ipa)) return string.Empty;
        string s = ipa.Trim().Trim('/', '[', ']').Normalize(NormalizationForm.FormC);
        s = s.Replace("ː", "", StringComparison.Ordinal).Replace("ˑ", "", StringComparison.Ordinal)
             .Replace(".", "", StringComparison.Ordinal).Replace("‿", "", StringComparison.Ordinal);
        foreach (var (from, to) in Sequences) s = s.Replace(from, to, StringComparison.Ordinal);
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            string mapped = Map(c);
            foreach (char m in mapped)
                if (Allowed.IndexOf(m) >= 0) sb.Append(m);
        }
        return sb.ToString();
    }

    private static string Map(char c)
    {
        foreach (var (from, to) in Singles)
            if (from == c) return to;
        return c.ToString();
    }
}
