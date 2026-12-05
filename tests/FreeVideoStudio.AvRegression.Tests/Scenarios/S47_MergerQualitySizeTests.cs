using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.AvRegression.Tests;

[Collection(AvCollection.Name)]
public sealed class S47_MergerQualitySizeTests
{
    private static async Task<long> MergeBytesAsync(string work, IReadOnlyList<string> clips, int quality)
    {
        string dir = Directory.CreateDirectory(Path.Combine(work, "q" + quality)).FullName;
        using var worker = new MergerWorker(new FreeVideoStudio.Core.Infrastructure.ApplicationPaths(Path.Combine(dir, "worker")))
        {
            InputFiles = clips.ToList(),
            QualityPercent = quality,
            OutputRatio = MergerWorker.TargetAspectRatio.Portrait9x16,
            ClipIntroSkipSec = clips.Select(_ => 0.0).ToList(),
        };
        var scan = await ExportRig.MergerAsync(worker, dir);
        return new FileInfo(scan.Path).Length;
    }

    [Fact, Trait("Tier", "Quick")]
    public async Task S47_MergerQuality95IsAboutNinetyFivePercentOfTheFullSize()
    {
        string work = Repo.WorkDir("S47");
        var clips = new List<string>();
        foreach (string name in new[] { "a.mp4", "b.mp4" })
        {
            string path = Path.Combine(work, name);
            await Ff.Ffmpeg("-f", "lavfi", "-i", "testsrc2=size=540x960:rate=60:duration=3",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=3",
                "-vf", "noise=alls=30:allf=t", "-c:v", "libx264", "-preset", "ultrafast", "-b:v", "6M",
                "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path);
            clips.Add(path);
        }
        double full = await MergeBytesAsync(work, clips, 100);
        double q95 = await MergeBytesAsync(work, clips, 95);
        double q50 = await MergeBytesAsync(work, clips, 50);
        Av.True("95% is smaller than 100%", q95 < full, $"{q95 / full:P0}");
        Av.True("95% is only a small step down from 100% (MERGERQUALITYSIZE_01)", q95 / full is > 0.90 and < 0.99, $"{q95 / full:P0} of the 100% size");
        Av.True("50% is about half of 100%", q50 / full is > 0.38 and < 0.65, $"{q50 / full:P0} of the 100% size");
    }
}
