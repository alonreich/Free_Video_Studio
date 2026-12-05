using System.Globalization;

namespace FreeVideoStudio.Core.Media;

public readonly record struct CanvasStripRect(int X, int Y, int W, int H);

public static class MergerCanvasText
{
    public const string Tag = "MERGECANVASTEXT_01";

    public static bool IsPortraitLayout(int width, int height)
        => width > 0 && height > 0 && (long)width * CoordinateConstants.PortraitH == (long)height * CoordinateConstants.PortraitW;

    public static CanvasStripRect? StripRect(int sourceW, int sourceH, int canvasW, int canvasH)
    {
        if (!IsPortraitLayout(sourceW, sourceH) || canvasW <= 0 || canvasH <= 0) return null;
        double shownW = canvasW, shownH = canvasH;
        if ((long)canvasW * sourceH != (long)canvasH * sourceW)
        {
            double fit = Math.Min((double)canvasW / sourceW, (double)canvasH / sourceH);
            shownW = sourceW * fit;
            shownH = sourceH * fit;
        }
        int w = Even(shownW);
        int h = Math.Max(2, Even(shownH * CoordinateConstants.UIPaddingTop / CoordinateConstants.PortraitH));
        int x = Math.Max(0, (int)Math.Round((canvasW - w) / 2.0));
        int y = Math.Max(0, (int)Math.Round((canvasH - shownH) / 2.0));
        return new CanvasStripRect(x, y, w, h);
    }

    public static IReadOnlyList<string> Filters(string inLabel, string outLabel, CanvasStripRect strip, string? textPngPath, string uniq, int fps = 60)
    {
        var ci = CultureInfo.InvariantCulture;
        string box = $"drawbox=x={strip.X.ToString(ci)}:y={strip.Y.ToString(ci)}:w={strip.W.ToString(ci)}:h={strip.H.ToString(ci)}:color=black:t=fill";
        if (string.IsNullOrEmpty(textPngPath))
            return [$"{inLabel}{box}{outLabel}"];
        string png = textPngPath.Replace('\\', '/').Replace("'", @"'\''").Replace(":", @"\:");
        return
        [
            $"movie=filename='{png}':loop=0,setpts=N/({fps.ToString(ci)}*TB),format=rgba,scale={strip.W.ToString(ci)}:{strip.H.ToString(ci)}[{uniq}_t]",
            $"{inLabel}{box}[{uniq}_b]",
            $"[{uniq}_b][{uniq}_t]overlay=x={strip.X.ToString(ci)}:y={strip.Y.ToString(ci)}:shortest=1:format=auto{outLabel}",
        ];
    }

    private static int Even(double value) => Math.Max(2, (int)Math.Round(value / 2.0) * 2);
}
