using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FreeVideoStudio.App.Controls;
using Xunit;
namespace FreeVideoStudio.App.Tests;
public sealed class VideoBrowserAudit3Tests
{
    [Fact]
    public void BrowserTitleBarDragsTheWindow()
    {
        Assert.Contains("DialogFit.AttachTitleDrag(this);", Source("Controls", "VideoBrowserWindow.cs"));
    }
    [Fact]
    public void TypedPathErrorsKeepTheTextAndExplain()
    {
        Assert.StartsWith("Folder not found. Fix the path", VideoBrowserWindow.NavigateFailText(new DirectoryNotFoundException(), true));
        Assert.Equal("This folder is no longer there. Choose another folder.", VideoBrowserWindow.NavigateFailText(new DirectoryNotFoundException(), false));
        Assert.Contains("did not allow", VideoBrowserWindow.NavigateFailText(new UnauthorizedAccessException(), true));
        string window = Source("Controls", "VideoBrowserWindow.cs");
        Assert.Contains("NavigateAsync(typed, typed: true)", window);
        Assert.Contains("if (!typed) { _location.Text = _folder; return; }", window);
    }
    [Fact]
    public void SlowFoldersSayTheyAreLoading()
    {
        Assert.Equal("Loading Highlights…", VideoBrowserWindow.LoadingText(@"C:\Videos\Highlights\"));
        Assert.Equal(@"Loading D:\…", VideoBrowserWindow.LoadingText(@"D:\"));
        string window = Source("Controls", "VideoBrowserWindow.cs");
        Assert.Contains("ShowLoadingLaterAsync(request, path)", window);
        Assert.Contains("if (_navigation != null) { _status.Text = StillLoadingText; return; }", window);
        Assert.Contains("if (_navigation != null) { _status.Text = StillLoadingText; return; }", Source("Controls", "VideoBrowserWindow.Actions.cs"));
    }
    [Fact]
    public void PickingTheOpenClipKeepsTheWork()
    {
        Assert.True(VideoBrowser.IsOpen(@"C:\v\Clip.mp4", @"c:\V\clip.MP4"));
        Assert.False(VideoBrowser.IsOpen(@"C:\v\a.mp4", @"C:\v\b.mp4"));
        Assert.False(VideoBrowser.IsOpen(@"C:\v\a.mp4", ""));
        Assert.False(VideoBrowser.IsOpen(@"C:\v\a.mp4", null));
        Assert.Contains("VideoBrowser.IsOpen(files[0], _loadedVideoPath)", Source("MainWindow.axaml.cs"));
        Assert.Contains("VideoBrowser.IsOpen(files[0], _videoPath)", Source("CropToolWindow.axaml.cs"));
    }
    [Fact]
    public void DeleteIsBlockedWhereTheRecycleBinCannotWork()
    {
        VideoBrowserEntry clip = new(@"E:\clips\a.mp4", false, DateTime.Today, 1);
        Assert.Equal(VideoBrowserWindow.RecycleOnlyText, VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Delete, [clip], VideoBrowserMode.Editor, [], recyclable: false));
        Assert.Null(VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Copy, [clip], VideoBrowserMode.Editor, [], recyclable: false));
        Assert.Null(VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Delete, [clip], VideoBrowserMode.Editor, [], recyclable: true));
        Assert.False(VideoBrowser.Recyclable(@"\\server\share\clips"));
        string system = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Equal(new DriveInfo(Path.GetPathRoot(system)!).DriveType == DriveType.Fixed, VideoBrowser.Recyclable(system));
    }
    [Fact]
    public void EditorPreviewsTheClipOpenWillUse()
    {
        VideoBrowserEntry old = new(@"C:\v\old.mp4", false, new DateTime(2020, 1, 1), 1);
        VideoBrowserEntry fresh = new(@"C:\v\new.mp4", false, new DateTime(2026, 1, 1), 1);
        VideoBrowserEntry[] selection = [old, fresh];
        Assert.Same(fresh, VideoBrowserWindow.PreviewEntry(selection, VideoBrowser.Choose(selection, VideoBrowserMode.Editor), VideoBrowserMode.Editor));
        Assert.Same(old, VideoBrowserWindow.PreviewEntry(selection, VideoBrowser.Choose(selection, VideoBrowserMode.Crop), VideoBrowserMode.Crop));
        Assert.Same(old, VideoBrowserWindow.PreviewEntry(selection, VideoBrowser.Choose(selection, VideoBrowserMode.Merger), VideoBrowserMode.Merger));
        Assert.Null(VideoBrowserWindow.PreviewEntry([], [], VideoBrowserMode.Editor));
    }
    [Fact]
    public void PreviewKeysAndPlayButtonName()
    {
        Assert.Equal("Play", VideoBrowserWindow.PlayName(true));
        Assert.Equal("Pause", VideoBrowserWindow.PlayName(false));
        string window = Source("Controls", "VideoBrowserWindow.cs");
        Assert.Contains("(KeyModifiers.None, Key.Space) when !typing && _files.IsKeyboardFocusWithin => TogglePlayAsync", window);
        Assert.Contains("(KeyModifiers.Shift, Key.Left) when !typing && _files.IsKeyboardFocusWithin => () => SeekAsync(-20)", window);
        Assert.Contains("(KeyModifiers.Shift, Key.Right) when !typing && _files.IsKeyboardFocusWithin => () => SeekAsync(20)", window);
        Assert.Contains("AutomationProperties.SetName(toggle, PlayName(paused))", Source("Controls", "VideoBrowserWindow.Preview.cs"));
    }
    [Fact]
    public void GoneFileKeepsTheSearch()
    {
        Assert.Contains("await NavigateAsync(_folder, keepView: true); _status.Text = \"A selected file is gone.", Source("Controls", "VideoBrowserWindow.cs"));
    }
    [Fact]
    public void SidebarMarksTheCurrentPlace()
    {
        Assert.True(VideoBrowserWindow.SamePlace(@"C:\Videos\", @"c:\videos"));
        Assert.True(VideoBrowserWindow.SamePlace(@"D:\", @"D:\"));
        Assert.False(VideoBrowserWindow.SamePlace(@"C:\Videos", @"C:\Videos\Clips"));
        Assert.False(VideoBrowserWindow.SamePlace("", ""));
        Assert.Contains("SetItemStatus(link, current ? \"Current folder\" : null)", Source("Controls", "VideoBrowserWindow.Places.cs"));
    }
    [Fact]
    public void OnePasteClashAnswerCanCoverTheRest()
    {
        Assert.Null(VideoBrowserWindow.ClashRule(false, "a (2).mp4"));
        Assert.True(VideoBrowserWindow.ClashRule(true, "a (2).mp4"));
        Assert.False(VideoBrowserWindow.ClashRule(true, null));
        Assert.Contains("Do the same for the rest", Source("Controls", "VideoBrowserWindow.Actions.cs"));
    }
    [AvaloniaFact]
    public void SelectedItemsKeepClickOrderSoCropUsesTheFirstClicked()
    {
        var list = new ListBox { SelectionMode = SelectionMode.Multiple, ItemsSource = new[] { "a", "b", "c" } };
        list.Selection.Select(2);
        list.Selection.Select(0);
        string[] order = list.SelectedItems!.OfType<string>().ToArray();
        Assert.Equal(["c", "a"], order);
        Assert.Contains("c.mp4, selected first, will be used", VideoBrowserWindow.SelectionText(VideoBrowserMode.Crop, 2, [$@"C:\{order[0]}.mp4"], false));
    }
    [Fact]
    public void CancellingTheWindowsPickerReturnsToTheBrowser()
    {
        Assert.True(VideoBrowserWindow.ReturnToBrowser(true, []));
        Assert.False(VideoBrowserWindow.ReturnToBrowser(true, [@"C:\a.mp4"]));
        Assert.False(VideoBrowserWindow.ReturnToBrowser(false, []));
    }
    [Fact]
    public void PinChangesMergeWithOtherOpenBrowsers()
    {
        string saved = "v1\nC:\\A\nC:\\B";
        Assert.Equal([@"C:\A", @"C:\B", @"C:\C"], VideoBrowserWindow.MergePins(saved, [@"C:\A"], @"C:\C", true));
        Assert.Equal([@"C:\A"], VideoBrowserWindow.MergePins(saved, [@"C:\A", @"C:\B", @"C:\X"], @"c:\b", false));
        Assert.Equal([@"C:\X", @"C:\C"], VideoBrowserWindow.MergePins("", [@"C:\X"], @"C:\C", true));
        Assert.Single(VideoBrowserWindow.MergePins(saved, [], @"c:\a", true), pin => pin.Equals(@"C:\A", StringComparison.OrdinalIgnoreCase));
    }
    private static string Source(params string[] parts) =>
        File.ReadAllText(Path.Combine([Root(), "src", "FreeVideoStudio.App", .. parts]));
    private static string Root()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "FreeVideoStudio.sln"))) root = Path.GetDirectoryName(root)!;
        return root;
    }
}
