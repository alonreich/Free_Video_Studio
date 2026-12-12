using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Ipc;
using FreeVideoStudio.Core.Media;
namespace FreeVideoStudio.App.Controls;
internal sealed partial class VideoBrowserWindow : Window
{
    private readonly VideoBrowserMode _mode;
    private readonly string _key;
    private readonly SessionStateWriter _writer;
    private readonly TextBox _location = new() { Watermark = "Folder path" };
    private readonly TextBox _search = new() { Watermark = "Search this folder" };
    private readonly ListBox _files = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _open = new() { IsEnabled = false };
    private readonly Button _back = new() { Content = "Back", IsEnabled = false };
    private readonly Button _forward = new() { Content = "Forward", IsEnabled = false };
    private readonly Grid _body = new() { ColumnDefinitions = new("178,*,22,460"), RowDefinitions = new("Auto,*"), RowSpacing = 8 };
    private readonly Grid _headers = new();
    private readonly List<string> _history = [];
    private VideoBrowserEntry[] _entries = [];
    private CancellationTokenSource? _navigation;
    private int _index = -1;
    private int _listingVersion;
    private int _sort;
    private bool _descending;
    private string _folder = "";
    private string _skippedNotice = "";
    private string[] _result = [];
    private bool _native;
    private bool _closed;
    private bool _closing;
    private bool _checking;
    private const string LayoutFile = "video_browser_layout.txt";
    internal static async Task<string[]> PickAsync(Window owner, VideoBrowserMode mode, string key, Func<string> fallback, MpvIpcClient? editor)
    {
        bool resume = editor is { IsPaused: false, Duration: > 0 };

        try
        {
            if (resume) await editor!.SetPropertyAsync("pause", "yes");
            var writer = SessionStateWriter.For();
            await writer.PrimeAsync();
            string? saved = writer.ReadSnapshot()[key]?.ToString();
            var dialog = new VideoBrowserWindow(mode, key, writer);
            dialog.Opened += async (_, _) =>
            {
                string first = await Task.Run(() =>
                {
                    if (Directory.Exists(saved)) return saved!;
                    string folder = fallback();
                    return Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                });
                if (dialog._history.Count == 0 && dialog._navigation == null && !dialog._closing && !dialog._closed) await dialog.NavigateAsync(first);
            };
            await dialog.ShowDialog(owner);
            return dialog._native ? await dialog.OpenNativeAsync(owner) : dialog._result;
        }
        catch (Exception ex)
        {
            FreeVideoStudio.Core.Abstractions.Faults.Degraded("VIDEO_BROWSER", "The video browser could not open this selection. Try Open Video again.", ex);
            return [];
        }
        finally
        {
            if (resume) await editor!.SetPropertyAsync("pause", "no");
        }
    }
    private async Task<string[]> OpenNativeAsync(Window owner)
    {
        var storage = owner.StorageProvider;
        string folder = _folder;
        bool folderExists = folder.Length > 0 && await Task.Run(() => Directory.Exists(folder));
        var results = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Title, AllowMultiple = _mode != VideoBrowserMode.Crop,
            SuggestedStartLocation = folderExists ? await storage.TryGetFolderFromPathAsync(new Uri(folder)) : null,
            FileTypeFilter = [new FilePickerFileType("Videos") { Patterns = VideoBrowser.Patterns(_mode) }]
        });
        string[] picked = results.Select(item => item.TryGetLocalPath()).OfType<string>().Where(path => VideoBrowser.Supports(path, _mode)).ToArray();
        var entries = await Task.Run(() => VideoBrowser.Existing(picked, CancellationToken.None)
            .Select(path => new VideoBrowserEntry(path, false, File.GetLastWriteTimeUtc(path), 0)).ToArray());
        var paths = VideoBrowser.Choose(entries, _mode);
        if (paths.Length > 0) Remember(Path.GetDirectoryName(paths[0])!);
        return paths;
    }
    private VideoBrowserWindow(VideoBrowserMode mode, string key, SessionStateWriter writer)
    {
        _mode = mode;
        _key = key;
        _writer = writer;
        Title = mode switch { VideoBrowserMode.Merger => "Add Videos to Merger", VideoBrowserMode.Crop => "Open Reference Video", _ => "Open Video" };
        Width = 1120; Height = 670; MinWidth = 640; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = true;
        WindowBoundsHelper.Track(this, "VideoBrowserBounds", fitDisplayOnFirstRun: true);
        Bind(BackgroundProperty, this.GetResourceObservable("AppSurfaceBrush"));
        _files.Bind(BackgroundProperty, _files.GetResourceObservable("AppSurfaceBrush"));
        _files.Padding = new Thickness(0);
        _files.BorderThickness = new Thickness(0);
        RestoreLayout();
        _body.ColumnDefinitions[1].MinWidth = 245;
        _body.ColumnDefinitions[3].MinWidth = 162;
        _body.SizeChanged += (_, _) => _body.ColumnDefinitions[3].MaxWidth = Math.Max(162, _body.Bounds.Width - 450);
        var root = new Grid { Margin = new Thickness(12), RowSpacing = 8, RowDefinitions = new("*,Auto,Auto") };
        var nav = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 4, VerticalAlignment = VerticalAlignment.Top };
        IconButton(_back, "Back", "M20 10H5L12 3 10 1 0 11 10 21 12 19 5 12H20Z");
        IconButton(_forward, "Forward", "M0 10H15L8 3 10 1 20 11 10 21 8 19 15 12H0Z");
        _location.TextWrapping = TextWrapping.Wrap;
        _location.HorizontalAlignment = HorizontalAlignment.Stretch;
        _location.MaxHeight = 90;
        Place(nav, _back, 0); Place(nav, _forward, 1);
        _back.Click += async (_, _) => await GoHistoryAsync(-1);
        _forward.Click += async (_, _) => await GoHistoryAsync(1);
        var up = ActionButton("Up", async () => { if (_folder.Length > 0 && Directory.GetParent(_folder) is { } parent) await NavigateAsync(parent.FullName); });
        IconButton(up, "Up one folder", "M10 20V5L3 12 1 10 11 0 21 10 19 12 12 5V20Z");
        Place(nav, up, 2);
        _location.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await NavigateAsync(_location.Text ?? ""); } };
        Place(root, _body, 0);
        Place(_body, nav, 0);
        Place(_body, BuildPlaces(), 0, 1);
        var center = new Grid { Margin = new Thickness(7,0), RowDefinitions = new("0,Auto,*") };
        Place(_body, center, 1, 1);
        Place(_body, Splitter(), 2, 1);
        var filters = new Grid { Margin = new Thickness(7,0), ColumnDefinitions = new("*,Auto"), RowDefinitions = new("Auto,Auto"), RowSpacing = 6, ColumnSpacing = 8 };
        var actions = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 4 };
        var go = ActionButton("Go", () => NavigateAsync(_location.Text ?? ""));
        Compact(go);
        var pin = ActionButton("Pin folder", PinFolderAsync);
        Compact(pin);
        Place(actions, go, 0);
        Place(actions, pin, 1);
        Place(filters, _location, 0);
        Place(filters, actions, 1);
        Place(filters, _search, 0, 1);
        Place(filters, ColumnMenu(), 1, 1);
        Place(_body, filters, 1);
        _headers.SizeChanged += (_, _) =>
        {
            double width = _headers.Bounds.Width;
            if (width <= 0) return;
            filters.MaxWidth = Math.Max(230, width);
            filters.HorizontalAlignment = HorizontalAlignment.Left;
            filters.Width = Math.Min(filters.MaxWidth, Math.Max(230, center.Bounds.Width));
        };
        center.SizeChanged += (_, _) => filters.Width = Math.Min(filters.MaxWidth, Math.Max(230, center.Bounds.Width));
        InstallTable(center);
        _files.ItemTemplate = new FuncDataTemplate<VideoBrowserEntry>((item, _) => item == null ? null : BuildRow(item));
        _files.SelectionMode = SelectionMode.Multiple;
        _files.SelectionChanged += (_, _) => UpdateSelection();
        InstallFileActions();
        _files.DoubleTapped += async (_, e) => { if (RowAt(e.Source) != null) await ActivateAsync(); };
        _files.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await ActivateAsync(); } };
        Place(center, _files, 0, 2);
        InstallMarquee(center, _files);
        _search.TextChanged += async (_, _) => await RefreshListAsync();
        Place(_body, BuildPreview(), 3, 1); Place(root, _status, 0, 1);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(ActionButton("Show in File Explorer", RevealAsync));
        footer.Children.Add(ActionButton("Use Windows file picker", () => { _native = true; Close(); return Task.CompletedTask; }));
        footer.Children.Add(ActionButton("Cancel", () => { Close(); return Task.CompletedTask; }));
        _open.Content = mode == VideoBrowserMode.Merger ? "Add videos" : "Open";
        _open.Click += async (_, _) => await ActivateAsync();
        footer.Children.Add(_open);
        var grip = new Grid { Width = 32, Height = 32, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.BottomRightCorner), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom };
        for (int y = 0; y < 3; y++)
            for (int x = 0; x <= y; x++)
            {
                var dot = new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0,0,7*x,7*(2-y)) };
                dot.Bind(BackgroundProperty, dot.GetResourceObservable("AppTextPrimaryBrush"));
                grip.Children.Add(dot);
            }
        grip.PointerPressed += (_, e) => BeginResizeDrag(WindowEdge.SouthEast, e);
        footer.Children.Add(grip);
        Place(root, footer, 0, 2); Content = root;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Closing += HandleClosing;
    }
    private static Button ActionButton(string label, Func<Task> action)
    {
        var button = new Button { Content = label };
        button.Click += async (_, _) => await action();
        return button;
    }
    private static GridSplitter Splitter()
    {
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, Cursor = new Cursor(StandardCursorType.SizeWestEast) };
        ToolTip.SetTip(splitter, "Drag to resize the preview");
        splitter.Template = new FuncControlTemplate<GridSplitter>((_, _) =>
        {
            var track = new Grid { Background = Brushes.Transparent };
            var line = new Border { Width = 2, CornerRadius = new CornerRadius(1) };
            line.Bind(BackgroundProperty, line.GetResourceObservable("AppBorderBrush"));
            track.Children.Add(line);
            var handle = new Border { Width = 21, Height = 62, CornerRadius = new CornerRadius(9), Child = new TextBlock { Text = "‹›", FontSize = 19, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            handle.Bind(BackgroundProperty, handle.GetResourceObservable("AppInfoBrush"));
            ((TextBlock)handle.Child).Bind(ForegroundProperty, handle.GetResourceObservable("AppSurfaceBrush"));
            track.Children.Add(handle);
            return track;
        });
        return splitter;
    }
    private static void Place(Grid grid, Control child, int column, int row = 0)
    {
        Grid.SetColumn(child, column); Grid.SetRow(child, row); grid.Children.Add(child);
    }
    private Task GoHistoryAsync(int delta)
    {
        int next = _index + delta;
        return next >= 0 && next < _history.Count ? NavigateAsync(_history[next], next) : Task.CompletedTask;
    }
    private async Task NavigateAsync(string path, int? historyIndex = null)
    {
        _navigation?.Cancel();
        QueuePreview(null);
        using var request = new CancellationTokenSource();
        _navigation = request;
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            path = Path.GetFullPath(path.Trim().Trim('"'), _folder.Length > 0 ? _folder : Environment.CurrentDirectory);
            var (entries, skipped) = await Task.Run(() => (VideoBrowser.Read(path, _mode, request.Token, out int count), count), request.Token);
            if (request.IsCancellationRequested) return;
            _skippedNotice = VideoBrowser.SkippedNotice(skipped);
            if (historyIndex.HasValue) _index = historyIndex.Value;
            else if (!string.Equals(path, _folder, StringComparison.OrdinalIgnoreCase))
            {
                _history.RemoveRange(_index + 1, _history.Count - _index - 1); _history.Add(path); _index++;
            }
            _folder = path; _location.Text = path; _entries = entries; _search.Text = "";
            VideoBrowserPictures.Prepare(entries);
            Remember(path); await RefreshListAsync(); _back.IsEnabled = _index > 0; _forward.IsEnabled = _index + 1 < _history.Count;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        catch (Exception ex) { if (!request.IsCancellationRequested) { _location.Text = _folder; RuntimeLog.Swallowed(ex); _status.Text = "This folder could not be opened. Check the path or choose another folder."; } }
        finally { if (ReferenceEquals(_navigation, request)) _navigation = null; }
    }
    private void Remember(string path) => _writer.Enqueue(new System.Text.Json.Nodes.JsonObject { [_key] = path });
    private async Task RefreshListAsync()
    {
        int version = ++_listingVersion;
        var entries = _entries;
        string query = _search.Text ?? "";
        int sort = _sort;
        bool descending = _descending;
        VideoBrowserEntry[] Sorted()
        {
            var matches = entries.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
            IOrderedEnumerable<VideoBrowserEntry> order = matches.OrderByDescending(item => item.Folder);
            order = sort switch
            {
                3 => descending ? order.ThenByDescending(item => item.Created) : order.ThenBy(item => item.Created),
                1 => descending ? order.ThenByDescending(item => item.Modified) : order.ThenBy(item => item.Modified),
                2 => descending ? order.ThenByDescending(item => item.Size) : order.ThenBy(item => item.Size),
                _ => descending ? order.ThenByDescending(item => item.Name, StringComparer.CurrentCultureIgnoreCase) : order.ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            };
            return order.ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        if (entries.Length > 1000)
        {
            await Task.Delay(100);
            if (version != _listingVersion || _closing || _closed) return;
        }
        var ordered = entries.Length > 1000 ? await Task.Run(Sorted) : Sorted();
        if (version != _listingVersion || _closing || _closed) return;
        _files.ItemsSource = ordered;
        UpdateSelection();
    }
    private VideoBrowserEntry[] Selected() => _files.SelectedItems?.OfType<VideoBrowserEntry>().ToArray() ?? [];
    private void UpdateSelection()
    {
        var selection = Selected();
        var paths = VideoBrowser.Choose(selection, _mode);
        bool folder = selection is [{ Folder: true }];
        _open.IsEnabled = !_checking && (paths.Length > 0 || folder);
        string text = folder ? "Open folder" : paths.Length == 0 ? "Select a video" :
            _mode == VideoBrowserMode.Merger ? $"Add {paths.Length} selected video(s)" : $"{selection.Length} selected · Open will load {Path.GetFileName(paths[0])}";
        _status.Text = _skippedNotice.Length == 0 ? text : text + " · " + _skippedNotice;
        QueuePreview(selection.FirstOrDefault(item => !item.Folder));
    }
    private async Task ActivateAsync()
    {
        var selected = Selected();
        if (_navigation != null || _busy) return;
        if (selected is [{ Folder: true } folder]) { await NavigateAsync(folder.Path); return; }
        var paths = VideoBrowser.Choose(selected, _mode);
        if (paths.Length == 0) return;
        if (_checking) return;
        _checking = true;
        _open.IsEnabled = false;
        int listing = _listingVersion;
        string[] existing;
        try
        {
            _status.Text = "Checking the selected video(s)…";
            existing = await Task.Run(() => VideoBrowser.Existing(paths, CancellationToken.None));
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            _status.Text = "The selected video(s) could not be checked. Try again or choose another folder.";
            return;
        }
        finally { _checking = false; _open.IsEnabled = !_closing && !_closed && Selected().Length > 0; }
        if (_closing || _closed || listing != _listingVersion || _navigation != null || !selected.SequenceEqual(Selected())) return;
        if (existing.Length != paths.Length) { await NavigateAsync(_folder); _status.Text = "A selected file is gone. Select another video."; return; }
        _result = paths; Close();
    }
    private Task RevealAsync()
    {
        string? path = Selected().FirstOrDefault()?.Path;
        try
        {
            var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            if (path == null) info.ArgumentList.Add(_folder);
            else info.Arguments = "/select,\"" + path + "\"";
            Process.Start(info)?.Dispose();
        }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); _status.Text = "File Explorer could not open this location."; }
        return Task.CompletedTask;
    }
}
