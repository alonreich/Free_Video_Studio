using System;
using System.Text.RegularExpressions;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public static partial class SpokenWords
{
    public const string Tag = "VOICEWORDS_01";
    public const double PerSecond = 2.5;
    public const double LeadInSec = 0.3;

    public static int Count(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        string s = InlineOverride().Replace(text, "$1").Replace('’', '\'').Replace('‘', '\'');
        s = SpokenNumbers.Expand(s);
        int n = 0;
        foreach (Match m in WordPattern().Matches(s))
        {
            string w = m.Value.Trim('\'');
            if (w.Length == 0) continue;
            n += EnglishG2P.IsAcronym(w) ? w.Length : 1;
        }
        return n;
    }

    public static double PauseSec(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        string s = text.Replace("...", "…", StringComparison.Ordinal).Replace("--", "—", StringComparison.Ordinal).Replace('–', '—');
        double sec = 0;
        for (int i = 0; i < s.Length; i++)
        {
            double pause = KokoroSynthesizer.PauseFor(s[i]);
            if (pause <= 0) continue;
            int end = i;
            while (end + 1 < s.Length && KokoroSynthesizer.PauseFor(s[end + 1]) > 0) end++;
            if (HasLetter(s, 0, i) && HasLetter(s, end + 1, s.Length)) sec += pause;
            i = end;
        }
        return sec;
    }

    public static double EstimateSec(string? text) => Count(text) / PerSecond + LeadInSec + PauseSec(text);

    private static bool HasLetter(string s, int from, int to)
    {
        for (int i = from; i < to; i++)
            if (char.IsLetterOrDigit(s[i])) return true;
        return false;
    }

    [GeneratedRegex(@"\[([^\]\[]{1,64})\]\(/[^/()]{1,96}/\)", RegexOptions.CultureInvariant)]
    private static partial Regex InlineOverride();

    [GeneratedRegex(@"\p{L}[\p{L}\p{M}']*", RegexOptions.CultureInvariant)]
    private static partial Regex WordPattern();
}
