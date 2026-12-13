using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FreeVideoStudio.Core.Abstractions;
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
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _open = new() { IsEnabled = false };
    private readonly Button _back = new() { Content = "Back", IsEnabled = false };
    private readonly Button _forward = new() { Content = "Forward", IsEnabled = false };
    private readonly Button _pin = new();
    private readonly Grid _body = new() { ColumnDefinitions = new("178,*,16,460"), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 8 };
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
    private string _notice = "";
    private string[] _result = [];
    private bool _native;
    private bool _closed;
    private bool _closing;
    private bool _checking;
    private const string LayoutFile = "video_browser_layout.txt";
    private static readonly HashSet<Window> Picking = [];
    private string? _selectAfter;
    private bool _holdNotice;
    internal static bool TryBeginPick(Window owner) => Picking.Add(owner);
    internal static void EndPick(Window owner) => Picking.Remove(owner);
    private IReadOnlyCollection<string> _inUse = [];
    internal static async Task<string[]> PickAsync(Window owner, VideoBrowserMode mode, string key, Func<string> fallback, MpvIpcClient? editor, IReadOnlyCollection<string>? inUse = null)
    {
        if (!TryBeginPick(owner)) return [];
        bool resume = editor is { IsPaused: false, Duration: > 0 };

        try
        {
            VideoBrowserPictures.StartPoint = FreeVideoStudio.App.Infrastructure.SettingsManager.Instance.BrowserPreviewStart;
            if (resume) await editor!.SetPropertyAsync("pause", "yes");
            var writer = SessionStateWriter.For();
            await writer.PrimeAsync();
            string[] saved = VideoBrowser.StartCandidates(writer.ReadSnapshot(), key).ToArray();
            string[] used = inUse?.Where(path => path.Length > 0).ToArray() ?? [];
            string? reopen = null;
            string? reselect = null;
            while (true)
            {
                var dialog = new VideoBrowserWindow(mode, key, writer) { _inUse = used, _selectAfter = reselect };
                string[] starts = reopen == null ? saved : [reopen, .. saved];
                dialog.Opened += async (_, _) =>
                {
                    string first = await Task.Run(() =>
                    {
                        if (starts.FirstOrDefault(Directory.Exists) is { } last) return last;
                        string folder = fallback();
                        return Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    });
                    if (dialog._history.Count == 0 && dialog._navigation == null && !dialog._closing && !dialog._closed) await dialog.NavigateAsync(first);
                    if (!dialog._closing && !dialog._closed) dialog._files.Focus(NavigationMethod.Tab);
                };
                await dialog.ShowDialog(owner);
                if (!dialog._native) return dialog._result;
                string[] picked = await dialog.OpenNativeAsync(owner);
                if (!ReturnToBrowser(dialog._native, picked)) return picked;
                reopen = dialog._folder.Length > 0 ? dialog._folder : reopen;
                reselect = dialog._lastSelected;
            }
        }
        catch (Exception ex)
        {
            FreeVideoStudio.Core.Abstractions.Faults.Degraded("VIDEO_BROWSER", FailureText(mode), ex);
            return [];
        }
        finally
        {
            EndPick(owner);
            if (resume) await editor!.SetPropertyAsync("pause", "no");
        }
    }
    internal static string FailureText(VideoBrowserMode mode) => mode switch
    {
        VideoBrowserMode.Merger => "The video browser could not open. Press ADD VIDEOS to try again.",
        VideoBrowserMode.Crop => "The video browser could not open. Press OPEN VIDEO in the Crop Tool to try again.",
        _ => "The video browser could not open. Press OPEN VIDEO to try again."
    };
    internal static bool ReturnToBrowser(bool native, string[] picked) => native && picked.Length == 0;
    private string? _lastSelected;
    internal const string StillLoadingText = "Still loading this folder…";
    internal static string LoadingText(string folder)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        return $"Loading {(name.Length == 0 ? folder : name)}…";
    }
    internal static string NavigateFailText(Exception ex, bool typed) => ex switch
    {
        DirectoryNotFoundException or FileNotFoundException when typed => "Folder not found. Fix the path and press Enter, or press Esc.",
        DirectoryNotFoundException or FileNotFoundException => "This folder is no longer there. Choose another folder.",
        UnauthorizedAccessException => "Windows did not allow opening this folder. Choose another folder.",
        _ when typed => "This folder could not be opened. Fix the path and press Enter, or press Esc.",
        _ => "This folder could not be opened. Check the path or choose another folder."
    };
    internal static VideoBrowserEntry? PreviewEntry(VideoBrowserEntry[] selection, string[] chosen, VideoBrowserMode mode) =>
        mode == VideoBrowserMode.Merger || chosen.Length == 0
            ? selection.FirstOrDefault(item => !item.Folder)
            : selection.FirstOrDefault(item => string.Equals(item.Path, chosen[0], StringComparison.OrdinalIgnoreCase));
    internal static string OpenLabel(VideoBrowserMode mode) => mode == VideoBrowserMode.Merger ? "Add Videos" : "Open Video";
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
        Title = mode == VideoBrowserMode.Merger ? "Add Videos to Merger" : "Open Video";
        Width = 1120; Height = 670; MinWidth = 720; MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = true;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 30;
        WindowBoundsHelper.Track(this, "VideoBrowserBounds", fitDisplayOnFirstRun: true);
        Bind(BackgroundProperty, this.GetResourceObservable("AppSurfaceBrush"));
        _files.Bind(BackgroundProperty, _files.GetResourceObservable("AppSurfaceBrush"));
        _files.Padding = new Thickness(0);
        _files.BorderThickness = new Thickness(0);
        AutomationProperties.SetName(_location, "Folder path");
        AutomationProperties.SetName(_search, "Search this folder");
        AutomationProperties.SetName(_files, "Videos and folders");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        RestoreLayout();
        _body.ColumnDefinitions[1].MinWidth = 245;
        _body.ColumnDefinitions[3].MinWidth = 240;
        _body.SizeChanged += (_, _) => _body.ColumnDefinitions[3].MaxWidth = Math.Max(240, _body.Bounds.Width - 450);
        var nav = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 4, VerticalAlignment = VerticalAlignment.Top };
        IconButton(_back, "Back (Alt+Left)", "M20 10H5L12 3 10 1 0 11 10 21 12 19 5 12H20Z");
        IconButton(_forward, "Forward (Alt+Right)", "M0 10H15L8 3 10 1 20 11 10 21 8 19 15 12H0Z");
        _location.TextWrapping = TextWrapping.Wrap;
        _location.HorizontalAlignment = HorizontalAlignment.Stretch;
        _location.MaxHeight = 90;
        Place(nav, _back, 0); Place(nav, _forward, 1);
        _back.Click += async (_, _) => await GoHistoryAsync(-1);
        _forward.Click += async (_, _) => await GoHistoryAsync(1);
        var up = ActionButton("Up", GoUpAsync);
        IconButton(up, "Up one folder (Alt+Up)", "M10 20V5L3 12 1 10 11 0 21 10 19 12 12 5V20Z");
        Place(nav, up, 2);
        _location.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await GoToTypedAsync(_location.Text ?? ""); } };
        Place(_body, nav, 0);
        var places = BuildPlaces();
        Place(_body, places, 0, 1);
        Grid.SetRowSpan(places, 2);
        var center = new Grid { Margin = new Thickness(7,0), RowDefinitions = new("0,Auto,*,Auto") };
        Place(_body, center, 1, 1);
        Grid.SetRowSpan(center, 2);
        var splitter = Splitter();
        Place(_body, splitter, 2, 1);
        Grid.SetRowSpan(splitter, 2);
        var filters = new Grid { Margin = new Thickness(7,0), ColumnDefinitions = new("*,Auto"), RowDefinitions = new("Auto,Auto"), RowSpacing = 6, ColumnSpacing = 8 };
        BuildPinButton();
        Place(filters, _location, 0);
        Place(filters, _pin, 1);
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
        _files.ContainerPrepared += (_, e) =>
        {
            if (e.Container is ContentControl { Content: VideoBrowserEntry entry }) AutomationProperties.SetName(e.Container, Describe(entry, _dateFormat, TagFor(entry)));
        };
        _files.SelectionMode = SelectionMode.Multiple;
        _files.SelectionChanged += (_, _) => UpdateSelection();
        InstallFileActions();
        _files.DoubleTapped += async (_, e) => { if (RowAt(e.Source) != null) await ActivateAsync(); };
        _files.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await ActivateAsync(); } };
        Place(center, _files, 0, 2);
        Place(center, BuildEmptyNotice(), 0, 2);
        InstallMarquee(center, _files);
        _search.TextChanged += async (_, _) => await RefreshListAsync();
        Place(_body, BuildPreviewHeader(), 3);
        Place(_body, BuildPreview(), 3, 1);
        Place(_body, BuildStatusBar(), 3, 2);
        _open.Content = OpenLabel(mode);
        _open.Classes.Add("Success");
        _open.Click += async (_, _) => await ActivateAsync();
        var root = new Grid { Margin = new Thickness(12,12,22,16) };
        root.Children.Add(_body);
        var title = new Border { Child = new TextBlock { Classes = { "WindowTitleText" }, TextTrimming = TextTrimming.CharacterEllipsis } };
        title.Bind(Border.BackgroundProperty, title.GetResourceObservable("TitleBarBackground"));
        var titleText = (TextBlock)title.Child;
        titleText.Bind(TextBlock.TextProperty, this.GetObservable(TitleProperty));
        titleText.Bind(TextBlock.ForegroundProperty, titleText.GetResourceObservable("TitleBarForeground"));
        var shell = new Grid { RowDefinitions = new("30,*") };
        Place(shell, title, 0);
        Place(shell, root, 0, 1);
        var frame = new Border { BorderThickness = new Thickness(3), Child = shell };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("WindowTitleBorder"));
        Content = new Grid { Children = { frame } };
        WindowResizeGrip.Attach(this, "Drag to resize this window");
        DialogFit.AttachTitleDrag(this);
        AddHandler(KeyDownEvent, async (_, e) => await HandleKeysAsync(e), RoutingStrategies.Tunnel);
        Closing += HandleClosing;
    }
    private Grid BuildPreviewHeader()
    {
        var header = new Grid { RowDefinitions = new("Auto,Auto"), RowSpacing = 6, Margin = new Thickness(6,0,0,0) };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        var reveal = ActionButton("Show in Explorer", RevealAsync);
        reveal.Classes.Add("Secondary");
        ToolTip.SetTip(reveal, "Show the selected video or this folder in Windows File Explorer.");
        var native = ActionButton("Use Windows picker", () => { _native = true; Close(); return Task.CompletedTask; });
        native.Classes.Add("Secondary");
        ToolTip.SetTip(native, "Pick the video with the standard Windows window instead.");
        tools.Children.Add(reveal);
        tools.Children.Add(native);
        Place(header, tools, 0);
        var caption = new TextBlock { Text = "Preview Player", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(2,0,0,0) };
        Place(header, caption, 0, 1);
        return header;
    }
    private Border BuildStatusBar()
    {
        var bar = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10,6), MinHeight = 34,
            Margin = new Thickness(6,0,0,0), Child = _status };
        bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("AppPanelBrush"));
        bar.Bind(Border.BorderBrushProperty, bar.GetResourceObservable("AppBorderBrush"));
        _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable("AppTextPrimaryBrush"));
        return bar;
    }
    private static Button ActionButton(string label, Func<Task> action)
    {
        var button = new Button { Content = label };
        button.Click += async (_, _) => await action();
        return button;
    }
    private Task GoUpAsync() => _folder.Length > 0 && Directory.GetParent(_folder) is { } parent ? NavigateAsync(parent.FullName) : Task.CompletedTask;
    private async Task HandleKeysAsync(KeyEventArgs e)
    {
        bool typing = e.Source is TextBox || FocusManager?.GetFocusedElement() is TextBox;
        Func<Task>? action = (e.KeyModifiers, e.Key) switch
        {
            (KeyModifiers.Alt, Key.Left) => () => GoHistoryAsync(-1),
            (KeyModifiers.Alt, Key.Right) => () => GoHistoryAsync(1),
            (KeyModifiers.Alt, Key.Up) => GoUpAsync,
            (KeyModifiers.None, Key.Back) when !typing => GoUpAsync,
            (KeyModifiers.None, Key.F5) => async () => { RefreshDrivesAsync().Forget("The drive list could not refresh."); if (_folder.Length > 0) await NavigateAsync(_folder, keepView: true); },
            (KeyModifiers.Control, Key.F) or (KeyModifiers.None, Key.F3) => () => { _search.Focus(); _search.SelectAll(); return Task.CompletedTask; },
            (KeyModifiers.Control, Key.L) or (KeyModifiers.Alt, Key.D) => () => { _location.Focus(); _location.SelectAll(); return Task.CompletedTask; },
            (KeyModifiers.None, Key.Space) when !typing && _files.IsKeyboardFocusWithin => TogglePlayAsync,
            (KeyModifiers.Shift, Key.Left) when !typing && _files.IsKeyboardFocusWithin => () => SeekAsync(-20),
            (KeyModifiers.Shift, Key.Right) when !typing && _files.IsKeyboardFocusWithin => () => SeekAsync(20),
            (KeyModifiers.None, Key.Escape) => () =>
            {
                if (_search.IsFocused && !string.IsNullOrEmpty(_search.Text)) _search.Text = "";
                else if (_location.IsFocused && !string.Equals(_location.Text ?? "", _folder, StringComparison.Ordinal))
                {
                    _location.Text = _folder;
                    _files.Focus(NavigationMethod.Tab);
                }
                else Close();
                return Task.CompletedTask;
            },
            _ => null
        };
        if (action == null) return;
        e.Handled = true;
        await action();
    }
    private static GridSplitter Splitter()
    {
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, Cursor = new Cursor(StandardCursorType.SizeWestEast),
            Background = Brushes.Transparent };
        ToolTip.SetTip(splitter, "Drag to resize the list and the preview");
        AutomationProperties.SetName(splitter, "Resize the list and the preview");
        splitter.Template = new FuncControlTemplate<GridSplitter>((owner, _) =>
        {
            var track = new Grid { Background = Brushes.Transparent };
            var line = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Center };
            var handle = new Border { Width = 8, Height = 44, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var dots = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 3; i++) dots.Children.Add(new Border { Width = 2, Height = 2, CornerRadius = new CornerRadius(1) });
            handle.Child = dots;
            void Paint(bool hot)
            {
                string accent = hot ? "AppAccentBrush" : "AppBorderBrush";
                line.Bind(BackgroundProperty, line.GetResourceObservable(accent));
                handle.Bind(Border.BorderBrushProperty, handle.GetResourceObservable(accent));
                handle.Bind(BackgroundProperty, handle.GetResourceObservable(hot ? "AppHoverOverlayBrush" : "AppSurfaceBrush"));
                foreach (var dot in dots.Children.OfType<Border>()) dot.Bind(BackgroundProperty, dot.GetResourceObservable(hot ? "AppAccentBrush" : "AppTextMutedBrush"));
            }
            Paint(false);
            owner.PointerEntered += (_, _) => Paint(true);
            owner.PointerExited += (_, _) => Paint(false);
            track.Children.Add(line);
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
    private async Task ShowLoadingLaterAsync(CancellationTokenSource request, string path)
    {
        try { await Task.Delay(300, request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        if (ReferenceEquals(_navigation, request) && !_closing && !_closed) _status.Text = LoadingText(path);
    }
    private async Task NavigateAsync(string path, int? historyIndex = null, bool keepView = false, bool typed = false)
    {
        _navigation?.Cancel();
        QueuePreview(null);
        using var request = new CancellationTokenSource();
        _navigation = request;
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            path = Path.GetFullPath(path.Trim().Trim('"'), _folder.Length > 0 ? _folder : Environment.CurrentDirectory);
            ShowLoadingLaterAsync(request, path).Forget("The folder loading text could not show.");
            var (entries, skipped, recyclable) = await Task.Run(() => (VideoBrowser.Read(path, _mode, request.Token, out int count), count, VideoBrowser.Recyclable(path)), request.Token);
            if (request.IsCancellationRequested) return;
            _recyclable = recyclable;
            _skippedNotice = VideoBrowser.SkippedNotice(skipped);
            if (historyIndex.HasValue) _index = historyIndex.Value;
            else if (!string.Equals(path, _folder, StringComparison.OrdinalIgnoreCase))
            {
                _history.RemoveRange(_index + 1, _history.Count - _index - 1); _history.Add(path); _index++;
            }
            if (!string.Equals(path, _folder, StringComparison.OrdinalIgnoreCase)) _notice = "";
            bool same = keepView && string.Equals(path, _folder, StringComparison.OrdinalIgnoreCase);
            Vector offset = _scroller?.Offset ?? default;
            _folder = path; _location.Text = path; _entries = entries;
            if (!same) _search.Text = "";
            VideoBrowserPictures.Prepare(entries);
            Remember(path); UpdatePinButton(); MarkPlaces(); await RefreshListAsync(); _back.IsEnabled = _index > 0; _forward.IsEnabled = _index + 1 < _history.Count;
            if (same) RestoreView(offset);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            RuntimeLog.Swallowed(ex);
            _status.Text = NavigateFailText(ex, typed);
            if (!typed) { _location.Text = _folder; return; }
            _location.Focus();
            _location.SelectAll();
        }
        finally { if (ReferenceEquals(_navigation, request)) _navigation = null; }
    }
    internal static string? TypedFile(string typed, string current)
    {
        if (string.IsNullOrWhiteSpace(typed)) return null;
        try
        {
            string path = Path.GetFullPath(typed.Trim().Trim('"'), current.Length > 0 ? current : Environment.CurrentDirectory);
            return File.Exists(path) && !Directory.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { RuntimeLog.Swallowed(ex); return null; }
    }
    private async Task GoToTypedAsync(string typed)
    {
        string current = _folder;
        string? file = await Task.Run(() => TypedFile(typed, current));
        if (file == null) { await NavigateAsync(typed, typed: true); return; }
        if (!VideoBrowser.Supports(file, _mode))
        {
            _status.Text = $"This file type is not supported here. Use {string.Join(", ", VideoBrowser.Patterns(_mode).Select(pattern => pattern[2..].ToUpperInvariant()))}.";
            return;
        }
        _selectAfter = file;
        await NavigateAsync(Path.GetDirectoryName(file)!);
        bool found = _selectAfter == null;
        _selectAfter = null;
        if (found) _files.Focus(NavigationMethod.Tab);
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
        if (_selectAfter is { } wanted && ordered.FirstOrDefault(item => string.Equals(item.Path, wanted, StringComparison.OrdinalIgnoreCase)) is { } match)
        {
            _selectAfter = null;
            _holdNotice = true;
            _files.SelectedItem = match;
            _files.ScrollIntoView(match);
        }
        ShowEmptyNotice(ordered, query);
        UpdateSelection();
        _holdNotice = false;
    }
    private void RestoreView(Vector offset) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_closing || _closed || _scroller == null) return;
        _scroller.Offset = offset;
        if (_files.SelectedItem is { } selected) _files.ScrollIntoView(selected);
    }, Avalonia.Threading.DispatcherPriority.Loaded);
    internal static string? NextAfterRemoval(VideoBrowserEntry[] shown, VideoBrowserEntry[] removed)
    {
        int last = Array.FindLastIndex(shown, item => removed.Contains(item));
        if (last < 0) return null;
        return shown.Skip(last + 1).FirstOrDefault(item => !removed.Contains(item))?.Path
            ?? shown.Take(last).LastOrDefault(item => !removed.Contains(item))?.Path;
    }
    private VideoBrowserEntry[] Selected() => _files.SelectedItems?.OfType<VideoBrowserEntry>().ToArray() ?? [];
    internal static string Count(int count, string one) => count == 1 ? $"1 {one}" : $"{count} {one}s";
    internal static string SelectionText(VideoBrowserMode mode, int selected, string[] paths, bool folder) =>
        folder ? "Press Enter to open this folder." : paths.Length == 0 ? "Select a video." :
        mode == VideoBrowserMode.Merger ? $"{Count(paths.Length, "video")} selected." :
        selected <= 1 ? $"Selected: {Path.GetFileName(paths[0])}" :
        mode == VideoBrowserMode.Crop ? $"{selected} selected. Only {Path.GetFileName(paths[0])}, selected first, will be used." :
        $"{selected} selected. {Path.GetFileName(paths[0])} is the newest and will be used.";
    private void UpdateSelection()
    {
        var selection = Selected();
        var paths = VideoBrowser.Choose(selection, _mode);
        bool folder = selection is [{ Folder: true }];
        _open.IsEnabled = !_checking && (paths.Length > 0 || folder);
        if (selection.Length > 0 && !_holdNotice) _notice = "";
        string text = _notice.Length > 0 ? _notice : SelectionText(_mode, selection.Length, paths, folder);
        _status.Text = _skippedNotice.Length == 0 ? text : text + " " + _skippedNotice;
        _lastSelected = selection.FirstOrDefault()?.Path;
        QueuePreview(PreviewEntry(selection, paths, _mode));
    }
    private async Task ActivateAsync()
    {
        var selected = Selected();
        if (_navigation != null) { _status.Text = StillLoadingText; return; }
        if (_busy) { _status.Text = "Still working on the last file action…"; return; }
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
            _status.Text = "Checking…";
            existing = await Task.Run(() => VideoBrowser.Existing(paths, CancellationToken.None));
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            _status.Text = "The selected videos could not be checked. Try again or choose another folder.";
            return;
        }
        finally { _checking = false; _open.IsEnabled = !_closing && !_closed && Selected().Length > 0; }
        if (_closing || _closed || listing != _listingVersion || _navigation != null || !selected.SequenceEqual(Selected())) return;
        if (existing.Length != paths.Length) { await NavigateAsync(_folder, keepView: true); _status.Text = "A selected file is gone. Select another video."; return; }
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
