using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Testing;
using SkiaSharp;
using Xunit;
namespace FreeVideoStudio.App.Tests;
public sealed class VideoBrowserPictureTests
{
    [Theory]
    [InlineData(0, "23/09/2026 00:15")]
    [InlineData(1, "09/23/2026 00:15")]
    [InlineData(2, "23 September 2026 00:15")]
    public void DatesUseTheChosenLocalFormat(int format, string expected)
    {
        var local = new DateTime(2026, 9, 23, 0, 15, 0, DateTimeKind.Local);
        Assert.Equal(expected, VideoBrowserWindow.FormatDate(local.ToUniversalTime(), format));
    }
    [AvaloniaFact]
    public void DragAndModifierClicksSelectExpectedFiles()
    {
        var entries = Enumerable.Range(0, 5).Select(i => new VideoBrowserEntry($"{i}.mp4", false, DateTime.UnixEpoch, 4)).ToArray();
        var list = new ListBox { ItemsSource = entries, SelectionMode = SelectionMode.Multiple };
        var grid = new Grid { RowDefinitions = new("0,0,*") };
        grid.Children.Add(list);
        Grid.SetRow(list, 2);
        VideoBrowserWindow.InstallMarquee(grid, list);
        var window = new Window { Content = grid, Width = 500, Height = 360 };
        window.Show();
        try
        {
            Point At(int index) => list.ContainerFromIndex(index)!.TranslatePoint(new Point(30, 10), window)!.Value;
            void Click(int index, RawInputModifiers keys)
            {
                window.MouseDown(At(index), MouseButton.Left, keys);
                window.MouseUp(At(index), MouseButton.Left, keys);
            }
            Click(0, RawInputModifiers.None);
            Click(2, RawInputModifiers.Control);
            Assert.Equal([entries[0], entries[2]], list.SelectedItems!.Cast<VideoBrowserEntry>());
            Click(2, RawInputModifiers.Control);
            Assert.Equal(entries[0], Assert.Single(list.SelectedItems!.Cast<VideoBrowserEntry>()));
            Click(1, RawInputModifiers.None);
            Click(4, RawInputModifiers.Shift);
            Assert.Equal(entries[1..], list.SelectedItems!.Cast<VideoBrowserEntry>());
            window.MouseDown(At(0), MouseButton.Left);
            var end = At(2).WithX(140);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(entries[..3], list.SelectedItems!.Cast<VideoBrowserEntry>());
            Assert.Equal([entries[0], entries[2]], VideoBrowserWindow.MarqueeSelection(entries[..2], entries[1..3], true));
            Assert.Equal(entries[..3], VideoBrowserWindow.MarqueeSelection(entries[..2], entries[1..3], false));
        }
        finally { window.Close(); }
    }
    [Fact]
    public void SkipCloudDownloadsAndRejectBlackFrames()
    {
        Assert.True(VideoBrowserPictures.NeedsDownload(FileAttributes.Offline));
        Assert.True(VideoBrowserPictures.NeedsDownload((FileAttributes)0x40000));
        Assert.True(VideoBrowserPictures.NeedsDownload((FileAttributes)0x400000));
        Assert.False(VideoBrowserPictures.NeedsDownload(FileAttributes.Archive));
        using var bitmap = new SKBitmap(80, 80);
        bitmap.Erase(SKColors.Black);
        bitmap.SetPixel(4, 4, SKColors.White);
        Assert.True(VideoBrowserPictures.IsBlack(bitmap));
        bitmap.Erase(SKColors.Red);
        Assert.False(VideoBrowserPictures.IsBlack(bitmap));
    }
    [Fact]
    public async Task CachedImagesExpireAndPruneInAnIsolatedDirectory()
    {
        var paths = new ApplicationPaths(Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), Guid.NewGuid().ToString("N")));
        Assert.Equal(Path.Combine(paths.PreferencesDirectory, "cache", "browser"), paths.VideoBrowserCacheDirectory);
        Assert.Equal(500_000_000, VideoBrowserPictures.MaxBytes);
        var cache = new LaneDiskStore(paths.VideoBrowserCacheDirectory, 5, 1000);
        var item = new VideoBrowserEntry("clip.mp4", false, DateTime.UnixEpoch, 1);
        string key = VideoBrowserPictures.Key(item);
        Assert.NotEqual(key, VideoBrowserPictures.Key(item with { Size = 2 }));
        Assert.NotEqual(key, VideoBrowserPictures.Key(item with { Modified = DateTime.UnixEpoch.AddSeconds(1) }));
        for (int i = 0; i < 50; i++) cache.Write(key + i, ".jpg", new byte[230]);
        await cache.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var files = new DirectoryInfo(paths.VideoBrowserCacheDirectory).GetFiles();
        Assert.InRange(files.Length, 1, 5);
        Assert.InRange(files.Sum(f => f.Length), 1, 1000);
        Assert.DoesNotContain(files, f => f.Extension == ".tmp");
    }
    [Fact]
    public void PreviewStartsTwoThirdsInByDefaultAndTheStillComesFromTheSameSpot()
    {
        Assert.Equal(PreviewStartPoint.TwoThirds, new AppSettings().BrowserPreviewStart);
        Assert.Equal(PreviewStartPoint.TwoThirds, PreviewStartPoints.Default);
        Assert.Equal("66.667%", PreviewStartPoints.MpvStart(PreviewStartPoint.TwoThirds));
        Assert.Equal("50%", PreviewStartPoints.MpvStart(PreviewStartPoint.Middle));
        Assert.Equal("33.333%", PreviewStartPoints.MpvStart(PreviewStartPoint.OneThird));
        Assert.Equal(PreviewStartPoint.TwoThirds, PreviewStartPoints.Normalize((PreviewStartPoint)42));
        Assert.Equal(["60", "62", "58", "1", "0"], VideoBrowserPictures.Seeks(90, PreviewStartPoint.TwoThirds));
        Assert.Equal("45", VideoBrowserPictures.Seeks(90, PreviewStartPoint.Middle)[0]);
        Assert.Equal("30", VideoBrowserPictures.Seeks(90, PreviewStartPoint.OneThird)[0]);
        Assert.Equal(["1", "0", "3"], VideoBrowserPictures.Seeks(0, PreviewStartPoint.TwoThirds));
        var item = new VideoBrowserEntry("clip.mp4", false, DateTime.UnixEpoch, 1);
        var before = VideoBrowserPictures.StartPoint;
        try
        {
            VideoBrowserPictures.StartPoint = PreviewStartPoint.TwoThirds;
            string late = VideoBrowserPictures.Key(item);
            VideoBrowserPictures.StartPoint = PreviewStartPoint.OneThird;
            Assert.NotEqual(late, VideoBrowserPictures.Key(item));
        }
        finally { VideoBrowserPictures.StartPoint = before; }
        string preview = File.ReadAllText(Path.Combine(Root(), "src", "FreeVideoStudio.App", "Controls", "VideoBrowserWindow.Preview.cs"));
        Assert.Contains("LoadFileFromAsync(path, FreeVideoStudio.App.Infrastructure.PreviewStartPoints.MpvStart(VideoBrowserPictures.StartPoint))", preview);
    }
    [Fact]
    public void PreviewStartIsASavedSettingWithThreeClearChoices()
    {
        var vm = new FreeVideoStudio.App.ViewModels.SettingsViewModel(new AppSettings(), "", Array.Empty<string>());
        Assert.Equal(3, vm.PreviewStartLabels.Count);
        Assert.Equal(2, vm.PreviewStartIndex);
        Assert.Contains("recommended", vm.PreviewStartLabels[2]);
        vm.PreviewStartIndex = 1;
        var saved = new AppSettings();
        vm.WriteTo(saved);
        Assert.Equal(PreviewStartPoint.Middle, saved.BrowserPreviewStart);
        string xaml = File.ReadAllText(Path.Combine(Root(), "src", "FreeVideoStudio.App", "Controls", "SettingsWindow.axaml"));
        Assert.Contains("Vm.PreviewStartIndex", xaml);
    }
    private static string Root()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "FreeVideoStudio.sln"))) root = Path.GetDirectoryName(root)!;
        return root;
    }
}
