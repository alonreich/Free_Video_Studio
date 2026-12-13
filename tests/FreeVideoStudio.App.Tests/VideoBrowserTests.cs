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
        Assert.Equal("Open Video", VideoBrowserWindow.OpenLabel(VideoBrowserMode.Editor));
        Assert.Equal("Open Video", VideoBrowserWindow.OpenLabel(VideoBrowserMode.Crop));
        Assert.Equal("Add Videos", VideoBrowserWindow.OpenLabel(VideoBrowserMode.Merger));
        Assert.Contains("Add Videos", VideoBrowserWindow.PreviewFailedText(VideoBrowserMode.Merger));
        Assert.DoesNotContain("editor", VideoBrowserWindow.PreviewFailedText(VideoBrowserMode.Crop));
        Assert.Contains("ADD VIDEOS", VideoBrowserWindow.FailureText(VideoBrowserMode.Merger));
        Assert.Contains("Crop Tool", VideoBrowserWindow.FailureText(VideoBrowserMode.Crop));
        Assert.Equal("1 video", VideoBrowserWindow.Count(1, "video"));
        Assert.Equal("3 videos", VideoBrowserWindow.Count(3, "video"));
        Assert.Equal("2 videos selected.", VideoBrowserWindow.SelectionText(VideoBrowserMode.Merger, 2, ["a.mp4", "b.mp4"], false));
        Assert.Equal("Selected: a.mp4", VideoBrowserWindow.SelectionText(VideoBrowserMode.Editor, 1, ["C:\\a.mp4"], false));
        Assert.Contains("newest", VideoBrowserWindow.SelectionText(VideoBrowserMode.Editor, 2, ["C:\\b.mp4"], false));
        Assert.DoesNotContain("(s)", VideoBrowserWindow.SelectionText(VideoBrowserMode.Merger, 1, ["a.mp4"], false));
        string crop = VideoBrowserWindow.SelectionText(VideoBrowserMode.Crop, 2, ["C:\\a.mp4"], false);
        Assert.DoesNotContain("newest", crop);
        Assert.Contains("a.mp4, selected first, will be used", crop);
    }
    private static string Root()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "FreeVideoStudio.sln"))) root = Path.GetDirectoryName(root)!;
        return root;
    }
    private static string Work(string name)
    {
        string folder = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), name);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        return Directory.CreateDirectory(folder).FullName;
    }
    [Fact]
    public void PasteClashOffersAFreeNameAndReportsSkippedFiles()
    {
        string folder = Work("video-browser-clash");
        File.WriteAllText(Path.Combine(folder, "clip.mp4"), "a");
        File.WriteAllText(Path.Combine(folder, "clip (2).mp4"), "b");
        Assert.Equal("clip (3).mp4", VideoBrowserWindow.FreeName(folder, "clip.mp4"));
        Assert.Equal("File already here", VideoBrowserWindow.PromptTitle(VideoBrowserWindow.NamePrompt.Clash));
        Assert.Equal("Rename folder", VideoBrowserWindow.PromptTitle(VideoBrowserWindow.NamePrompt.RenameFolder));
        Assert.Equal("Copied 2 videos here. 1 skipped.", VideoBrowserWindow.PasteResult(2, 1, false));
        Assert.Equal("Moved 1 video here.", VideoBrowserWindow.PasteResult(1, 0, true));
        Assert.Equal("Nothing was pasted. 2 skipped.", VideoBrowserWindow.PasteResult(0, 2, false));
        string actions = File.ReadAllText(Path.Combine(Root(), "src", "FreeVideoStudio.App", "Controls", "VideoBrowserWindow.Actions.cs"));
        Assert.Contains("PromptNameAsync(NamePrompt.Clash", actions);
        Assert.Contains("clash ? \"Skip\" : \"Cancel\"", actions);
    }
    [Fact]
    public async System.Threading.Tasks.Task StoppedCopyRemovesTheUnfinishedFileAndKeepsTheSource()
    {
        string folder = Work("video-browser-transfer");
        string source = Path.Combine(folder, "big.mp4");
        File.WriteAllBytes(source, new byte[4 << 20]);
        string copy = Path.Combine(folder, "copy.mp4");
        await VideoBrowserWindow.TransferAsync(source, copy, false, CancellationToken.None);
        Assert.Equal(new FileInfo(source).Length, new FileInfo(copy).Length);
        string stopped = Path.Combine(folder, "stopped.mp4");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VideoBrowserWindow.TransferAsync(source, stopped, false, new CancellationToken(true)));
        Assert.False(File.Exists(stopped));
        Assert.True(File.Exists(source));
        await Assert.ThrowsAsync<IOException>(() => VideoBrowserWindow.TransferAsync(source, copy, false, CancellationToken.None));
        Assert.True(File.Exists(copy));
        Assert.Contains("unfinished video was removed", VideoBrowserWindow.FailureText(new OperationCanceledException(), false));
        string preview = File.ReadAllText(Path.Combine(Root(), "src", "FreeVideoStudio.App", "Controls", "VideoBrowserWindow.Preview.cs"));
        Assert.Contains("if (_paste != null)", preview);
        Assert.Contains("StopPasteThenCloseAsync", preview);
    }
    [Fact]
    public void TypedFilePathIsRecognisedSoTheBrowserCanSelectIt()
    {
        string folder = Work("video-browser-typed");
        string clip = Path.Combine(folder, "match.mp4");
        File.WriteAllText(clip, "");
        Assert.Equal(clip, VideoBrowserWindow.TypedFile("\"" + clip + "\"", ""));
        Assert.Equal(clip, VideoBrowserWindow.TypedFile("match.mp4", folder));
        Assert.Null(VideoBrowserWindow.TypedFile(folder, ""));
        Assert.Null(VideoBrowserWindow.TypedFile("   ", folder));
        Assert.Null(VideoBrowserWindow.TypedFile("bad|name", folder));
    }
    [Fact]
    public void PreviewVolumeWorksFromTheKeyboard()
    {
        Assert.Equal(65, VideoBrowserWindow.PreviewVolumeStep(60, true));
        Assert.Equal(100, VideoBrowserWindow.PreviewVolumeStep(98, true));
        Assert.Equal(0, VideoBrowserWindow.PreviewVolumeStep(3, false));
        string audio = File.ReadAllText(Path.Combine(Root(), "src", "FreeVideoStudio.App", "Controls", "VideoBrowserWindow.Audio.cs"));
        Assert.Contains("rail.GotFocus += (_, _) => Reveal();", audio);
        Assert.Contains("rail.IsKeyboardFocusWithin", audio);
    }
    [Fact]
    public void BrowserNamesAndKeysMatchAcrossTheThreeApps()
    {
        string app = Path.Combine(Root(), "src", "FreeVideoStudio.App");
        string window = File.ReadAllText(Path.Combine(app, "Controls", "VideoBrowserWindow.cs"));
        Assert.Contains("\"Show in Explorer\"", window);
        Assert.Contains("\"Use Windows picker\"", window);
        Assert.DoesNotContain("\"Windows File Explorer\"", window);
        Assert.DoesNotContain("Open Reference Video", window);
        Assert.Contains("_location.IsFocused && !string.Equals(_location.Text", window);
        Assert.Contains("if (!TryBeginPick(owner)) return [];", window);
        Assert.Contains("EndPick(owner);", window);
        string merger = File.ReadAllText(Path.Combine(app, "VideoMergerWindow.axaml"));
        Assert.Contains("Header=\"Add Videos...\" InputGesture=\"Ctrl+O\"", merger);
        Assert.Contains("Content=\"ADD VIDEOS\"", merger);
        Assert.Contains("Key.O && e.KeyModifiers == Avalonia.Input.KeyModifiers.Control", File.ReadAllText(Path.Combine(app, "VideoMergerWindow.axaml.cs")));
        Assert.Contains("Key.O && e.KeyModifiers == KeyModifiers.Control", File.ReadAllText(Path.Combine(app, "CropToolWindow.axaml.cs")));
    }
    [Fact]
    public void CancelStaysRedOnPurpose()
    {
        string preview = File.ReadAllText(Path.Combine(Root(), "src", "FreeVideoStudio.App", "Controls", "VideoBrowserWindow.Preview.cs"));
        Assert.Contains("var cancel = ActionButton(\"Cancel\"", preview);
        Assert.Contains("cancel.Classes.Add(\"Danger\");", preview);
    }
    [Fact]
    public void MergerAddsDuplicatesWithOneQuestionAndPlainCounts()
    {
        Assert.Equal("2 videos added. 1 skipped.", VideoMergerWindow.AddedText(2, 1));
        Assert.Equal("1 video added.", VideoMergerWindow.AddedText(1, 0));
        string many = VideoMergerWindow.DuplicatesMessage(Enumerable.Range(1, 8).Select(i => $"C:\\v\\clip{i}.mp4").ToArray());
        Assert.StartsWith("8 of these videos are already in the list:", many);
        Assert.Contains("clip6.mp4", many);
        Assert.DoesNotContain("clip7.mp4", many);
        Assert.Contains("…and 2 more", many);
        string source = File.ReadAllText(Path.Combine(Root(), "src", "FreeVideoStudio.App", "VideoMergerWindow.axaml.cs"));
        Assert.DoesNotContain("video file(s) added", source);
        Assert.DoesNotContain("No files selected.", source);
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
    [Fact]
    public void HiddenAndSystemItemsAreNotListed()
    {
        string folder = Directory.CreateDirectory(Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "video-browser-hidden")).FullName;
        var hiddenFolder = Directory.CreateDirectory(Path.Combine(folder, "secret"));
        hiddenFolder.Attributes |= FileAttributes.Hidden;
        string hiddenClip = Path.Combine(folder, "hidden.mp4");
        File.WriteAllText(hiddenClip, "");
        File.SetAttributes(hiddenClip, File.GetAttributes(hiddenClip) | FileAttributes.Hidden);
        File.WriteAllText(Path.Combine(folder, "shown.mp4"), "");
        Directory.CreateDirectory(Path.Combine(folder, "open"));
        var files = VideoBrowser.Read(folder, VideoBrowserMode.Editor, CancellationToken.None);
        Assert.Contains(files, item => item.Name == "shown.mp4");
        Assert.Contains(files, item => item.Name == "open");
        Assert.DoesNotContain(files, item => item.Name is "secret" or "hidden.mp4");
    }
    [Fact]
    public void EveryAppStartsInItsOwnFolderThenTheLastFolderAnotherAppUsed()
    {
        var snapshot = new System.Text.Json.Nodes.JsonObject { ["UploadVideoDirectory"] = "C:\\clips", ["CropToolUploadDirectory"] = "C:\\crop" };
        Assert.Equal(["C:\\clips", "C:\\crop"], VideoBrowser.StartCandidates(snapshot, "MergerUploadDirectory"));
        Assert.Equal(["C:\\crop", "C:\\clips"], VideoBrowser.StartCandidates(snapshot, "CropToolUploadDirectory"));
        Assert.False(string.IsNullOrEmpty(VideoBrowser.StartFolder()));
        string app = Path.Combine(Root(), "src", "FreeVideoStudio.App");
        foreach (string file in new[] { "MainWindow.axaml.cs", "VideoMergerWindow.axaml.cs", "CropToolWindow.axaml.cs" })
        {
            string source = File.ReadAllText(Path.Combine(app, file));
            Assert.Contains("Controls.VideoBrowser.StartFolder,", source);
            Assert.DoesNotContain("private static string VideoBrowserStartFolder()", source);
        }
    }
    [Fact]
    public void ClipsInUseAreMarkedAndCannotBeRenamedCutOrRecycled()
    {
        string[] inUse = ["C:\\v\\a.mp4", "C:\\v\\sub\\b.mp4"];
        VideoBrowserEntry used = new("C:\\v\\A.MP4", false, DateTime.Today, 1);
        VideoBrowserEntry free = new("C:\\v\\c.mp4", false, DateTime.Today, 1);
        VideoBrowserEntry folder = new("C:\\v\\sub", true, DateTime.Today, 0);
        foreach (var action in new[] { VideoBrowserWindow.FileAction.Rename, VideoBrowserWindow.FileAction.Cut, VideoBrowserWindow.FileAction.Delete })
            Assert.Equal(VideoBrowserWindow.InUseText, VideoBrowserWindow.ActionBlock(action, [used], VideoBrowserMode.Merger, inUse));
        Assert.Equal(VideoBrowserWindow.InUseText, VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Rename, [folder], VideoBrowserMode.Editor, inUse));
        Assert.Null(VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Copy, [used], VideoBrowserMode.Merger, inUse));
        Assert.Null(VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Delete, [free], VideoBrowserMode.Merger, inUse));
        Assert.Equal("Added", VideoBrowser.InUseTag(VideoBrowserMode.Merger));
        Assert.Equal("In use", VideoBrowser.InUseTag(VideoBrowserMode.Editor));
        Assert.EndsWith(", added", VideoBrowserWindow.Describe(used, 0, "Added"));
        string app = Path.Combine(Root(), "src", "FreeVideoStudio.App");
        Assert.Contains("VideoQueue.ToArray());", File.ReadAllText(Path.Combine(app, "VideoMergerWindow.axaml.cs")));
        Assert.Contains("[_loadedVideoPath]);", File.ReadAllText(Path.Combine(app, "MainWindow.axaml.cs")));
        Assert.Contains("_videoPath is { } current ? [current] : []);", File.ReadAllText(Path.Combine(app, "CropToolWindow.axaml.cs")));
    }
    [Fact]
    public void MenuGreysOutActionsThatCannotRunAndOffersTheMainAction()
    {
        VideoBrowserEntry clip = new("C:\\v\\a.mp4", false, DateTime.Today, 1);
        VideoBrowserEntry other = new("C:\\v\\b.mp4", false, DateTime.Today, 1);
        VideoBrowserEntry folder = new("C:\\v\\sub", true, DateTime.Today, 0);
        Assert.Equal("Select video files for this action.", VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Delete, [], VideoBrowserMode.Editor, []));
        Assert.Equal("Select video files for this action.", VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Copy, [clip, folder], VideoBrowserMode.Editor, []));
        Assert.Equal("Select one video for this action.", VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Play, [clip, other], VideoBrowserMode.Editor, []));
        Assert.Null(VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Rename, [folder], VideoBrowserMode.Editor, []));
        Assert.Null(VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.NewFolder, [], VideoBrowserMode.Editor, []));
        Assert.Equal("Select a video.", VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Open, [folder], VideoBrowserMode.Merger, []));
        Assert.Null(VideoBrowserWindow.ActionBlock(VideoBrowserWindow.FileAction.Open, [clip, other], VideoBrowserMode.Merger, []));
        string actions = File.ReadAllText(Path.Combine(Root(), "src", "FreeVideoStudio.App", "Controls", "VideoBrowserWindow.Actions.cs"));
        Assert.Contains("menu.Opening +=", actions);
        Assert.Contains("Add(FileAction.Open, OpenLabel(_mode)", actions);
    }
    [Fact]
    public void FileActionsKeepTheSearchScrollAndANearbySelection()
    {
        VideoBrowserEntry a = new("a.mp4", false, DateTime.Today, 1), b = new("b.mp4", false, DateTime.Today, 1), c = new("c.mp4", false, DateTime.Today, 1);
        Assert.Equal("c.mp4", VideoBrowserWindow.NextAfterRemoval([a, b, c], [b]));
        Assert.Equal("b.mp4", VideoBrowserWindow.NextAfterRemoval([a, b, c], [c]));
        Assert.Null(VideoBrowserWindow.NextAfterRemoval([a], [a]));
        string controls = Path.Combine(Root(), "src", "FreeVideoStudio.App", "Controls");
        Assert.Contains("NavigateAsync(folder, keepView: true)", File.ReadAllText(Path.Combine(controls, "VideoBrowserWindow.Actions.cs")));
        Assert.Contains("if (!same) _search.Text = \"\";", File.ReadAllText(Path.Combine(controls, "VideoBrowserWindow.cs")));
    }
    [Fact]
    public void NameBoxExplainsEmptyAndWindowsReservedNames()
    {
        Assert.Equal("Type a name.", VideoBrowserWindow.NameProblem(VideoBrowserWindow.NamePrompt.Rename, "", "a.mp4"));
        Assert.Equal("Windows does not allow this name. Pick another.", VideoBrowserWindow.NameProblem(VideoBrowserWindow.NamePrompt.Rename, "CON.mp4", "a.mp4"));
        Assert.Equal("Windows does not allow this name. Pick another.", VideoBrowserWindow.NameProblem(VideoBrowserWindow.NamePrompt.NewFolder, "lpt3", null));
        Assert.Equal("Windows does not allow this name. Pick another.", VideoBrowserWindow.NameProblem(VideoBrowserWindow.NamePrompt.NewFolder, "clips.", null));
        Assert.Equal("Keep the .mp4 ending.", VideoBrowserWindow.NameProblem(VideoBrowserWindow.NamePrompt.Rename, "b.mkv", "a.mp4"));
        Assert.StartsWith("Use a name without", VideoBrowserWindow.NameProblem(VideoBrowserWindow.NamePrompt.NewFolder, "a?b", null));
        Assert.Null(VideoBrowserWindow.NameProblem(VideoBrowserWindow.NamePrompt.Rename, "console.mp4", "a.mp4"));
    }
    [Fact]
    public void SidebarNamesDrivesFoldersAndUnpinClearly()
    {
        Assert.Equal("Games (D:)", VideoBrowserWindow.DriveLabel("D:\\", "Games", DriveType.Fixed));
        Assert.Equal("Local Disk (C:)", VideoBrowserWindow.DriveLabel("C:\\", "", DriveType.Fixed));
        Assert.Equal("USB Drive (E:)", VideoBrowserWindow.DriveLabel("E:\\", " ", DriveType.Removable));
        Assert.Equal("Removed Clips from Quick access.", VideoBrowserWindow.UnpinnedText("Clips"));
        string controls = Path.Combine(Root(), "src", "FreeVideoStudio.App", "Controls");
        string places = File.ReadAllText(Path.Combine(controls, "VideoBrowserWindow.Places.cs"));
        Assert.Contains("IconButton(unpin, \"Unpin \" + shown, UnpinGeometry);", places);
        Assert.DoesNotContain("Directory.GetLogicalDrives()) places", places);
        string table = File.ReadAllText(Path.Combine(controls, "VideoBrowserWindow.Table.cs"));
        Assert.DoesNotContain("\"▸ \"", table);
        Assert.Contains("Glyph(FolderGeometry)", table);
    }
    [Fact]
    public void SortHeadersSayTheOrderInWords()
    {
        Assert.Equal("Name, sorted A to Z", VideoBrowserWindow.SortName(0, true, false));
        Assert.Equal("Date modified, sorted newest first", VideoBrowserWindow.SortName(1, true, true));
        Assert.Equal("Size, sorted smallest first", VideoBrowserWindow.SortName(2, true, false));
        Assert.Equal("Date created", VideoBrowserWindow.SortName(3, false, false));
    }
}
