using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.AvRegression.Tests;

[Collection(AvCollection.Name)]
public sealed class S46_MergerCanvasTextTests
{
    private static async Task<string> TallClipAsync(string work, string name)
    {
        string path = Path.Combine(work, name);
        await Ff.Ffmpeg("-f", "lavfi", "-i", "color=0x808080:size=360x640:rate=60:duration=2.5",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2.5",
            "-vf", "drawbox=x=0:y=0:w=iw:h=50:color=white:t=fill",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path);
        return path;
    }

    private static async Task<(double Strip, double Body, double Seconds)> MergeAsync(string work, string tag, IReadOnlyList<string> clips, string? text, MergerWorker.TargetAspectRatio ratio)
    {
        string dir = Directory.CreateDirectory(Path.Combine(work, tag)).FullName;
        using var worker = new MergerWorker(new FreeVideoStudio.Core.Infrastructure.ApplicationPaths(Path.Combine(dir, "worker")))
        {
            InputFiles = clips.ToList(),
            QualityPercent = 60,
            OutputRatio = ratio,
            ReplacementCanvasText = text,
            ClipIntroSkipSec = clips.Select(_ => 0.0).ToList(),
        };
        var scan = await ExportRig.MergerAsync(worker, dir);
        var stripRegion = ratio == MergerWorker.TargetAspectRatio.Portrait9x16 ? (0.05, 0.01, 0.9, 0.06) : (0.4, 0.015, 0.2, 0.05);
        var strip = await Ff.LumaAsync(scan.Path, dir, "strip", stripRegion);
        var body = await Ff.LumaAsync(scan.Path, dir, "body", (0.45, 0.4, 0.1, 0.2));
        return (strip.Skip(10).Take(strip.Length - 20).Average(b => (double)b), body.Skip(10).Take(body.Length - 20).Average(b => (double)b), await Ff.DurationAsync(scan.Path));
    }

    [Fact, Trait("Tier", "Quick")]
    public async Task S46_MergerNewCanvasText_BlanksOrReplacesTheTopStripOfEveryTallClip()
    {
        string work = Repo.WorkDir("S46");
        var clips = new[] { await TallClipAsync(work, "a.mp4"), await TallClipAsync(work, "b.mp4") };

        var kept = await MergeAsync(work, "kept", clips, null, MergerWorker.TargetAspectRatio.Portrait9x16);
        var clean = await MergeAsync(work, "clean", clips, "", MergerWorker.TargetAspectRatio.Portrait9x16);
        var written = await MergeAsync(work, "text", clips, "NEW TITLE TEXT", MergerWorker.TargetAspectRatio.Portrait9x16);
        var landscape = await MergeAsync(work, "landscape", clips, "", MergerWorker.TargetAspectRatio.Landscape16x9);

        Av.True("toggle off keeps each video's own text strip", kept.Strip > 200, $"strip luma {kept.Strip:0}");
        Av.True("empty new text leaves a clean black strip", clean.Strip < 30, $"strip luma {clean.Strip:0}");
        Av.True("typed text is drawn in the strip", written.Strip > clean.Strip + 8 && written.Strip < 200, $"strip luma {written.Strip:0} vs clean {clean.Strip:0}");
        Av.True("a tall clip in a wide video gets its own strip blanked", landscape.Strip < 30, $"strip luma {landscape.Strip:0}");
        foreach (var r in new[] { clean, written, landscape })
            Av.Near("the picture below the strip is untouched", kept.Body, r.Body, 6);
        Av.Near("the strip does not change the length", kept.Seconds, clean.Seconds, 0.05);
        Av.Near("the text strip does not change the length", kept.Seconds, written.Seconds, 0.05);
    }
}
