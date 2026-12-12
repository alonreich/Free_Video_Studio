using System;
using System.IO;
using System.Linq;
using System.Threading;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.Testing;
using Xunit;
namespace FreeVideoStudio.App.Tests;
public sealed class VideoBrowserTests
{
    [Fact]
    public void EditorChoosesNewestWhileMergerKeepsOrderAndCropChoosesOne()
    {
        VideoBrowserEntry[] entries = [new("folder", true, DateTime.MaxValue, 0), new("first.mp4", false, DateTime.MinValue, 2),
            new("last.avi", false, DateTime.Today, 1)];
        Assert.Equal(["last.avi"], VideoBrowser.Choose(entries, VideoBrowserMode.Editor));
        Assert.Equal(["first.mp4", "last.avi"], VideoBrowser.Choose(entries, VideoBrowserMode.Merger));
        Assert.Equal(["first.mp4"], VideoBrowser.Choose(entries, VideoBrowserMode.Crop));
    }
    [Fact]
    public void BrowserIncludesFoldersAndSupportedClipsAndCanCancelScanning()
    {
        string folder = Directory.CreateDirectory(Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "video-browser")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        foreach (string file in new[] { "clip.MP4", "clip.webm", "clip.m4v", "music.mp3" }) File.WriteAllText(Path.Combine(folder, file), "");
        foreach (var mode in Enum.GetValues<VideoBrowserMode>())
        {
            var files = VideoBrowser.Read(folder, mode, CancellationToken.None);
            Assert.Contains(files, item => item.Folder && item.Name == "sub");
            Assert.Contains(files, item => item.Name == "clip.MP4");
            Assert.DoesNotContain(files, item => item.Name == "music.mp3");
            Assert.Equal(mode == VideoBrowserMode.Crop, files.Any(item => item.Name == "clip.webm"));
            Assert.Equal(mode == VideoBrowserMode.Crop, files.Any(item => item.Name == "clip.m4v"));
        }
        Assert.Throws<OperationCanceledException>(() => VideoBrowser.Read(folder, VideoBrowserMode.Editor, new CancellationToken(true)));
    }
    [Fact]
    public void SkippedItemsAreCountedAndExplained()
    {
        string folder = Directory.CreateDirectory(Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "video-browser-skips")).FullName;
        File.WriteAllText(Path.Combine(folder, "ok.mp4"), "");
        var files = VideoBrowser.Read(folder, VideoBrowserMode.Editor, CancellationToken.None, out int skipped);
        Assert.Equal(0, skipped);
        Assert.Contains(files, item => item.Name == "ok.mp4");
        Assert.Equal("", VideoBrowser.SkippedNotice(0));
        Assert.Equal("1 item in this folder could not be read.", VideoBrowser.SkippedNotice(1));
        Assert.Equal("3 items in this folder could not be read.", VideoBrowser.SkippedNotice(3));
    }
    [Fact]
    public void ExistingKeepsOnlyFilesThatAreStillThereAndCanBeCancelled()
    {
        string folder = Directory.CreateDirectory(Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "video-browser-existing")).FullName;
        string here = Path.Combine(folder, "here.mp4");
        File.WriteAllText(here, "");
        string gone = Path.Combine(folder, "gone.mp4");
        Assert.Equal([here], VideoBrowser.Existing([here, gone], CancellationToken.None));
        Assert.Throws<OperationCanceledException>(() => VideoBrowser.Existing([here], new CancellationToken(true)));
    }
    [Fact]
    public void BrowserClosesAfterRepeatedPreviewShutdownFailures()
    {
        Assert.False(VideoBrowserWindow.MayCloseAfterFailedPreview(1));
        Assert.True(VideoBrowserWindow.MayCloseAfterFailedPreview(VideoBrowserWindow.MaxPreviewCloseAttempts));
        Assert.True(VideoBrowserWindow.MayCloseAfterFailedPreview(VideoBrowserWindow.MaxPreviewCloseAttempts + 1));
    }
    [Fact]
    public void BrowserSourceKeepsFileChecksAndCloseWorkOffTheUiThread()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "FreeVideoStudio.sln"))) root = Path.GetDirectoryName(root)!;
        string controls = Path.Combine(root, "src", "FreeVideoStudio.App", "Controls");
        string window = File.ReadAllText(Path.Combine(controls, "VideoBrowserWindow.cs"));
        string preview = File.ReadAllText(Path.Combine(controls, "VideoBrowserWindow.Preview.cs"));
        Assert.DoesNotContain("async void", window + preview);
        Assert.DoesNotContain("paths.Any(path => !File.Exists(path))", window);
        Assert.DoesNotContain("Directory.Exists(_folder) ?", window);
        Assert.Contains("Task.Run(() => VideoBrowser.Existing(", window);
    }
    [Fact]
    public void DatesShowTheTimeAndRowsDescribeThemselvesForScreenReaders()
    {
        var when = new DateTime(2026, 12, 12, 19, 40, 0, DateTimeKind.Utc);
        string local = when.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        Assert.EndsWith(local, VideoBrowserWindow.FormatDate(when, 0));
        Assert.EndsWith(local, VideoBrowserWindow.FormatDate(when, 1));
        Assert.Contains("December", VideoBrowserWindow.FormatDate(when, 2));
        Assert.Equal(when.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture), VideoBrowserWindow.FormatDate(when, 3));
        Assert.Equal(4, VideoBrowserWindow.DateFormats.Length);
        Assert.StartsWith($"Video, match.mp4, {2d:N1} GB, modified ", VideoBrowserWindow.Describe(new("C:\\v\\match.mp4", false, when, 2147483648), 0));
        Assert.StartsWith("Folder, clips, modified ", VideoBrowserWindow.Describe(new("C:\\v\\clips", true, when, 0), 0));
        Assert.Equal($"{1.5:N1} MB", VideoBrowserWindow.FormatSize(1572864));
    }
    [Fact]
    public void EmptyFoldersAndSearchesSayWhyNothingIsListed()
    {
        Assert.StartsWith("No videos in this folder.", VideoBrowserWindow.EmptyText(VideoBrowserMode.Editor, "", false));
        Assert.Contains("MP4, MKV, AVI, MOV", VideoBrowserWindow.EmptyText(VideoBrowserMode.Editor, "", false));
        Assert.Contains("WEBM, M4V", VideoBrowserWindow.EmptyText(VideoBrowserMode.Crop, "", true));
        Assert.Contains("subfolder", VideoBrowserWindow.EmptyText(VideoBrowserMode.Editor, "", true));
        Assert.StartsWith("No videos match \u201cboss\u201d.", VideoBrowserWindow.EmptyText(VideoBrowserMode.Merger, "boss", false));
    }
    [Fact]
    public void WordingNamesTheRealButtonAndCountsCorrectly()
    {
        Assert.Equal("Select File", VideoBrowserWindow.OpenLabel(VideoBrowserMode.Editor));
        Assert.Equal("Select File", VideoBrowserWindow.OpenLabel(VideoBrowserMode.Crop));
        Assert.Equal("Add Videos", VideoBrowserWindow.OpenLabel(VideoBrowserMode.Merger));
        Assert.Contains("Add Videos", VideoBrowserWindow.PreviewFailedText(VideoBrowserMode.Merger));
        Assert.DoesNotContain("editor", VideoBrowserWindow.PreviewFailedText(VideoBrowserMode.Crop));
        Assert.Contains("ADD VIDEO", VideoBrowserWindow.FailureText(VideoBrowserMode.Merger));
        Assert.Contains("Crop Tool", VideoBrowserWindow.FailureText(VideoBrowserMode.Crop));
        Assert.Equal("1 video", VideoBrowserWindow.Count(1, "video"));
        Assert.Equal("3 videos", VideoBrowserWindow.Count(3, "video"));
        Assert.Equal("2 videos selected.", VideoBrowserWindow.SelectionText(VideoBrowserMode.Merger, 2, ["a.mp4", "b.mp4"], false));
        Assert.Equal("Selected: a.mp4", VideoBrowserWindow.SelectionText(VideoBrowserMode.Editor, 1, ["C:\\a.mp4"], false));
        Assert.Contains("newest", VideoBrowserWindow.SelectionText(VideoBrowserMode.Editor, 2, ["C:\\b.mp4"], false));
        Assert.DoesNotContain("(s)", VideoBrowserWindow.SelectionText(VideoBrowserMode.Merger, 1, ["a.mp4"], false));
    }
    [Fact]
    public void FileActionErrorsNameTheRealCause()
    {
        Assert.Contains("read-only", VideoBrowserWindow.FailureText(new UnauthorizedAccessException(), false));
        Assert.Contains("another program", VideoBrowserWindow.FailureText(new IOException("locked", unchecked((int)0x80070020)), false));
        Assert.Contains("free space", VideoBrowserWindow.FailureText(new IOException("full", unchecked((int)0x80070070)), false));
        Assert.Contains("no longer there", VideoBrowserWindow.FailureText(new FileNotFoundException(), false));
        Assert.Contains("Recycle Bin", VideoBrowserWindow.FailureText(new IOException("x"), true));
    }
    [Fact]
    public void BrowserSourceUsesThemeTokensAndSharedWindowParts()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "FreeVideoStudio.sln"))) root = Path.GetDirectoryName(root)!;
        string controls = Path.Combine(root, "src", "FreeVideoStudio.App", "Controls");
        string all = string.Concat(Directory.GetFiles(controls, "VideoBrowserWindow*.cs").Select(File.ReadAllText));
        Assert.DoesNotContain("DodgerBlue", all);
        Assert.DoesNotContain("Color.FromArgb", all);
        Assert.Contains("WindowResizeGrip.Attach(this", all);
        Assert.Contains("ExtendClientAreaToDecorationsHint = true", all);
        Assert.DoesNotContain("BeginResizeDrag", all);
        Assert.DoesNotContain("ActionButton(\"Go\"", all);
    }
}
