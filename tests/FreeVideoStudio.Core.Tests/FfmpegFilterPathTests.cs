using System;
using System.Diagnostics;
using System.IO;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;
namespace FreeVideoStudio.Core.Tests;
public sealed class FfmpegFilterPathTests
{
    [Theory]
    [InlineData(@"C:\Users\User\captions.ass", @"C\:/Users/User/captions.ass")]
    [InlineData(@"C:\Users\O'Neil\a b\x.ass", @"C\:/Users/O\'\''Neil/a b/x.ass")]
    [InlineData(@"D:\clips\it's [1], part;2.png", @"D\:/clips/it\'\''s [1], part;2.png")]
    public void EscapeQuotesTheOptionAndGraphLevels(string path, string expected)
    {
        Assert.Equal(expected, FfmpegFilterPath.Escape(path));
        Assert.Equal("'" + expected + "'", FfmpegFilterPath.Quoted(path));
        Assert.Equal(FfmpegFilterPath.Escape(path), FreezeSoundEffect.FilterPath(path));
    }
    [Fact]
    public void EscapeRejectsNull() => Assert.Throws<ArgumentNullException>(() => FfmpegFilterPath.Escape(null!));
    [Fact]
    public void CanvasTextUsesTheSharedEscaping()
    {
        var text = MergerCanvasText.Filters("[a]", "[b]", new CanvasStripRect(0, 0, 100, 20), @"C:\Users\O'Neil\t.png", "ct");
        Assert.StartsWith("movie=filename=" + FfmpegFilterPath.Quoted(@"C:\Users\O'Neil\t.png") + ":loop=0", text[0]);
    }
    [MediaFact]
    public void SubtitlesFilterOpensAFileUnderAnApostropheFolder()
    {
        string folder = Directory.CreateDirectory(Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "filter-path", "O'Neil dir [1]")).FullName;
        string ass = Path.Combine(folder, "captions.ass");
        File.WriteAllText(ass, "[Script Info]\nScriptType: v4.00+\n\n[Events]\nFormat: Layer, Start, End, Style, Text\n");
        var start = new ProcessStartInfo(MediaFactAttribute.Ffmpeg!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=black:s=64x64:d=0.1",
            "-filter_complex", $"[0:v]subtitles=filename={FfmpegFilterPath.Quoted(ass)}[v]", "-map", "[v]", "-f", "null", "-" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        string error = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(60_000), "FFmpeg did not finish.");
        _ = stdout.Result;
        Assert.True(process.ExitCode == 0, error);
    }
}
