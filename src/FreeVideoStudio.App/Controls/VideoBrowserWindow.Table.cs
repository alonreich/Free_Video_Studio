using System;
using System.Linq;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FreeVideoStudio.Core.Infrastructure;
namespace FreeVideoStudio.App.Controls;
internal sealed partial class VideoBrowserWindow
{
    private static readonly int[] DisplayOrder = [0, 2, 1, 3];
    private static readonly string[] Labels = ["Name", "Date modified", "Size", "Date created"];
    internal static readonly string[] DateFormats = ["DD/MM/YYYY", "MM/DD/YYYY", "DD Month YYYY", "Windows format"];
    private readonly TextBlock _empty = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, IsVisible = false, IsHitTestVisible = false };
    private readonly int[] _widths = [340, 180, 90, 180];
    private int _visible = 15;
    private int _dateFormat = 3;
    private static void Compact(Button button)
    {
        button.MinWidth = 0;
        button.MinHeight = 0;
        button.Height = FreeVideoStudio.App.Infrastructure.ThemeManager.ScaledFontSize(30);
        button.Padding = new Thickness(6, 2);
        button.FontSize = FreeVideoStudio.App.Infrastructure.ThemeManager.ScaledFontSize(13);
        button.FontWeight = FontWeight.Normal;
        button.Background = Brushes.Transparent;
        button.BorderThickness = new Thickness(0);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.Bind(ForegroundProperty, button.GetResourceObservable("AppTextPrimaryBrush"));
    }
    private readonly TranslateTransform _scroll = new();
    private ScrollViewer? _scroller;
    private const string FolderGeometry = "M1 4H9L11 7H23V20H1Z";
    private static void IconButton(Button button, string name, string data, bool red = false)
    {
        ToolTip.SetTip(button, name);
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        button.Content = Glyph(data, red);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        Compact(button);
    }
    private static PathIcon Glyph(string data, bool red = false)
    {
        var icon = new PathIcon { Data = Geometry.Parse(data), Width = red ? 20 : 16, Height = red ? 18 : 16 };
        icon.Bind(ForegroundProperty, icon.GetResourceObservable(red ? "AppDangerBrush" : "AppTextPrimaryBrush"));
        return icon;
    }
    private void InstallTable(Grid center)
    {
        var style = new Style(selector => selector.OfType<ListBoxItem>());
        style.Setters.Add(new Setter(ListBoxItem.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(MarginProperty, new Thickness(0)));
        style.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Left));
        style.Setters.Add(new Setter(ListBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        _files.Styles.Add(style);
        ScrollViewer.SetHorizontalScrollBarVisibility(_files, ScrollBarVisibility.Auto);
        _headers.HorizontalAlignment = HorizontalAlignment.Left;
        _headers.RenderTransform = _scroll;
        var clip = new Canvas { ClipToBounds = true, Height = 32 };
        clip.Children.Add(_headers);
        Place(center, clip, 0, 1);
        _files.Loaded += (_, _) =>
        {
            var scroll = _files.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            _scroller = scroll;
            if (scroll != null) scroll.ScrollChanged += (_, _) => _scroll.X = -scroll.Offset.X;
        };
        RebuildHeaders();
    }
    private Button ColumnMenu()
    {
        var menu = new StackPanel { Spacing = 5 };
        var columns = new Button { Content = "View", Flyout = new Flyout { Content = menu } };
        Compact(columns);
        ToolTip.SetTip(columns, "Choose columns and the date format");
        columns.HorizontalContentAlignment = HorizontalAlignment.Right;
        foreach (int id in DisplayOrder)
        {
            int bit = 1 << id;
            var check = new CheckBox { Content = Labels[id], IsChecked = (_visible & bit) != 0 };
            check.Click += async (_, _) =>
            {
                if (_visible == bit) { check.IsChecked = true; return; }
                _visible ^= bit;
                if ((_visible & (1 << _sort)) == 0)
                {
                    _sort = DisplayOrder.First(value => (_visible & (1 << value)) != 0);
                    _descending = false;
                }
                RebuildHeaders();
                await RefreshListAsync();
            };
            menu.Children.Add(check);
        }
        menu.Children.Add(new TextBlock { Text = "Date format", Margin = new Thickness(0,6,0,0) });
        var dates = new ComboBox { ItemsSource = DateFormats, SelectedIndex = _dateFormat };
        Avalonia.Automation.AutomationProperties.SetName(dates, "Date format");
        dates.SelectionChanged += async (_, _) =>
        {
            _dateFormat = Math.Clamp(dates.SelectedIndex, 0, DateFormats.Length - 1);
            await RefreshListAsync();
        };
        menu.Children.Add(dates);
        return columns;
    }
    private void RebuildHeaders()
    {
        _headers.Children.Clear();
        _headers.ColumnDefinitions.Clear();
        foreach (int id in DisplayOrder.Where(id => (_visible & (1 << id)) != 0))
        {
            var column = new ColumnDefinition(_widths[id], GridUnitType.Pixel);
            int index = _headers.ColumnDefinitions.Count;
            _headers.ColumnDefinitions.Add(column);
            string arrow = _sort == id ? (_descending ? " ▼" : " ▲") : "";
            var button = ActionButton(Labels[id] + arrow, async () =>
            {
                _descending = _sort == id ? !_descending : id != 0;
                _sort = id;
                RebuildHeaders();
                await RefreshListAsync();
            });
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            Compact(button);
            button.FontWeight = FontWeight.SemiBold;
            button.Height = 32;
            button.Padding = new Thickness(4);
            Avalonia.Automation.AutomationProperties.SetName(button, SortName(id, _sort == id, _descending));
            Avalonia.Automation.AutomationProperties.SetHelpText(button, "Click to sort");
            Place(_headers, button, index);
            var grip = new Thumb { Width = 10, HorizontalAlignment = HorizontalAlignment.Right, Cursor = new Cursor(StandardCursorType.SizeWestEast) };
            grip.Template = new Avalonia.Controls.Templates.FuncControlTemplate<Thumb>((_, _) =>
            {
                var rule = new Border { BorderThickness = new Thickness(0,0,2,0), Background = Brushes.Transparent };
                rule.Bind(Border.BorderBrushProperty, rule.GetResourceObservable("AppBorderBrush"));
                return rule;
            });
            double start = 0;
            grip.DragStarted += (_, _) => start = column.ActualWidth;
            grip.DragDelta += (_, e) =>
            {
                _widths[id] = Math.Clamp((int)(start + e.Vector.X), 78, 1400);
                column.Width = new GridLength(_widths[id]);
            };
            Place(_headers, grip, index);
        }
    }
    internal static string FormatDate(DateTime value, int format) => format == 3
        ? value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
        : value.ToLocalTime().ToString(format switch { 1 => "MM/dd/yyyy HH:mm", 2 => "dd MMMM yyyy HH:mm", _ => "dd/MM/yyyy HH:mm" }, CultureInfo.InvariantCulture);
    internal static string FormatSize(long bytes) => bytes >= 1073741824 ? $"{bytes / 1073741824d:N1} GB" : $"{bytes / 1048576d:N1} MB";
    internal static string SortName(int id, bool sorted, bool descending) => !sorted ? Labels[id] : Labels[id] + ", sorted " + (id switch
    {
        0 => descending ? "Z to A" : "A to Z",
        2 => descending ? "largest first" : "smallest first",
        _ => descending ? "newest first" : "oldest first"
    });
    internal static string Describe(VideoBrowserEntry item, int format, string tag = "") => (item.Folder
        ? $"Folder, {item.Name}, modified {FormatDate(item.Modified, format)}"
        : $"Video, {item.Name}, {FormatSize(item.Size)}, modified {FormatDate(item.Modified, format)}") + (tag.Length == 0 ? "" : $", {tag.ToLowerInvariant()}");
    private string TagFor(VideoBrowserEntry item) => !item.Folder && VideoBrowser.Uses(_inUse, item.Path, false) ? VideoBrowser.InUseTag(_mode) : "";
    internal static string EmptyText(VideoBrowserMode mode, string query, bool folders) =>
        query.Length > 0 ? $"No videos match “{query}”.\nClear the search to see everything here."
        : (folders ? "No videos in this folder.\nOpen a subfolder or choose another place." : "No videos in this folder.\nChoose another place on the left.") +
          $"\nSupported: {string.Join(", ", VideoBrowser.Patterns(mode).Select(pattern => pattern[2..].ToUpperInvariant()))}.";
    private TextBlock BuildEmptyNotice()
    {
        _empty.Bind(TextBlock.ForegroundProperty, _empty.GetResourceObservable("AppTextMutedBrush"));
        _empty.Margin = new Thickness(16, 40, 16, 16);
        _empty.VerticalAlignment = VerticalAlignment.Top;
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        Avalonia.Automation.AutomationProperties.SetLiveSetting(_empty, Avalonia.Automation.AutomationLiveSetting.Polite);
        return _empty;
    }
    private void ShowEmptyNotice(VideoBrowserEntry[] shown, string query)
    {
        bool videos = shown.Any(item => !item.Folder);
        _empty.IsVisible = !videos;
        if (videos) return;
        _empty.Text = EmptyText(_mode, query, shown.Length > 0);
        Grid.SetRow(_empty, shown.Length == 0 ? 2 : 3);
        _empty.Margin = shown.Length == 0 ? new Thickness(16, 40, 16, 16) : new Thickness(16, 12, 16, 8);
    }
    private Grid BuildRow(VideoBrowserEntry item)
    {
        var row = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        foreach (int id in DisplayOrder.Where(id => (_visible & (1 << id)) != 0))
        {
            int index = row.ColumnDefinitions.Count;
            var column = new ColumnDefinition();
            column.Bind(ColumnDefinition.WidthProperty, _headers.ColumnDefinitions[index].GetObservable(ColumnDefinition.WidthProperty));
            row.ColumnDefinitions.Add(column);
            string text = id switch
            {
                0 => item.Name,
                2 => item.Folder ? "" : FormatSize(item.Size),
                _ => FormatDate(id == 1 ? item.Modified : item.Created, _dateFormat)
            };
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var cell = new Border { BorderThickness = new Thickness(0,0,1,1), Padding = new Thickness(7,7), Child = id == 0 ? NameCell(item, label) : label };
            cell.Bind(Border.BorderBrushProperty, cell.GetResourceObservable("AppTableHairlineBrush"));
            Place(row, cell, index);
        }
        ToolTip.SetTip(row, item.Name);
        return row;
    }
    private Control NameCell(VideoBrowserEntry item, TextBlock label)
    {
        string tag = TagFor(item);
        if (!item.Folder && tag.Length == 0) return label;
        var cell = new DockPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
        if (item.Folder)
        {
            var icon = Glyph(FolderGeometry);
            icon.Bind(ForegroundProperty, icon.GetResourceObservable("AppInfoBrush"));
            icon.Margin = new Thickness(0,0,6,0);
            DockPanel.SetDock(icon, Dock.Left);
            cell.Children.Add(icon);
        }
        if (tag.Length > 0)
        {
            var badge = new TextBlock { Text = tag, FontSize = FreeVideoStudio.App.Infrastructure.ThemeManager.ScaledFontSize(12), Margin = new Thickness(6,0,0,0), VerticalAlignment = VerticalAlignment.Center };
            badge.Bind(TextBlock.ForegroundProperty, badge.GetResourceObservable("AppTextMutedBrush"));
            DockPanel.SetDock(badge, Dock.Right);
            cell.Children.Add(badge);
        }
        cell.Children.Add(label);
        return cell;
    }
    private void RestoreLayout()
    {
        int[] values = UiStateStore.ReadText(LayoutFile).Split(',').Select(value => int.TryParse(value, out var n) ? n : 0).ToArray();
        if (values.Length is not (5 or 9 or 10))
        {
            Opened += (_, _) =>
            {
                var display = Screens.ScreenFromWindow(this);
                if (display == null) return;
                double scale = Math.Clamp(display.Bounds.Width / display.Scaling / 1920, 0.75, 4);
                _widths[0] = (int)Math.Round(340 * scale);
                _body.ColumnDefinitions[3].Width = new(Math.Clamp(460 * scale, 200, Math.Max(200, Bounds.Width * 0.4)));
                _headers.ColumnDefinitions[0].Width = new(_widths[0]);
            };
            return;
        }
        _sort = Math.Clamp(values[0], 0, 3);
        _descending = values[1] == 1;
        _widths[1] = Math.Clamp(values[2], 78, 1400);
        _widths[2] = Math.Clamp(values[3], 78, 1400);
        _body.ColumnDefinitions[3].Width = new(Math.Clamp(values[4], 160, 4000));
        if (values.Length == 5) return;
        _widths[0] = Math.Clamp(values[5], 78, 1400);
        _widths[3] = Math.Clamp(values[6], 78, 1400);
        _visible = Math.Clamp(values[7], 1, 15);
        _dateFormat = Math.Clamp(values[8], 0, DateFormats.Length - 1);
        if (values.Length == 10) _level.Value = Math.Clamp(values[9], 0, 100);
    }
    private void SaveLayout() => UiStateStore.WriteText(LayoutFile, string.Join(",", _sort, _descending ? 1 : 0,
        _widths[1], _widths[2], (int)_body.ColumnDefinitions[3].ActualWidth, _widths[0], _widths[3], _visible, _dateFormat, (int)Math.Round(_level.Value)));
}
