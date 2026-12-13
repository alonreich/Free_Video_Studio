using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Infrastructure;
namespace FreeVideoStudio.App.Controls;
internal sealed partial class VideoBrowserWindow
{
    internal enum FileAction { Open, Play, Cut, Copy, Paste, Rename, NewFolder, Delete }
    internal enum NamePrompt { Rename, RenameFolder, NewFolder, Clash }
    private string[] _cut = [];
    private bool _busy;
    private CancellationTokenSource? _paste;
    private sealed class ActionMessage(string text) : Exception(text);
    internal static string FailureText(Exception ex, bool delete) => ex switch
    {
        ActionMessage message => message.Message,
        OperationCanceledException => "Copying was stopped. The unfinished video was removed. Videos copied before stay.",
        UnauthorizedAccessException => "Windows did not allow this here. The file or folder may be read-only.",
        FileNotFoundException or DirectoryNotFoundException => "The file is no longer there. The list has been refreshed.",
        IOException io when (io.HResult & 0xFFFF) is 32 or 33 => "The video is open in another program. Close it and try again.",
        IOException io when (io.HResult & 0xFFFF) is 39 or 112 => "There is not enough free space here.",
        _ when delete => "Could not move every video to the Recycle Bin. Close open videos and try again. Only videos on this PC's own drives can be recycled.",
        _ => "Could not finish. Check the file and the folder, then try again."
    };
    internal const string InUseText = "This video is in use in the app. Close it there first.";
    internal const string RecycleOnlyText = "Only videos on this PC's own drives can go to the Recycle Bin. Use File Explorer here.";
    private bool _recyclable = true;
    private bool _clashForRest;
    internal static string? ActionBlock(FileAction action, VideoBrowserEntry[] selection, VideoBrowserMode mode, IReadOnlyCollection<string> inUse, bool recyclable = true)
    {
        if (action == FileAction.Open) return VideoBrowser.Choose(selection, mode).Length > 0 ? null : "Select a video.";
        if (action is FileAction.NewFolder or FileAction.Paste) return null;
        bool folderRename = action == FileAction.Rename && selection is [{ Folder: true }];
        int videos = selection.Count(item => !item.Folder);
        if (!folderRename && (videos == 0 || videos != selection.Length)) return "Select video files for this action.";
        if (!folderRename && action is FileAction.Play or FileAction.Rename && videos != 1) return "Select one video for this action.";
        if (action == FileAction.Delete && !recyclable) return RecycleOnlyText;
        if (action is FileAction.Rename or FileAction.Cut or FileAction.Delete && selection.Any(item => VideoBrowser.Uses(inUse, item.Path, item.Folder))) return InUseText;
        return null;
    }
    private void InstallFileActions()
    {
        var menu = new ContextMenu();
        List<(FileAction Action, MenuItem Item)> items = [];
        void Add(FileAction action, string text, string geometry)
        {
            string[] parts = text.Split("    ");
            var item = new MenuItem { Header = parts[0], Icon = Glyph(geometry, action == FileAction.Delete) };
            if (parts.Length > 1) item.InputGesture = KeyGesture.Parse(parts[1]);
            if (action == FileAction.Open) item.FontWeight = Avalonia.Media.FontWeight.SemiBold;
            ToolTip.SetShowOnDisabled(item, true);
            item.Click += async (_, _) => await RunActionAsync(action);
            menu.Items.Add(item);
            items.Add((action, item));
        }
        Add(FileAction.Open, OpenLabel(_mode) + "    Enter", "M1 4H9L11 7H23V20H1Z M9 10L16 13.5 9 17Z");
        menu.Opening += (_, _) =>
        {
            var selection = Selected();
            foreach (var (action, item) in items)
            {
                string? reason = action == FileAction.Open && (_checking || _navigation != null) ? StillLoadingText : ActionBlock(action, selection, _mode, _inUse, _recyclable);
                item.IsEnabled = reason == null;
                ToolTip.SetTip(item, reason);
                if (action == FileAction.Paste) UpdatePasteItemAsync(item).Forget("The paste menu item could not check the clipboard.");
            }
        };
        Add(FileAction.Play, "Play in default player", "M3 1L20 11 3 21Z");
        Add(FileAction.Cut, "Cut    Ctrl+X", "M1 1L21 20H17L1 5Z M21 1L1 20H5L21 5Z M5 14A4 4 0 1 0 5 22A4 4 0 1 0 5 14 M17 14A4 4 0 1 0 17 22A4 4 0 1 0 17 14");
        Add(FileAction.Copy, "Copy    Ctrl+C", "M0 0H15V4H3V17H0Z M6 6H21V22H6Z M8 8V20H19V8Z");
        Add(FileAction.Paste, "Paste    Ctrl+V", "M5 2H8V0H14V2H19V22H3V2Z M5 5V20H17V5H14V7H8V5Z");
        Add(FileAction.Rename, "Rename    F2", "M1 16L15 2 20 7 6 21 0 22Z M17 0L22 5 21 6 16 1Z");
        Add(FileAction.NewFolder, "New folder", "M0 3H8L11 6H23V21H0Z M10 9V12H7V15H10V18H13V15H16V12H13V9Z");
        Add(FileAction.Delete, "Delete    Delete", "M2 3H8V0H14V3H20V5H2Z M4 7H18L17 22H5Z M8 9V19H10V9Z M12 9V19H14V9Z");
        _files.ContextMenu = menu;
        _files.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(_files).Properties.IsRightButtonPressed) return;
            if (RowAt(e.Source)?.DataContext is VideoBrowserEntry entry)
            {
                if (!Selected().Contains(entry)) _files.SelectedItem = entry;
            }
            else _files.SelectedItem = null;
        }, RoutingStrategies.Tunnel);
        _files.AddHandler(KeyDownEvent, async (_, e) =>
        {
            FileAction? action = (e.KeyModifiers, e.Key) switch
            {
                (KeyModifiers.None, Key.F2) => FileAction.Rename,
                (KeyModifiers.None, Key.Delete) => FileAction.Delete,
                (KeyModifiers.Control, Key.C) => FileAction.Copy,
                (KeyModifiers.Control, Key.X) => FileAction.Cut,
                (KeyModifiers.Control, Key.V) => FileAction.Paste,
                _ => null
            };
            if (action == null) return;
            e.Handled = true;
            await RunActionAsync(action.Value);
        }, RoutingStrategies.Tunnel);
    }
    private async Task UpdatePasteItemAsync(MenuItem item)
    {
        var files = Clipboard == null ? null : await Clipboard.TryGetFilesAsync();
        bool any = files?.OfType<IStorageFile>().Select(file => file.TryGetLocalPath()).OfType<string>().Any(path => VideoBrowser.Supports(path, _mode)) == true;
        item.IsEnabled = any;
        ToolTip.SetTip(item, any ? null : "Nothing to paste. Copy or cut a video first.");
    }
    private async Task RunActionAsync(FileAction action)
    {
        if (action == FileAction.Open) { await ActivateAsync(); return; }
        if (_busy) { _status.Text = "Still working on the last file action…"; return; }
        if (_navigation != null) { _status.Text = StillLoadingText; return; }
        if (_checking || _folder.Length == 0) return;
        var selection = Selected();
        string[] paths = selection.Where(item => !item.Folder).Select(item => item.Path).ToArray();
        bool folderRename = action == FileAction.Rename && selection is [{ Folder: true }];
        if (ActionBlock(action, selection, _mode, _inUse, _recyclable) is { } block)
        {
            _status.Text = block;
            return;
        }
        _busy = true;
        string folder = _folder;
        try
        {
            if (action == FileAction.Play)
            {
                await Task.Run(() => Process.Start(new ProcessStartInfo(paths[0]) { UseShellExecute = true })?.Dispose());
                return;
            }
            if (action is FileAction.Cut or FileAction.Copy)
            {
                var data = new DataTransfer();
                foreach (string path in paths)
                {
                    var file = await StorageProvider.TryGetFileFromPathAsync(new Uri(path)) ?? throw new FileNotFoundException();
                    data.Add(DataTransferItem.CreateFile(file));
                }
                await Clipboard!.SetDataAsync(data);
                _cut = action == FileAction.Cut ? paths : [];
                _status.Text = $"{(action == FileAction.Cut ? "Cut" : "Copied")} {Count(paths.Length, "video")}. Open a folder and press Ctrl+V to paste.";
                return;
            }
            if (action == FileAction.Delete && paths.Length > 1 && !await ConfirmDialogWindow.AskAsync(this,
                $"Move {paths.Length} videos to the Recycle Bin?",
                "Delete videos", "Move to Recycle Bin", "Cancel", true)) return;
            string? destination = null;
            if (action is FileAction.Rename or FileAction.NewFolder)
            {
                NamePrompt kind = action == FileAction.NewFolder ? NamePrompt.NewFolder : folderRename ? NamePrompt.RenameFolder : NamePrompt.Rename;
                string? current = action == FileAction.NewFolder ? null : Path.GetFileName(Path.TrimEndingDirectorySeparator(folderRename ? selection[0].Path : paths[0]));
                string? name = await PromptNameAsync(kind, current, folder);
                if (name == null) return;
                destination = Path.Combine(folder, name);
            }
            using var pause = VideoBrowserPictures.Pause();
            QueuePreview(null);
            await VideoBrowserPictures.WhenStoppedAsync().WaitAsync(TimeSpan.FromSeconds(4));
            await _playerGate.WaitAsync();
            _playerGate.Release();
            if (_closing || _closed) return;
            string done = "";
            if (action == FileAction.Delete)
            {
                _selectAfter = NextAfterRemoval(_files.ItemsSource as VideoBrowserEntry[] ?? [], selection);
                nint handle = this.TryGetPlatformHandle()!.Handle;
                if (!await VideoBrowserShell.OnSta(() => VideoBrowserShell.Recycle(selection, handle)))
                    throw new ActionMessage("Recycling was stopped. Check the list for what is left.");
                done = paths.Length == 1 ? $"Moved {Path.GetFileName(paths[0])} to the Recycle Bin." : $"Moved {paths.Length} videos to the Recycle Bin.";
            }
            else if (action == FileAction.Rename)
            {
                if (folderRename) await Task.Run(() => Directory.Move(selection[0].Path, destination!));
                else await Task.Run(() => File.Move(paths[0], destination!));
                done = $"Renamed to {Path.GetFileName(destination)}.";
                _selectAfter = destination;
            }
            else if (action == FileAction.NewFolder)
            {
                await Task.Run(() => Directory.CreateDirectory(destination!));
                done = $"Created the folder {Path.GetFileName(destination)}.";
                _selectAfter = destination;
            }
            else if (action == FileAction.Paste)
            {
                _paste = new CancellationTokenSource();
                try { done = await PasteAsync(folder, _paste.Token); }
                finally { _paste.Dispose(); _paste = null; }
            }
            _notice = done;
            if (!_closing && !_closed && folder == _folder) await NavigateAsync(folder, keepView: true);
        }
        catch (Exception ex)
        {
            if (ex is not (ActionMessage or OperationCanceledException)) RuntimeLog.Swallowed(ex);
            _notice = "";
            _selectAfter = null;
            if (!_closing && !_closed && folder == _folder) await NavigateAsync(folder, keepView: true);
            _status.Text = FailureText(ex, action == FileAction.Delete);
        }
        finally { _busy = false; }
    }
    private async Task<string> PasteAsync(string folder, CancellationToken token)
    {
        var items = await Clipboard!.TryGetFilesAsync();
        string[] paths = items?.OfType<IStorageFile>().Select(file => file.TryGetLocalPath()).OfType<string>().Where(path => VideoBrowser.Supports(path, _mode)).ToArray() ?? [];
        if (paths.Length == 0) throw new ActionMessage("Nothing to paste. Copy or cut a video first.");
        bool move = paths.SequenceEqual(_cut, StringComparer.OrdinalIgnoreCase);
        int done = 0;
        int skipped = 0;
        bool? forRest = null;
        for (int i = 0; i < paths.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            string source = paths[i];
            string target = Path.Combine(folder, Path.GetFileName(source));
            if (move && string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }
            if (await Task.Run(() => File.Exists(target) || Directory.Exists(target)))
            {
                string? name;
                if (forRest == null)
                {
                    name = await PromptNameAsync(NamePrompt.Clash, Path.GetFileName(source), folder, paths.Length - i - 1);
                    forRest = ClashRule(_clashForRest, name);
                }
                else name = forRest.Value ? await Task.Run(() => FreeName(folder, Path.GetFileName(source))) : null;
                if (name == null) { skipped++; continue; }
                target = Path.Combine(folder, name);
            }
            token.ThrowIfCancellationRequested();
            _status.Text = $"{(move ? "Moving" : "Copying")} {i + 1} of {paths.Length}: {Path.GetFileName(source)}…";
            await TransferAsync(source, target, move, token);
            done++;
        }
        _cut = [];
        return PasteResult(done, skipped, move);
    }
    internal static bool? ClashRule(bool forRest, string? answer) => forRest ? answer != null : null;
    internal static string PasteResult(int done, int skipped, bool move)
    {
        string text = done == 0 ? "Nothing was pasted." : $"{(move ? "Moved" : "Copied")} {Count(done, "video")} here.";
        return skipped == 0 ? text : $"{text} {skipped} skipped.";
    }
    internal static string FreeName(string folder, string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        for (int i = 2; ; i++)
        {
            string candidate = $"{stem} ({i}){extension}";
            string path = Path.Combine(folder, candidate);
            if (!File.Exists(path) && !Directory.Exists(path)) return candidate;
        }
    }
    private static void RemovePartial(string target)
    {
        try { File.Delete(target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { RuntimeLog.Swallowed(ex); }
    }
    internal static async Task TransferAsync(string source, string target, bool move, CancellationToken token)
    {
        if (move && string.Equals(Path.GetPathRoot(Path.GetFullPath(source)), Path.GetPathRoot(Path.GetFullPath(target)), StringComparison.OrdinalIgnoreCase))
        {
            await Task.Run(() => File.Move(source, target), token);
            return;
        }
        bool created = false;
        bool finished = false;
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, true))
            await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, true))
            {
                created = true;
                await input.CopyToAsync(output, 1 << 20, token);
            }
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
            finished = true;
        }
        finally
        {
            if (created && !finished) RemovePartial(target);
        }
        if (move) await Task.Run(() => File.Delete(source), CancellationToken.None);
    }
    private static readonly string[] ReservedNames = ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })];
    internal static string? NameProblem(NamePrompt kind, string name, string? current)
    {
        if (name.Length == 0) return "Type a name.";
        if (name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "Use a name without \\ / : * ? \" < > |.";
        string stem = name.Split('.')[0].TrimEnd();
        if (name.EndsWith('.') || name.EndsWith(' ') || ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
            return "Windows does not allow this name. Pick another.";
        if (kind is NamePrompt.Rename or NamePrompt.Clash && !string.Equals(Path.GetExtension(name), Path.GetExtension(current), StringComparison.OrdinalIgnoreCase))
            return $"Keep the {Path.GetExtension(current)} ending.";
        return null;
    }
    internal static string PromptTitle(NamePrompt kind) => kind switch
    {
        NamePrompt.NewFolder => "New folder",
        NamePrompt.RenameFolder => "Rename folder",
        NamePrompt.Clash => "File already here",
        _ => "Rename video"
    };
    private async Task<string?> PromptNameAsync(NamePrompt kind, string? current, string folder, int remaining = 0)
    {
        _clashForRest = false;
        bool clash = kind == NamePrompt.Clash;
        bool renaming = kind is NamePrompt.Rename or NamePrompt.RenameFolder;
        string start = clash ? await Task.Run(() => FreeName(folder, current!)) : current ?? "New folder";
        var input = new TextBox { Text = start };
        var label = new TextBlock { Text = "Name", FontWeight = Avalonia.Media.FontWeight.SemiBold };
        Avalonia.Automation.AutomationProperties.SetLabeledBy(input, label);
        Avalonia.Automation.AutomationProperties.SetName(input, "Name");
        var error = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        error.Bind(TextBlock.ForegroundProperty, error.GetResourceObservable("AppDangerTextBrush"));
        Avalonia.Automation.AutomationProperties.SetLiveSetting(error, Avalonia.Automation.AutomationLiveSetting.Assertive);
        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 10 };
        var dialog = new Window { Title = PromptTitle(kind), Width = 440, CanResize = false,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ExtendClientAreaToDecorationsHint = true, ExtendClientAreaTitleBarHeightHint = 30 };
        dialog.Bind(BackgroundProperty, dialog.GetResourceObservable("AppSurfaceBrush"));
        var title = new Border { Height = 30, Child = new TextBlock { Text = dialog.Title, Classes = { "WindowTitleText" } } };
        title.Bind(Border.BackgroundProperty, title.GetResourceObservable("TitleBarBackground"));
        ((TextBlock)title.Child).Bind(TextBlock.ForegroundProperty, title.Child.GetResourceObservable("TitleBarForeground"));
        var frame = new Border { BorderThickness = new Thickness(3), Child = new StackPanel { Children = { title, panel } } };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("WindowTitleBorder"));
        dialog.Content = frame;
        if (clash) panel.Children.Add(new TextBlock { Text = $"{current} is already in this folder. Keep both under the new name below, or skip it.", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        panel.Children.Add(label);
        panel.Children.Add(input);
        panel.Children.Add(error);
        var rest = new CheckBox { Content = "Do the same for the rest", IsVisible = clash && remaining > 0 };
        rest.IsCheckedChanged += (_, _) => _clashForRest = rest.IsChecked == true;
        panel.Children.Add(rest);
        var save = new Button { Content = kind switch { NamePrompt.NewFolder => "Create Folder", NamePrompt.Clash => "Keep both", _ => "Rename" }, IsDefault = true };
        save.Classes.Add("Primary");
        save.Click += async (_, _) =>
        {
            string name = input.Text?.Trim() ?? "";
            if (NameProblem(kind, name, current) is { } problem)
            {
                error.Text = problem;
                return;
            }
            string target = Path.Combine(folder, name);
            bool unchanged = renaming && string.Equals(name, current, StringComparison.Ordinal);
            if (!unchanged && await Task.Run(() => File.Exists(target) || Directory.Exists(target)))
            {
                error.Text = "That name is already used here. Pick another name.";
                return;
            }
            if (unchanged) { dialog.Close(); return; }
            dialog.Close(name);
        };
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        buttons.Children.Add(save);
        var cancel = new Button { Content = clash ? "Skip" : "Cancel", IsCancel = true };
        cancel.Classes.Add("Secondary");
        cancel.Click += (_, _) => dialog.Close();
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        DialogFit.Apply(dialog, this);
        dialog.Opened += (_, _) =>
        {
            input.Focus();
            input.SelectionStart = 0;
            input.SelectionEnd = kind is NamePrompt.Rename or NamePrompt.Clash ? Path.GetFileNameWithoutExtension(start).Length : start.Length;
        };
        return await dialog.ShowDialog<string?>(this);
    }
}
