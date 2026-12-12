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
}
