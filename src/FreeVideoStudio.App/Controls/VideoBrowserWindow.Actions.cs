using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
namespace FreeVideoStudio.App.Controls;
internal sealed partial class VideoBrowserWindow
{
    private enum FileAction { Play, Cut, Copy, Paste, Rename, NewFolder, Delete }
    private string[] _cut = [];
    private bool _busy;
    private void InstallFileActions()
    {
        var menu = new ContextMenu();
        void Add(FileAction action, string label, string geometry)
        {
            var item = new MenuItem { Header = label, Icon = Glyph(geometry, action == FileAction.Delete) };
            item.Click += async (_, _) => await RunActionAsync(action);
            menu.Items.Add(item);
        }
        Add(FileAction.Play, "Play in default player", "M3 1L20 11 3 21Z");
        Add(FileAction.Cut, "Cut    Ctrl+X", "M1 1L21 20H17L1 5Z M21 1L1 20H5L21 5Z M5 14A4 4 0 1 0 5 22A4 4 0 1 0 5 14 M17 14A4 4 0 1 0 17 22A4 4 0 1 0 17 14");
        Add(FileAction.Copy, "Copy    Ctrl+C", "M0 0H15V4H3V17H0Z M6 6H21V22H6Z M8 8V20H19V8Z");
        Add(FileAction.Paste, "Paste    Ctrl+V", "M5 2H8V0H14V2H19V22H3V2Z M5 5V20H17V5H14V7H8V5Z");
        Add(FileAction.Rename, "Rename    F2", "M1 16L15 2 20 7 6 21 0 22Z M17 0L22 5 21 6 16 1Z");
        Add(FileAction.NewFolder, "New folder", "M0 3H8L11 6H23V21H0Z M10 9V12H7V15H10V18H13V15H16V12H13V9Z");
        Add(FileAction.Delete, "Delete    Del", "M2 3H8V0H14V3H20V5H2Z M4 7H18L17 22H5Z M8 9V19H10V9Z M12 9V19H14V9Z");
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
    private async Task RunActionAsync(FileAction action)
    {
        if (_busy || _checking || _folder.Length == 0 || _navigation != null) return;
        var selection = Selected();
        string[] paths = selection.Where(item => !item.Folder).Select(item => item.Path).ToArray();
        if (action is not (FileAction.NewFolder or FileAction.Paste) && (paths.Length == 0 || paths.Length != selection.Length))
        {
            _status.Text = "Select video files for this action.";
            return;
        }
        if (action is FileAction.Play or FileAction.Rename && paths.Length != 1)
        {
            _status.Text = "Select one video for this action.";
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
                _status.Text = "Choose a folder and press Ctrl+V to paste.";
                return;
            }
            if (action == FileAction.Delete && paths.Length > 1 && !await ConfirmDialogWindow.AskAsync(this,
                $"Move {paths.Length} videos to the Recycle Bin?",
                "Delete videos", "Move to Recycle Bin", "Cancel", true)) return;
            string? destination = null;
            if (action is FileAction.Rename or FileAction.NewFolder)
            {
                string? name = await PromptNameAsync(action == FileAction.Rename ? Path.GetFileName(paths[0]) : null);
                if (name == null) return;
                destination = Path.Combine(folder, name);
            }
            using var pause = VideoBrowserPictures.Pause();
            QueuePreview(null);
            await VideoBrowserPictures.WhenStoppedAsync().WaitAsync(TimeSpan.FromSeconds(4));
            await _playerGate.WaitAsync();
            _playerGate.Release();
            if (_closing || _closed) return;
            if (action == FileAction.Delete)
            {
                nint handle = this.TryGetPlatformHandle()!.Handle;
                if (!await VideoBrowserShell.OnSta(() => VideoBrowserShell.Recycle(selection, handle)))
                    throw new IOException("Windows cancelled the recycle operation.");
            }
            else if (action == FileAction.Rename) await Task.Run(() => File.Move(paths[0], destination!));
            else if (action == FileAction.NewFolder) await Task.Run(() => Directory.CreateDirectory(destination!));
            else if (action == FileAction.Paste) await PasteAsync(folder);
            if (!_closing && !_closed && folder == _folder) await NavigateAsync(folder);
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            if (!_closing && !_closed && folder == _folder) await NavigateAsync(folder);
            _status.Text = action == FileAction.Delete
                ? "Could not recycle every video. Check for changed or open files. Recycling requires a local fixed drive."
                : "Could not finish the file action. Check for a duplicate name, an open video or a read-only folder.";
        }
        finally { _busy = false; }
    }
    private async Task PasteAsync(string folder)
    {
        var items = await Clipboard!.TryGetFilesAsync();
        string[] paths = items?.OfType<IStorageFile>().Select(file => file.TryGetLocalPath()).OfType<string>().Where(path => VideoBrowser.Supports(path, _mode)).ToArray() ?? [];
        if (paths.Length == 0) throw new IOException("No supported videos.");
        bool move = paths.SequenceEqual(_cut, StringComparer.OrdinalIgnoreCase);
        foreach (string source in paths)
        {
            string target = Path.Combine(folder, Path.GetFileName(source));
            if (await Task.Run(() => File.Exists(target)))
            {
                string? name = await PromptNameAsync(Path.GetFileName(source));
                if (name == null) continue;
                target = Path.Combine(folder, name);
            }
            await Task.Run(() =>
            {
                if (move) File.Move(source, target);
                else File.Copy(source, target);
            });
        }
        _cut = [];
    }
    private async Task<string?> PromptNameAsync(string? current)
    {
        var input = new TextBox { Text = current ?? "New folder" };
        var error = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 10 };
        var dialog = new Window { Title = current == null ? "New folder" : "Choose a file name", Width = 440,
            SizeToContent = SizeToContent.Height, Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        dialog.Bind(BackgroundProperty, dialog.GetResourceObservable("AppSurfaceBrush"));
        panel.Children.Add(input);
        panel.Children.Add(error);
        var save = new Button { Content = current == null ? "Create folder" : "Use name", IsDefault = true };
        save.Click += (_, _) =>
        {
            string name = input.Text?.Trim() ?? "";
            if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                current != null && !string.Equals(Path.GetExtension(name), Path.GetExtension(current), StringComparison.OrdinalIgnoreCase))
            {
                error.Text = "Use a valid name and keep the original file extension.";
                return;
            }
            dialog.Close(name);
        };
        var buttons = new WrapPanel();
        buttons.Children.Add(save);
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => dialog.Close();
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        dialog.Opened += (_, _) =>
        {
            input.Focus();
            input.SelectionStart = 0;
            input.SelectionEnd = current == null ? input.Text!.Length : Path.GetFileNameWithoutExtension(current).Length;
        };
        return await dialog.ShowDialog<string?>(this);
    }
}
