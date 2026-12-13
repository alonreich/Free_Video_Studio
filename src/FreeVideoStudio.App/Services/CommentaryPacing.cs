using System;
using System.Collections.Generic;
using System.Linq;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Services;

public static class CommentaryPacing
{
    public const string Tag = "AIPACING_01";
    public const double SimilarWords = 0.5;
    public const string WalkThroughTag = "AIWALKTHROUGH_01";

    public static double MinGapSec(CommentaryChattiness chattiness) => chattiness switch
    {
        CommentaryChattiness.Quiet => 9.0,
        CommentaryChattiness.Busy => 2.5,
        _ => 4.0,
    };

    internal static HashSet<string> Words(string? text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in (text ?? string.Empty).Split(new[] { ' ', ',', '.', '!', '?', ';', ':', '—', '-', '"', '\'' }, StringSplitOptions.RemoveEmptyEntries))
            if (raw.Length > 2) set.Add(raw);
        return set;
    }

    internal static bool Similar(string a, string b)
    {
        var x = Words(a);
        var y = Words(b);
        if (x.Count == 0 || y.Count == 0) return false;
        int common = x.Count(y.Contains);
        return common / (double)Math.Min(x.Count, y.Count) >= SimilarWords + 0.15 || common / (double)(x.Count + y.Count - common) >= SimilarWords;
    }
}
