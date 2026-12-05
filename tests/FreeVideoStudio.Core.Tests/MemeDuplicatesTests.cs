using System;
using System.IO;
using System.Linq;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class MemeDuplicatesTests
{
    private static string Work()
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "MemeDup_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static (string, long) Write(string dir, string name, byte[] data)
    {
        string p = Path.Combine(dir, name);
        File.WriteAllBytes(p, data);
        return (p, data.LongLength);
    }

    [Fact]
    public void SameBytesUnderTwoNames_IsFound_AndTheFirstNameIsKept()
    {
        string dir = Work();
        var a = Write(dir, "b copy.mp4", [1, 2, 3, 4]);
        var b = Write(dir, "a.mp4", [1, 2, 3, 4]);
        var c = Write(dir, "c.mp4", [1, 2, 3, 5]);
        var d = Write(dir, "d.mp4", [9]);
        var dup = Assert.Single(MemeDuplicates.SameContent([a, b, c, d]));
        Assert.Equal(a.Item1, dup.Duplicate);
        Assert.Equal(b.Item1, dup.SameAs);
    }

    [Fact]
    public void EmptyFilesAreNeverCalledDuplicates()
    {
        string dir = Work();
        Assert.Empty(MemeDuplicates.SameContent([Write(dir, "x.mp4", []), Write(dir, "y.mp4", [])]));
    }

    [Fact]
    public void AnUnsplitOriginalBesideItsPortraitOrLandscapeVersion_IsALeftover()
    {
        var left = MemeDuplicates.SplitLeftovers([
            "What the fuck am I doing here (Robert Deniro).mp4",
            "What the fuck am I doing here (Robert Deniro) - Landscape.mp4",
            "What the fuck am I doing here (Robert Deniro) - Portrait.mp4",
            "Countdown - Portrait.mp4",
            "Crying.mp4",
            "Logo.png",
            "Logo - Portrait.mp4"]);
        Assert.Equal("What the fuck am I doing here (Robert Deniro).mp4", Assert.Single(left));
    }

    [Theory]
    [InlineData("meme")]
    [InlineData("build/starter_meme")]
    public void ShippedMemeFolders_HaveNoDuplicatesAndNoLeftoverOriginals(string folder)
    {
        string dir = Path.Combine(AudioTempoFilterBuilderTests.FindRepoRoot(), folder);
        Assert.True(Directory.Exists(dir), dir);
        var files = Directory.GetFiles(dir).Select(f => (f, new FileInfo(f).Length)).ToList();
        var same = MemeDuplicates.SameContent(files);
        Assert.True(same.Count == 0, $"{MemeDuplicates.Tag}: {folder} has the same file twice: " +
            string.Join("; ", same.Select(d => $"'{Path.GetFileName(d.Duplicate)}' = '{Path.GetFileName(d.SameAs)}'")) + ". Keep one.");
        var left = MemeDuplicates.SplitLeftovers(files.Select(f => f.f));
        Assert.True(left.Count == 0, $"{MemeDuplicates.Tag}: {folder} still has the original of a split meme: " +
            string.Join("; ", left) + ". Keep only the ' - Portrait' / ' - Landscape' versions.");
    }
}
