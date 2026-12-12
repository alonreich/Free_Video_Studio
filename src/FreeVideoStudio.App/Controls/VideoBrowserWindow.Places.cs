using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FreeVideoStudio.Core.Infrastructure;
namespace FreeVideoStudio.App.Controls;
internal sealed partial class VideoBrowserWindow
{
    private const string PinsFile = "video_browser_pins.txt";
    private readonly List<string> _pins = [];
    private readonly StackPanel _shortcuts = new() { Spacing = 1 };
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
        places.Children.Add(LocationLink("Home", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        foreach (string drive in Directory.GetLogicalDrives()) places.Children.Add(LocationLink(drive, drive, true));
        Opened += async (_, _) => await LoadPinsAsync();
        return new ScrollViewer { Content = places };
    }
    private Button LocationLink(string name, string path, bool drive = false)
    {
        var link = ActionButton("", () => NavigateAsync(path));
        Compact(link);
        link.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        var content = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8 };
        var icon = Glyph(drive ? "M3 3H19L22 13V19H0V13Z M2 14V17H20V14Z M15 15H18V16H15Z" : "M1 4H9L11 7H23V20H1Z");
        icon.Bind(ForegroundProperty, icon.GetResourceObservable("AppInfoBrush"));
        Place(content, icon, 0);
        Place(content, new TextBlock { Text = name, FontSize = 13, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, 1);
        link.Content = content;
        ToolTip.SetTip(link, path);
        return link;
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
    private Task PinFolderAsync()
    {
        if (_folder.Length > 0 && !_pins.Contains(_folder, StringComparer.OrdinalIgnoreCase))
        {
            _pins.Add(_folder);
            RenderPins(true);
        }
        return Task.CompletedTask;
    }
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
            var unpin = ActionButton("", () =>
            {
                _pins.Remove(path);
                RenderPins(true);
                return Task.CompletedTask;
            });
            IconButton(unpin, "Unpin", "M3 0H17V2H15V9L19 13V15H11V22L9 24V15H1V13L5 9V2H3Z");
            unpin.Width = 26;
            ((PathIcon)unpin.Content!).Width = 12;
            ((PathIcon)unpin.Content!).Height = 14;
            ToolTip.SetTip(unpin, "Unpin " + name);
            Place(row, link, 0);
            Place(row, unpin, 1);
            _shortcuts.Children.Add(row);
        }
    }
}
