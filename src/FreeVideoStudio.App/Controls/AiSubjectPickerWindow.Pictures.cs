using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Controls;

public partial class AiSubjectPickerWindow
{
    public const string PicturesTag = "AIPICKPICS_01";

    public const string RefreshTag = "AIPICKREFRESH_01";

    public const string UnsureAskTag = "AIUNSUREASK_01";

    internal const int MaxPictures = GeminiTrackingService.MaxLocalPictures;

    internal const double UnsureAreaHalfSec = 1.5;

    internal const double VerticalSliderWidth = 52;

    private int _count = 3;
    private readonly string[] _framePaths = Filled(MaxPictures, string.Empty);
    private readonly double[] _frameTimes = new double[MaxPictures];
    private readonly double[] _areaStart = new double[MaxPictures];
    private readonly double[] _areaEnd = new double[MaxPictures];
    private readonly bool[] _unsureSlot = new bool[MaxPictures];
    private readonly List<DiscoveredSubject> _keptAnchors = new();
    private readonly Dictionary<string, Control> _pictureControls = new(StringComparer.Ordinal);
    private bool _askingUnsure;

    internal int PictureCount => _count;

    internal int KeptAnchorCount => _keptAnchors.Count;

    internal bool IsAskingUnsure => _askingUnsure;

    public IReadOnlyList<double> NewMarkTimes => _anchors.Take(_count).Where(a => a?.ExactTimeSec != null).Select(a => a!.ExactTimeSec!.Value).ToList();

    internal Control? PictureControl(string name) => _pictureControls.TryGetValue(name, out var c) ? c : null;

    private int Slot(int frameIndex) => Math.Clamp(frameIndex, 1, Math.Max(1, _count));

    private static T[] Filled<T>(int n, T value)
    {
        var a = new T[n];
        Array.Fill(a, value);
        return a;
    }

    private void LoadPictures(IReadOnlyList<PickerPicture> pictures, IReadOnlyList<Bitmap?>? bitmaps, bool unsure)
    {
        for (int k = 0; k < MaxPictures; k++)
        {
            if (_images[k] is { } img) img.Source = null;
            if (_fullBitmaps[k] is { } old && _ownedBitmaps.Remove(old)) old.Dispose();
            _fullBitmaps[k] = null;
            _frameSk[k]?.Dispose();
            _frameSk[k] = null;
            _anchors[k] = null;
            _frameStates[k] = FrameChoiceState.Unanswered;
            _layouts[k] = null;
        }
        _count = Math.Clamp(pictures.Count, 1, MaxPictures);
        double end = _segmentStartSec + Math.Max(0, _segmentDurationSec);
        for (int k = 0; k < _count; k++)
        {
            _framePaths[k] = pictures[k].Path ?? string.Empty;
            _frameTimes[k] = pictures[k].TimeSec;
            _unsureSlot[k] = unsure;
            if (unsure)
            {
                _areaStart[k] = Math.Max(_segmentStartSec, pictures[k].TimeSec - UnsureAreaHalfSec);
                _areaEnd[k] = Math.Min(end, pictures[k].TimeSec + UnsureAreaHalfSec);
            }
            else
            {
                _areaStart[k] = _segmentStartSec + _segmentDurationSec * k / _count;
                _areaEnd[k] = _segmentStartSec + _segmentDurationSec * (k + 1) / _count;
            }
            _fullBitmaps[k] = Own(bitmaps != null && k < bitmaps.Count && bitmaps[k] != null ? bitmaps[k] : LoadFrameBitmap(_framePaths[k]));
            _frameZoom[k] = DefaultFrameZoom;
            _frameCx[k] = 0.5;
            _frameCy[k] = 0.5;
            _aim[k] = new Point(0.5, 0.5);
            _aimVisible[k] = false;
        }
        BuildPictureViews();
    }

    private string PictureLabel(int i)
    {
        string clock = AiZoomReviewPanel.FormatClock(Math.Max(0, _frameTimes[i] - _segmentStartSec));
        return _unsureSlot[i] ? $"Picture {i + 1} · {clock} · AI unsure here" : $"Picture {i + 1} · {clock}";
    }

    private void BuildPictureViews()
    {
        if (this.FindNameScope()?.Find("PicturesGrid") is not Grid grid) return;
        grid.Children.Clear();
        _pictureControls.Clear();
        Array.Clear(_hitGrids);
        Array.Clear(_viewports);
        Array.Clear(_zoomSliders);
        Array.Clear(_zoomBadges);
        Array.Clear(_nextImageBtns);
        Array.Clear(_images);
        Array.Clear(_canvases);
        Array.Clear(_frameBorders);
        Array.Clear(_badges);

        int rows = _count > 3 ? 2 : 1;
        int cols = _count == 4 ? 2 : Math.Min(3, _count);
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        for (int r = 0; r < rows; r++)
        {
            if (r > 0) grid.RowDefinitions.Add(new RowDefinition(10, GridUnitType.Pixel));
            grid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
        }
        for (int c = 0; c < cols; c++)
        {
            if (c > 0) grid.ColumnDefinitions.Add(new ColumnDefinition(12, GridUnitType.Pixel));
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        }
        for (int i = 0; i < _count; i++)
        {
            var view = BuildPictureView(i);
            Grid.SetRow(view, (i / cols) * 2);
            Grid.SetColumn(view, (i % cols) * 2);
            grid.Children.Add(view);
            WireFrameView(i, _hitGrids[i]);
            UpdateFrameBadge(i + 1);
        }
        if (IsLoaded)
        {
            for (int k = 0; k < _count; k++) LayoutFrame(k);
            RedrawHighlights();
        }
    }

    private T Named<T>(T control, int i, string part) where T : Control
    {
        _pictureControls[$"Frame{i + 1}{part}"] = control;
        return control;
    }

    private Button SideButton(int i, string part, string content, string name, string tip)
    {
        var b = Named(new Button
        {
            Content = content,
            Width = 30,
            MinHeight = 28,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        }, i, part);
        b.Classes.Add("Secondary");
        AutomationProperties.SetName(b, name);
        ToolTip.SetTip(b, tip);
        return b;
    }

    private Button FooterButton(int i, string part, string content, string name, string tip)
    {
        var b = Named(new Button
        {
            Content = content,
            MinHeight = 26,
            Margin = new Thickness(4, 0, 0, 0),
            Cursor = new Cursor(StandardCursorType.Hand),
            [!Button.FontSizeProperty] = new DynamicResourceExtension("AppFontSize11"),
        }, i, part);
        b.Classes.Add("Secondary");
        AutomationProperties.SetName(b, name);
        ToolTip.SetTip(b, tip);
        ToolTip.SetShowOnDisabled(b, true);
        return b;
    }

    private Border BuildPictureView(int i)
    {
        int n = i + 1;
        IBrush scrim = ThemeResources.Brush(this, "AppScrimBrush", Brushes.Black);
        IBrush border = ThemeResources.Brush(this, "AppBorderBrush", Brushes.Gray);

        var time = Named(new TextBlock
        {
            Text = PictureLabel(i),
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = ThemeResources.Brush(this, _unsureSlot[i] ? "AppWarningBrush" : "AppAccentBrush", Brushes.DeepSkyBlue),
            [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize11"),
        }, i, "TimeLabel");
        var header = new Border { Background = scrim, Padding = new Thickness(8, 5), Child = time };

        var image = Named(new Image { Stretch = Stretch.Fill, Source = _fullBitmaps[i] }, i, "Image");
        var stage = new Canvas();
        stage.Children.Add(image);
        var overlay = Named(new Canvas { IsHitTestVisible = false, ClipToBounds = true }, i, "Canvas");
        var layers = new Grid();
        layers.Children.Add(stage);
        layers.Children.Add(overlay);
        var viewport = Named(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
            Background = scrim,
            Child = layers,
        }, i, "Viewport");
        var hit = Named(new Grid
        {
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            ClipToBounds = true,
            Focusable = true,
        }, i, "HitGrid");
        hit.Children.Add(viewport);
        AutomationProperties.SetName(hit, $"Picture {n}. Arrow keys move the aim, Enter marks it, plus and minus zoom.");
        ToolTip.SetTip(hit, $"Click what you want to follow in Picture {n}. Mouse wheel zooms, right or middle drag looks around. Keyboard: arrows aim, Enter marks, + and - zoom, Ctrl+arrows look around.");

        var zoomIn = SideButton(i, "ZoomInBtn", "+", $"Zoom in, Picture {n}", "Zoom in on this picture");
        var slider = Named(new Slider
        {
            Orientation = Orientation.Vertical,
            MinWidth = VerticalSliderWidth,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4),
            Cursor = new Cursor(StandardCursorType.Hand),
        }, i, "ZoomSlider");
        slider.Classes.Add(CenteredSliderClass);
        AutomationProperties.SetName(slider, $"Zoom, Picture {n}");
        ToolTip.SetTip(slider, "Zoom this picture in or out");
        var zoomOut = SideButton(i, "ZoomOutBtn", "−", $"Zoom out, Picture {n}", "Zoom out to see the sides of this picture");
        var zoomReset = SideButton(i, "ZoomResetBtn", "⟲", $"Reset zoom, Picture {n}", "Reset the zoom of this picture");
        zoomReset.Margin = new Thickness(0, 4, 0, 0);
        var zoomBadge = Named(new TextBlock
        {
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            FontWeight = FontWeight.Bold,
            Foreground = ThemeResources.Brush(this, "AppTextPrimaryBrush", Brushes.White),
            [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize11"),
        }, i, "ZoomBadge");
        AutomationProperties.SetName(zoomBadge, $"Zoom level, Picture {n}");
        ToolTip.SetTip(zoomBadge, "How far this picture is zoomed in");
        var side = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto, *, Auto, Auto, Auto"),
            Margin = new Thickness(2, 6, 4, 6),
            MinWidth = VerticalSliderWidth,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        Grid.SetRow(slider, 1);
        Grid.SetRow(zoomOut, 2);
        Grid.SetRow(zoomReset, 3);
        Grid.SetRow(zoomBadge, 4);
        side.Children.Add(zoomIn);
        side.Children.Add(slider);
        side.Children.Add(zoomOut);
        side.Children.Add(zoomReset);
        side.Children.Add(zoomBadge);
        var middle = new Grid { ColumnDefinitions = new ColumnDefinitions("*, Auto") };
        Grid.SetColumn(side, 1);
        middle.Children.Add(hit);
        middle.Children.Add(side);

        var badge = Named(new TextBlock
        {
            Text = NotMarkedBadgeText,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = ThemeResources.Brush(this, "AppTextMutedBrush", Brushes.Gray),
            [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize11"),
        }, i, "Badge");
        AutomationProperties.SetLiveSetting(badge, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(badge, $"Picture {n} status");
        var next = FooterButton(i, "NextImageBtn", "Next image", $"Next image, Picture {n}", NextImageTip);
        next.Content = NextImageContent();
        var clear = FooterButton(i, "ClearBtn", "Clear", $"Clear mark, Picture {n}", "Removes the mark from this picture.");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(next);
        buttons.Children.Add(clear);
        var footerGrid = new Grid { RowDefinitions = new RowDefinitions("Auto, Auto") };
        Grid.SetRow(buttons, 1);
        buttons.Margin = new Thickness(0, 4, 0, 0);
        footerGrid.Children.Add(badge);
        footerGrid.Children.Add(buttons);
        var footer = new Border
        {
            Background = scrim,
            Padding = new Thickness(8, 6),
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = border,
            Child = footerGrid,
        };

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto, *, Auto") };
        Grid.SetRow(middle, 1);
        Grid.SetRow(footer, 2);
        body.Children.Add(header);
        body.Children.Add(middle);
        body.Children.Add(footer);
        var frame = Named(new Border
        {
            Background = ThemeResources.Brush(this, "AppSurfaceSubtleBrush", Brushes.Black),
            BorderBrush = border,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Child = body,
        }, i, "Border");

        _images[i] = image;
        _canvases[i] = overlay;
        _frameBorders[i] = frame;
        _badges[i] = badge;
        _viewports[i] = viewport;
        _hitGrids[i] = hit;
        _zoomSliders[i] = slider;
        _zoomBadges[i] = zoomBadge;
        _nextImageBtns[i] = next;

        int frameIdx = n;
        zoomIn.Click += (_, _) => ZoomFrame(i, _frameZoom[i] * ZoomStep, null);
        zoomOut.Click += (_, _) => ZoomFrame(i, _frameZoom[i] / ZoomStep, null);
        zoomReset.Click += (_, _) => { ResetFrameZoom(i); RedrawHighlights(); };
        next.Click += async (_, _) => await OnNextImageClickedAsync(frameIdx);
        clear.Click += (_, _) => OnFrameClearClicked(frameIdx);
        UpdatePictureButtons(i);
        return frame;
    }

    internal const string NextImageTip = "Shows another random picture from this part of the block.";

    internal const string CenteredSliderClass = "CenteredVertical";

    public const string NextImageRandomTag = "AIPICKNEXT_02";

    private StackPanel NextImageContent()
    {
        var icon = new Avalonia.Controls.Shapes.Path { Width = 12, Height = 12, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        icon.Bind(Avalonia.Controls.Shapes.Path.DataProperty, icon.GetResourceObservable("AppRefreshIconGeometry"));
        icon.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, icon.GetResourceObservable("AppTextPrimaryBrush"));
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        panel.Children.Add(new TextBlock { Text = "Next image", VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(icon);
        return panel;
    }

    internal const string ClearsMarkSuffix = " Clears this picture's mark.";

    internal const string NoVideoTip = "Not available: the source video could not be found.";

    private void UpdatePictureButtons(int i)
    {
        bool hasVideo = !string.IsNullOrEmpty(_videoPath);
        bool marked = _anchors[i] != null;
        if (_nextImageBtns[i] is { } btn)
        {
            btn.IsEnabled = hasVideo && !_loadingNext[i];
            ToolTip.SetTip(btn, !hasVideo ? NoVideoTip : marked ? NextImageTip + ClearsMarkSuffix : NextImageTip);
        }
    }

    internal static double RandomTimeInArea(double areaStart, double areaEnd, double current, Random rng)
    {
        double span = Math.Max(0, areaEnd - areaStart);
        if (span < 0.2) return Math.Clamp(current, areaStart, Math.Max(areaStart, areaEnd));
        for (int attempt = 0; attempt < 6; attempt++)
        {
            double t = areaStart + rng.NextDouble() * span;
            if (Math.Abs(t - current) >= Math.Min(0.5, span / 4)) return t;
        }
        return areaStart + rng.NextDouble() * span;
    }

    internal Task OnNextImageClickedAsync(int frameIndex)
    {
        int i = Slot(frameIndex) - 1;
        return ReplacePictureAsync(i, RandomTimeInArea(_areaStart[i], _areaEnd[i], _frameTimes[i], _rng));
    }

    public async Task<bool> AskAboutUnsureSpotsAsync(IReadOnlyList<double> spotsInSegmentSec, (double TimeSec, DiscoveredSubject Box)? extremeMoment = null)
    {
        if (string.IsNullOrEmpty(_videoPath) || spotsInSegmentSec.Count == 0) return false;
        var pictures = new List<PickerPicture>();
        var bitmaps = new List<Bitmap?>();
        foreach (double rel in spotsInSegmentSec.Take(GeminiTrackingService.MinLocalPictures))
        {
            double t = Math.Clamp(_segmentStartSec + rel, _segmentStartSec, _segmentStartSec + Math.Max(0, _segmentDurationSec));
            try
            {
                var frame = await _frameSource.FetchAsync(_videoPath, t, null, _lifetime.Token);
                if (frame == null) continue;
                pictures.Add(new PickerPicture(frame.Path, t));
                bitmaps.Add(frame.Bitmap);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                RuntimeLog.Swallowed(ex);
            }
        }
        if (pictures.Count == 0 || _closed) return false;
        await EndReviewAsync();
        KeepCurrentMarks();
        if (extremeMoment is { } em) await SetExtremeMomentAsync(em.TimeSec, em.Box);
        BackToMarks();
        _askingUnsure = true;
        LoadPictures(pictures, bitmaps, unsure: true);
        _fixIntro = pictures.Count == 1
            ? "The AI was unsure about one moment. Mark the target in this picture, then press PROCEED. Or press Check result to see the AI's best guess."
            : $"The AI was unsure about {pictures.Count} moments. Mark the target in these pictures, then press PROCEED. Or press Check result to see the AI's best guess.";
        RuntimeLog.Info("AI picker", $"{UnsureAskTag}: asking about {pictures.Count} unsure moment(s); {_keptAnchors.Count} earlier mark(s) kept.");
        UpdateWizardState();
        _hitGrids[0]?.Focus();
        return true;
    }

    private void KeepCurrentMarks()
    {
        for (int k = 0; k < _count; k++)
        {
            if (_anchors[k] is not { } a) continue;
            _keptAnchors.RemoveAll(x => x.ExactTimeSec is double xt && a.ExactTimeSec is double at && Math.Abs(xt - at) < 0.05);
            _keptAnchors.Add(a);
        }
    }

    private void OnUseResultClicked()
    {
        if (_state != PickerState.Mark || !_askingUnsure) return;
        Choice = AiPickerChoice.UseResult;
        ShowTracking("Getting your result ready…");
        _choiceTcs.TrySetResult(AiPickerChoice.UseResult);
    }

    private int MarkedCount => _keptAnchors.Count + _anchors.Take(_count).Count(a => a != null);

    private IEnumerable<DiscoveredSubject> AllMarks()
    {
        foreach (var a in _keptAnchors) yield return a;
        for (int k = 0; k < _count; k++)
            if (_anchors[k] is { } a) yield return a;
    }
}
