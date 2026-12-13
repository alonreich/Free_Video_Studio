using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Infrastructure;
namespace FreeVideoStudio.App.Controls;
internal sealed partial class VideoBrowserWindow
{
    private const string PinsFile = "video_browser_pins.txt";
    private readonly List<string> _pins = [];
    private readonly StackPanel _shortcuts = new() { Spacing = 1 };
    private readonly StackPanel _drives = new() { Spacing = 1 };
    private int _driveVersion;
    private Button? _home;
    private bool _pinsChanged;
    private ScrollViewer BuildPlaces()
    {
        var places = new StackPanel { Spacing = 3 };
        places.Children.Add(new TextBlock { Text = "Quick access", FontWeight = FontWeight.SemiBold });
        places.Children.Add(_shortcuts);
        var line = new Border { Height = 1, Margin = new Thickness(3,16,10,14) };
        line.Bind(BackgroundProperty, line.GetResourceObservable("AppBorderBrush"));
        places.Children.Add(line);
        places.Children.Add(new TextBlock { Text = "This PC", FontWeight = FontWeight.SemiBold });
        _home = LocationLink("Home", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        places.Children.Add(_home);
        places.Children.Add(_drives);
        Opened += async (_, _) => await LoadPinsAsync();
        Opened += (_, _) => RefreshDrivesAsync().Forget("The drive list could not load.");
        return new ScrollViewer { Content = places };
    }
    private Button LocationLink(string name, string path, bool drive = false)
    {
        var link = ActionButton("", () => NavigateAsync(path));
        Compact(link);
        link.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        var content = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8 };
        var icon = Glyph(drive ? "M3 3H19L22 13V19H0V13Z M2 14V17H20V14Z M15 15H18V16H15Z" : FolderGeometry);
        icon.Bind(ForegroundProperty, icon.GetResourceObservable("AppInfoBrush"));
        Place(content, icon, 0);
        Place(content, new TextBlock { Text = name, FontSize = FreeVideoStudio.App.Infrastructure.ThemeManager.ScaledFontSize(13), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, 1);
        link.Content = content;
        link.Tag = path;
        ToolTip.SetTip(link, path);
        return link;
    }
    internal static bool SamePlace(string a, string b) =>
        a.Length > 0 && b.Length > 0 && string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
    private void MarkPlaces()
    {
        var links = _shortcuts.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<Button>().Take(1))
            .Concat(_drives.Children.OfType<Button>());
        if (_home != null) links = links.Append(_home);
        foreach (var link in links)
        {
            bool current = link.Tag is string path && SamePlace(path, _folder);
            link.ClearValue(BackgroundProperty);
            if (current) link.Bind(BackgroundProperty, link.GetResourceObservable("AppListBoxSelectedBrush"));
            else link.Background = Brushes.Transparent;
            link.FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal;
            Avalonia.Automation.AutomationProperties.SetItemStatus(link, current ? "Current folder" : null);
        }
    }
    internal static string DriveLabel(string root, string volume, DriveType type)
    {
        string name = volume.Trim().Length > 0 ? volume.Trim() : type switch
        {
            DriveType.Removable => "USB Drive",
            DriveType.Network => "Network Drive",
            DriveType.CDRom => "DVD Drive",
            _ => "Local Disk"
        };
        return $"{name} ({root.TrimEnd('\\', '/')})";
    }
    private static async Task<(string Root, string? Label)> ProbeDriveAsync(string root)
    {
        try
        {
            return await Task.Run(() =>
            {
                var info = new DriveInfo(root);
                return (root, info.IsReady ? DriveLabel(root, info.VolumeLabel, info.DriveType) : null);
            }).WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            RuntimeLog.SwallowedThrottled(ex);
            return (root, DriveLabel(root, "", DriveType.Unknown));
        }
    }
    private async Task RefreshDrivesAsync()
    {
        int version = ++_driveVersion;
        string[] roots = await Task.Run(Directory.GetLogicalDrives);
        var drives = await Task.WhenAll(roots.Select(ProbeDriveAsync));
        if (version != _driveVersion || _closing || _closed) return;
        _drives.Children.Clear();
        foreach (var (root, label) in drives)
            if (label != null) _drives.Children.Add(LocationLink(label, root, true));
        MarkPlaces();
    }
    private async Task LoadPinsAsync()
    {
        string saved = UiStateStore.ReadText(PinsFile);
        bool imported = false;
        string[] paths;
        try
        {
            if (saved.StartsWith("v1\n", StringComparison.Ordinal)) paths = saved[3..].Split('\n', StringSplitOptions.RemoveEmptyEntries);
            else
            {
                paths = await VideoBrowserShell.OnSta(VideoBrowserShell.QuickAccess).WaitAsync(TimeSpan.FromSeconds(8));
                imported = true;
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            paths = [Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)];
        }
        if (_closed || _closing) return;
        foreach (var path in paths.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!_pins.Contains(path, StringComparer.OrdinalIgnoreCase)) _pins.Add(path);
        RenderPins(imported || _pinsChanged);
    }
    private const string PinGeometry = "M3 0H17V2H15V9L19 13V15H11V22L9 24V15H1V13L5 9V2H3Z";
    private const string UnpinGeometry = PinGeometry + " M0 2L2 0 22 22 20 24Z";
    private static PathIcon PinGlyph()
    {
        var icon = Glyph(PinGeometry);
        icon.Width = 10;
        icon.Height = 12;
        return icon;
    }
    private void BuildPinButton()
    {
        var content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(PinGlyph());
        content.Children.Add(new TextBlock { Text = "Pin folder", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        _pin.Content = content;
        Compact(_pin);
        _pin.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        _pin.Click += async (_, _) => await PinFolderAsync();
        UpdatePinButton();
    }
    private void UpdatePinButton()
    {
        bool pinned = _folder.Length > 0 && _pins.Contains(_folder, StringComparer.OrdinalIgnoreCase);
        _pin.IsEnabled = _folder.Length > 0 && !pinned;
        string tip = pinned ? "This folder is already in Quick access" : "Add this folder to Quick access";
        ToolTip.SetTip(_pin, tip);
        Avalonia.Automation.AutomationProperties.SetName(_pin, "Pin folder");
    }
    private Task PinFolderAsync()
    {
        if (_folder.Length > 0 && !_pins.Contains(_folder, StringComparer.OrdinalIgnoreCase)) ChangePin(_folder, true);
        return Task.CompletedTask;
    }
    internal static List<string> MergePins(string saved, IEnumerable<string> fallback, string path, bool add)
    {
        List<string> pins = saved.StartsWith("v1\n", StringComparison.Ordinal)
            ? [.. saved[3..].Split('\n', StringSplitOptions.RemoveEmptyEntries)]
            : [.. fallback];
        pins.RemoveAll(pin => string.Equals(pin, path, StringComparison.OrdinalIgnoreCase));
        if (add) pins.Add(path);
        return pins;
    }
    private void ChangePin(string path, bool add)
    {
        var merged = MergePins(UiStateStore.ReadText(PinsFile), _pins, path, add);
        _pins.Clear();
        _pins.AddRange(merged);
        RenderPins(true);
    }
    internal static string UnpinnedText(string name) => $"Removed {name} from Quick access.";
    private void RenderPins(bool save)
    {
        if (save)
        {
            _pinsChanged = true;
            UiStateStore.WriteText(PinsFile, "v1\n" + string.Join("\n", _pins));
        }
        _shortcuts.Children.Clear();
        foreach (string path in _pins)
        {
            var row = new Grid { ColumnDefinitions = new("*,Auto") };
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var link = LocationLink(name.Length == 0 ? path : name, path);
            string shown = name.Length == 0 ? path : name;
            var unpin = ActionButton("", () =>
            {
                ChangePin(path, false);
                _notice = UnpinnedText(shown);
                _status.Text = _notice;
                return Task.CompletedTask;
            });
            IconButton(unpin, "Unpin " + shown, UnpinGeometry);
            ((PathIcon)unpin.Content!).Width = 12;
            ((PathIcon)unpin.Content!).Height = 13;
            unpin.Width = 24;
            unpin.Opacity = 0;
            void Show() => unpin.Opacity = row.IsPointerOver || row.IsKeyboardFocusWithin ? 1 : 0;
            row.PointerEntered += (_, _) => Show();
            row.PointerExited += (_, _) => Show();
            row.GotFocus += (_, _) => Show();
            row.LostFocus += (_, _) => Show();
            Place(row, link, 0);
            Place(row, unpin, 1);
            _shortcuts.Children.Add(row);
        }
        UpdatePinButton();
        MarkPlaces();
    }
}
