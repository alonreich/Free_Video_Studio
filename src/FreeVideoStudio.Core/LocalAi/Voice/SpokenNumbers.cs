using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public static partial class SpokenNumbers
{
    private static readonly string[] Ones =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
    ];

    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    private static readonly (long Value, string Name)[] Scales =
    [
        (1_000_000_000_000L, "trillion"), (1_000_000_000L, "billion"), (1_000_000L, "million"), (1_000L, "thousand"),
    ];

    private static readonly Dictionary<string, string> OrdinalIrregular = new(StringComparer.Ordinal)
    {
        ["one"] = "first", ["two"] = "second", ["three"] = "third", ["five"] = "fifth", ["eight"] = "eighth",
        ["nine"] = "ninth", ["twelve"] = "twelfth",
    };

    public static string Cardinal(long n)
    {
        if (n < 0) return "minus " + Cardinal(-n);
        if (n < 20) return Ones[n];
        if (n < 100) return Tens[n / 10] + (n % 10 != 0 ? " " + Ones[n % 10] : "");
        if (n < 1000) return Ones[n / 100] + " hundred" + (n % 100 != 0 ? " " + Cardinal(n % 100) : "");
        foreach (var (value, name) in Scales)
        {
            if (n < value) continue;
            string head = Cardinal(n / value) + " " + name;
            long rest = n % value;
            return rest == 0 ? head : head + " " + Cardinal(rest);
        }
        return n.ToString(CultureInfo.InvariantCulture);
    }

    public static string Ordinal(long n)
    {
        string words = Cardinal(n);
        int space = words.LastIndexOf(' ');
        string last = space < 0 ? words : words[(space + 1)..];
        string prefix = space < 0 ? "" : words[..(space + 1)];
        string ord = OrdinalIrregular.TryGetValue(last, out string? irregular)
            ? irregular
            : last.EndsWith('y') ? last[..^1] + "ieth" : last + "th";
        return prefix + ord;
    }

    public static string Year(int year)
    {
        if (year is >= 2000 and <= 2009) return Cardinal(year);
        if (year is < 1100 or > 2099) return Cardinal(year);
        int hi = year / 100, lo = year % 100;
        if (lo == 0) return Cardinal(hi) + " hundred";
        return Cardinal(hi) + " " + (lo < 10 ? "oh " + Ones[lo] : Cardinal(lo));
    }

    public static string Digits(string digits)
    {
        var sb = new StringBuilder();
        foreach (char c in digits)
        {
            if (c is < '0' or > '9') continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(Ones[c - '0']);
        }
        return sb.ToString();
    }

    public static string Expand(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        string s = VersusPattern().Replace(text, m => Cardinal(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) + " versus " + Cardinal(long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)));
        s = MoneyPattern().Replace(s, m => Money(m.Groups[1].Value, m.Groups[2].Value));
        s = PercentPattern().Replace(s, m => Number(m.Groups[1].Value) + " percent");
        s = OrdinalPattern().Replace(s, m => Ordinal(ParseWhole(m.Groups[1].Value)));
        s = MultiplierPattern().Replace(s, m => Number(m.Groups[1].Value) + " ex");
        s = TimePattern().Replace(s, m => Clock(m.Groups[1].Value, m.Groups[2].Value));
        s = NumberPattern().Replace(s, m => Number(m.Value));
        s = SymbolPattern().Replace(s, m => m.Value switch
        {
            "&" => " and ",
            "+" => " plus ",
            "@" => " at ",
            "#" => " number ",
            "=" => " equals ",
            _ => m.Value,
        });
        return MultiSpace().Replace(s, " ").Trim();
    }

    private static string Number(string raw)
    {
        string clean = raw.Replace(",", "", StringComparison.Ordinal);
        int dot = clean.IndexOf('.');
        if (dot >= 0)
        {
            string whole = clean[..dot];
            string frac = clean[(dot + 1)..];
            string head = whole.Length == 0 ? "zero" : Cardinal(ParseWhole(whole));
            return frac.Length == 0 ? head : head + " point " + Digits(frac);
        }
        if (clean.Length > 15) return Digits(clean);
        if (clean.Length == 4 && !raw.Contains(',') && int.TryParse(clean, NumberStyles.None, CultureInfo.InvariantCulture, out int y) && y is >= 1100 and <= 2099)
            return Year(y);
        if (clean.Length > 1 && clean[0] == '0') return Digits(clean);
        return Cardinal(ParseWhole(clean));
    }

    private static long ParseWhole(string digits)
    {
        string clean = digits.Replace(",", "", StringComparison.Ordinal);
        return clean.Length is > 0 and <= 15 && long.TryParse(clean, NumberStyles.None, CultureInfo.InvariantCulture, out long v) ? v : 0;
    }

    private static string Money(string whole, string cents)
    {
        long dollars = ParseWhole(whole);
        string text = Cardinal(dollars) + (dollars == 1 ? " dollar" : " dollars");
        if (cents.Length == 0) return text;
        long c = ParseWhole(cents.PadRight(2, '0')[..2]);
        return c == 0 ? text : text + " " + Cardinal(c) + (c == 1 ? " cent" : " cents");
    }

    private static string Clock(string hours, string minutes)
    {
        long h = ParseWhole(hours), m = ParseWhole(minutes);
        if (m == 0) return Cardinal(h) + " o'clock";
        return Cardinal(h) + " " + (m < 10 ? "oh " + Cardinal(m) : Cardinal(m));
    }

    [GeneratedRegex(@"\b(\d{1,2})\s?v(?:s\.?)?\s?(\d{1,2})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersusPattern();

    [GeneratedRegex(@"\$(\d[\d,]*)(?:\.(\d{1,2}))?", RegexOptions.CultureInvariant)]
    private static partial Regex MoneyPattern();

    [GeneratedRegex(@"(\d[\d,]*(?:\.\d+)?)\s?%", RegexOptions.CultureInvariant)]
    private static partial Regex PercentPattern();

    [GeneratedRegex(@"\b(\d[\d,]*)(?:st|nd|rd|th)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OrdinalPattern();

    [GeneratedRegex(@"\b(\d+(?:\.\d+)?)x\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MultiplierPattern();

    [GeneratedRegex(@"\b(\d{1,2}):(\d{2})\b", RegexOptions.CultureInvariant)]
    private static partial Regex TimePattern();

    [GeneratedRegex(@"\d+(?:,\d{3})*(?:\.\d+)?|\.\d+", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"[&+@#=]", RegexOptions.CultureInvariant)]
    private static partial Regex SymbolPattern();

    [GeneratedRegex(@"[ \t]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpace();
}
