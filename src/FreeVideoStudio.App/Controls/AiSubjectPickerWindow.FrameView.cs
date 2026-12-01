using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.Media;
using SkiaSharp;

namespace FreeVideoStudio.App.Controls;

internal readonly record struct PickerFrameLayout(double OffsetX, double OffsetY, double Width, double Height, double ViewW, double ViewH);

internal readonly record struct PickerRegion(double X0, double Y0, double X1, double Y1);

public partial class AiSubjectPickerWindow
{
    public const string FrameZoomTag = "AIPICKZOOM_01";

    public const string NextImageTag = "AIPICKNEXT_01";

    public const string ZoomedSnapTag = "AIPICKSNAPZOOM_01";

    public const string KeyboardMarkTag = "AIPICKKEYS_01";

    internal const double DefaultFrameZoom = 1.7;

    internal const double MaxFrameZoom = 6.0;

    internal const double MarkedBoxViewShare = 0.4;

    internal const double FirstMarkMaxZoom = 3.0;

    internal const double ZoomStep = 1.25;

    internal const int SnapAnalysisWidth = 320;

    internal const double AimStep = 0.03;

    internal const double AimBigStep = 0.12;

    internal static double PortraitViewAspect => (double)CoordinateConstants.InternalW / CoordinateConstants.InternalH;

    private readonly double[] _frameZoom = Filled(MaxPictures, DefaultFrameZoom);
    private readonly double[] _frameCx = Filled(MaxPictures, 0.5);
    private readonly double[] _frameCy = Filled(MaxPictures, 0.5);
    private readonly Point[] _aim = Filled(MaxPictures, new Point(0.5, 0.5));
    private readonly bool[] _aimVisible = new bool[MaxPictures];
    private readonly PickerFrameLayout?[] _layouts = new PickerFrameLayout?[MaxPictures];
    private readonly Grid?[] _hitGrids = new Grid?[MaxPictures];
    private readonly Border?[] _viewports = new Border?[MaxPictures];
    private readonly Slider?[] _zoomSliders = new Slider?[MaxPictures];
    private readonly TextBlock?[] _zoomBadges = new TextBlock?[MaxPictures];
    private readonly Button?[] _nextImageBtns = new Button?[MaxPictures];
    private readonly SKBitmap?[] _frameSk = new SKBitmap?[MaxPictures];
    private readonly bool[] _loadingNext = new bool[MaxPictures];
    private readonly AiPickerFrameSource _frameSource = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Random _rng = new();
    private bool _portrait;
    private string? _videoPath;
    private bool _syncingSlider;
    private int _panFrame = -1;
    private Point _panLast;

    internal bool IsPortraitView => _portrait;

    internal double FrameZoomOf(int frameIndex) => _frameZoom[Slot(frameIndex) - 1];

    internal string ZoomBadgeTextOf(int frameIndex) => _zoomBadges[Slot(frameIndex) - 1]?.Text ?? string.Empty;

    internal double ZoomSliderValueOf(int frameIndex) => _zoomSliders[Slot(frameIndex) - 1]?.Value ?? double.NaN;

    internal PickerFrameLayout? LayoutOf(int frameIndex) => _layouts[Slot(frameIndex) - 1];

    internal DiscoveredSubject? AnchorOf(int frameIndex) => _anchors[Slot(frameIndex) - 1];

    public string FramePathAt(int frameIndex) => _framePaths[Slot(frameIndex) - 1];

    public double FrameTimeAt(int frameIndex) => _frameTimes[Slot(frameIndex) - 1];

    internal static string FormatZoom(double zoom) => zoom.ToString("0.0", CultureInfo.InvariantCulture) + "×";

    internal static double MinFrameZoom(bool portrait, double sourceAspect)
        => portrait && sourceAspect > 0 ? Math.Min(1.0, PortraitViewAspect / sourceAspect) : 1.0;

    internal static (double W, double H) ViewportSize(double availW, double availH, double aspect)
    {
        if (availW <= 0 || availH <= 0 || aspect <= 0) return (0, 0);
        return availW / availH > aspect ? (availH * aspect, availH) : (availW, availW / aspect);
    }

    private static double ClampCenter(double c, double view, double image)
        => image <= view ? 0.5 : Math.Clamp(c, view / 2.0 / image, 1.0 - view / 2.0 / image);

    internal static (PickerFrameLayout Layout, double Cx, double Cy) ComputeLayout(
        double viewW, double viewH, double sourceAspect, double zoom, double cx, double cy)
    {
        double h = viewH * zoom, w = h * sourceAspect;
        cx = ClampCenter(cx, viewW, w);
        cy = ClampCenter(cy, viewH, h);
        return (new PickerFrameLayout(viewW / 2.0 - cx * w, viewH / 2.0 - cy * h, w, h, viewW, viewH), cx, cy);
    }

    internal static PickerRegion VisibleRegion(PickerFrameLayout l)
        => new(
            Math.Clamp(-l.OffsetX / l.Width, 0, 1),
            Math.Clamp(-l.OffsetY / l.Height, 0, 1),
            Math.Clamp((l.ViewW - l.OffsetX) / l.Width, 0, 1),
            Math.Clamp((l.ViewH - l.OffsetY) / l.Height, 0, 1));

    internal static (int Ymin, int Xmin, int Ymax, int Xmax) MapLocalBox(PickerRegion r, int ymin, int xmin, int ymax, int xmax)
    {
        double rw = Math.Max(1e-6, r.X1 - r.X0), rh = Math.Max(1e-6, r.Y1 - r.Y0);
        int gx0 = (int)Math.Round((r.X0 + xmin / 1000.0 * rw) * 1000.0);
        int gy0 = (int)Math.Round((r.Y0 + ymin / 1000.0 * rh) * 1000.0);
        int gx1 = (int)Math.Round((r.X0 + xmax / 1000.0 * rw) * 1000.0);
        int gy1 = (int)Math.Round((r.Y0 + ymax / 1000.0 * rh) * 1000.0);
        gx0 = Math.Clamp(gx0, 0, 998);
        gy0 = Math.Clamp(gy0, 0, 998);
        gx1 = Math.Clamp(Math.Max(gx0 + 2, gx1), 2, 1000);
        gy1 = Math.Clamp(Math.Max(gy0 + 2, gy1), 2, 1000);
        return (gy0, gx0, gy1, gx1);
    }

    private double SourceAspect(int i)
        => _fullBitmaps[i] is { } b && b.Size.Height > 0 ? b.Size.Width / b.Size.Height : _sourceW / (double)Math.Max(1, _sourceH);

    private double ViewAspect(int i) => _portrait ? PortraitViewAspect : SourceAspect(i);

    private double MinZoomOf(int i) => MinFrameZoom(_portrait, SourceAspect(i));

    private void WireFrameView(int i, Grid? hitGrid)
    {
        _hitGrids[i] = hitGrid;
        if (hitGrid != null)
        {
            hitGrid.SizeChanged += (_, _) => { LayoutFrame(i); RedrawHighlights(); };
            hitGrid.PointerPressed += (_, e) => OnFramePointerPressed(i, hitGrid, e);
            hitGrid.PointerMoved += (_, e) => OnFramePointerMoved(i, hitGrid, e);
            hitGrid.PointerReleased += (_, e) =>
            {
                if (_panFrame != i) return;
                _panFrame = -1;
                e.Pointer.Capture(null);
            };
            hitGrid.PointerWheelChanged += (_, e) =>
            {
                if (_viewports[i] is not { } vp || _state != PickerState.Mark) return;
                ZoomFrame(i, _frameZoom[i] * Math.Pow(1.2, e.Delta.Y), e.GetPosition(vp));
                e.Handled = true;
            };
            hitGrid.GotFocus += (_, _) => { _aimVisible[i] = true; RedrawHighlights(); };
            hitGrid.LostFocus += (_, _) => { _aimVisible[i] = false; RedrawHighlights(); };
            hitGrid.KeyDown += (_, e) => { if (OnFrameKeyDown(i, e.Key, e.KeyModifiers)) e.Handled = true; };
        }

        if (_zoomSliders[i] is { } slider)
        {
            slider.Minimum = MinZoomOf(i);
            slider.Maximum = MaxFrameZoom;
            slider.Value = _frameZoom[i];
            slider.PropertyChanged += (_, e) =>
            {
                if (e.Property != Slider.ValueProperty || _syncingSlider) return;
                ZoomFrame(i, slider.Value, null);
            };
        }
        UpdateZoomIndicator(i);
    }

    internal bool OnFrameKeyDown(int i, Key key, KeyModifiers mods)
    {
        if (_state != PickerState.Mark || _layouts[i] is not { } l) return false;
        bool ctrl = mods.HasFlag(KeyModifiers.Control);
        double step = mods.HasFlag(KeyModifiers.Shift) ? AimBigStep : AimStep;
        double dx = key switch { Key.Left => -1, Key.Right => 1, _ => 0 };
        double dy = key switch { Key.Up => -1, Key.Down => 1, _ => 0 };
        if (dx != 0 || dy != 0)
        {
            if (ctrl)
            {
                _frameCx[i] += dx * step * l.ViewW / l.Width;
                _frameCy[i] += dy * step * l.ViewH / l.Height;
                LayoutFrame(i);
            }
            else
            {
                _aim[i] = new Point(Math.Clamp(_aim[i].X + dx * step, 0, 1), Math.Clamp(_aim[i].Y + dy * step, 0, 1));
            }
            _aimVisible[i] = true;
            RedrawHighlights();
            return true;
        }
        Point aimPx = new(_aim[i].X * l.ViewW, _aim[i].Y * l.ViewH);
        switch (key)
        {
            case Key.Enter:
            case Key.Space:
                MarkAt(i + 1, aimPx);
                _aim[i] = new Point(0.5, 0.5);
                RedrawHighlights();
                return true;
            case Key.OemPlus:
            case Key.Add:
                ZoomFrame(i, _frameZoom[i] * ZoomStep, aimPx);
                return true;
            case Key.OemMinus:
            case Key.Subtract:
                ZoomFrame(i, _frameZoom[i] / ZoomStep, aimPx);
                return true;
            case Key.D0:
            case Key.NumPad0:
                ResetFrameZoom(i);
                RedrawHighlights();
                return true;
            default:
                return false;
        }
    }

    private void DrawAimMarkers()
    {
        for (int i = 0; i < _count; i++)
        {
            if (!_aimVisible[i] || _state != PickerState.Mark || _canvases[i] is not { } canvas || _layouts[i] is not { } l) continue;
            double x = _aim[i].X * l.ViewW, y = _aim[i].Y * l.ViewH;
            var brush = ThemeResources.Brush(this, "AppAccentBrush", Brushes.DeepSkyBlue);
            canvas.Children.Add(new Line { StartPoint = new Point(x - 14, y), EndPoint = new Point(x + 14, y), Stroke = brush, StrokeThickness = 2.5 });
            canvas.Children.Add(new Line { StartPoint = new Point(x, y - 14), EndPoint = new Point(x, y + 14), Stroke = brush, StrokeThickness = 2.5 });
            var ring = new Ellipse { Width = 18, Height = 18, Stroke = Brushes.White, StrokeThickness = 1.5 };
            Canvas.SetLeft(ring, x - 9);
            Canvas.SetTop(ring, y - 9);
            canvas.Children.Add(ring);
        }
    }

    private void OnFramePointerPressed(int i, Grid hitGrid, PointerPressedEventArgs e)
    {
        if (_state != PickerState.Mark) return;
        var props = e.GetCurrentPoint(hitGrid).Properties;
        if (props.IsLeftButtonPressed)
        {
            if (_viewports[i] is { } vp) MarkAt(i + 1, e.GetPosition(vp));
            return;
        }
        if (!props.IsMiddleButtonPressed && !props.IsRightButtonPressed) return;
        _panFrame = i;
        _panLast = e.GetPosition(hitGrid);
        e.Pointer.Capture(hitGrid);
        e.Handled = true;
    }

    private void OnFramePointerMoved(int i, Grid hitGrid, PointerEventArgs e)
    {
        if (_panFrame != i || _layouts[i] is not { } l) return;
        var p = e.GetPosition(hitGrid);
        _frameCx[i] -= (p.X - _panLast.X) / l.Width;
        _frameCy[i] -= (p.Y - _panLast.Y) / l.Height;
        _panLast = p;
        LayoutFrame(i);
        RedrawHighlights();
    }

    internal void ZoomFrame(int i, double zoom, Point? anchor)
    {
        zoom = Math.Clamp(zoom, MinZoomOf(i), MaxFrameZoom);
        if (anchor is { } p && _layouts[i] is { } l && l.Width > 0 && l.Height > 0)
        {
            double sx = (p.X - l.OffsetX) / l.Width, sy = (p.Y - l.OffsetY) / l.Height;
            double h2 = l.ViewH * zoom, w2 = h2 * SourceAspect(i);
            _frameCx[i] = (l.ViewW / 2.0 - (p.X - sx * w2)) / w2;
            _frameCy[i] = (l.ViewH / 2.0 - (p.Y - sy * h2)) / h2;
        }
        _frameZoom[i] = zoom;
        LayoutFrame(i);
        RedrawHighlights();
    }

    internal void ResetFrameZoom(int i)
    {
        _frameZoom[i] = Math.Clamp(DefaultFrameZoom, MinZoomOf(i), MaxFrameZoom);
        _frameCx[i] = 0.5;
        _frameCy[i] = 0.5;
        LayoutFrame(i);
        UpdateZoomIndicator(i);
    }

    private void ZoomToMarked(int i, DiscoveredSubject sub)
    {
        double wn = Math.Max(0.01, (sub.Xmax - sub.Xmin) / 1000.0);
        double hn = Math.Max(0.01, (sub.Ymax - sub.Ymin) / 1000.0);
        double share = Math.Max(hn, wn * SourceAspect(i) / ViewAspect(i));
        double target = MarkedBoxViewShare / share;
        if (target > _frameZoom[i]) _frameZoom[i] = Math.Min(target, FirstMarkMaxZoom);
        _frameCx[i] = (sub.Xmin + sub.Xmax) / 2000.0;
        _frameCy[i] = (sub.Ymin + sub.Ymax) / 2000.0;
        LayoutFrame(i);
    }

    private (int Ymin, int Xmin, int Ymax, int Xmax) SnapInView(int i, int frameIndex, double nx, double ny, PickerRegion r)
    {
        double rw = Math.Max(1e-6, r.X1 - r.X0), rh = Math.Max(1e-6, r.Y1 - r.Y0);
        int aw = SnapAnalysisWidth;
        int ah = Math.Clamp((int)Math.Round(aw * rh * _sourceH / (rw * _sourceW)), 60, 640);
        byte[] rgb = RegionRgb(FrameSk(i), r, aw, ah);
        int lx = (int)Math.Round(Math.Clamp((nx - r.X0) / rw, 0, 1) * 1000.0);
        int ly = (int)Math.Round(Math.Clamp((ny - r.Y0) / rh, 0, 1) * 1000.0);
        var snapped = LocalSubjectDiscovery.SnapAtPoint(rgb, aw, ah, frameIndex, lx, ly, _subjects.Count + 1, _profile);
        return MapLocalBox(r, snapped.Ymin, snapped.Xmin, snapped.Ymax, snapped.Xmax);
    }

    private SKBitmap? FrameSk(int i)
    {
        if (_frameSk[i] != null) return _frameSk[i];
        string path = _framePaths[i];
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            _frameSk[i] = SKBitmap.Decode(path);
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
        }
        return _frameSk[i];
    }

    internal static byte[] RegionRgb(SKBitmap? src, PickerRegion r, int w, int h)
    {
        var rgb = Array.Empty<byte>();
        if (src == null || src.Width <= 0 || src.Height <= 0 || w <= 0 || h <= 0) return rgb;
        try
        {
            int x0 = (int)Math.Floor(r.X0 * src.Width), y0 = (int)Math.Floor(r.Y0 * src.Height);
            int x1 = Math.Max(x0 + 1, (int)Math.Ceiling(r.X1 * src.Width)), y1 = Math.Max(y0 + 1, (int)Math.Ceiling(r.Y1 * src.Height));
            using var crop = new SKBitmap();
            if (!src.ExtractSubset(crop, new SKRectI(x0, y0, Math.Min(src.Width, x1), Math.Min(src.Height, y1)))) return rgb;
            using var scaled = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque));
            if (!crop.ScalePixels(scaled, new SKSamplingOptions(SKFilterMode.Linear))) return rgb;
            ReadOnlySpan<byte> px = scaled.GetPixelSpan();
            rgb = new byte[w * h * 3];
            for (int p = 0; p < w * h; p++)
            {
                rgb[p * 3] = px[p * 4];
                rgb[p * 3 + 1] = px[p * 4 + 1];
                rgb[p * 3 + 2] = px[p * 4 + 2];
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            return Array.Empty<byte>();
        }
        return rgb;
    }

    private void LayoutFrame(int i)
    {
        if (_hitGrids[i] is not { } hit || _viewports[i] is not { } vp || _images[i] is not { } img || _fullBitmaps[i] is null)
        {
            _layouts[i] = null;
            UpdateZoomIndicator(i);
            return;
        }
        double aw = hit.Bounds.Width - 8, ah = hit.Bounds.Height - 8;
        if (aw < 8 || ah < 8) { UpdateZoomIndicator(i); return; }
        var (vw, vh) = ViewportSize(aw, ah, ViewAspect(i));
        if (vw <= 0 || vh <= 0) return;
        vp.Width = vw;
        vp.Height = vh;
        _frameZoom[i] = Math.Clamp(_frameZoom[i], MinZoomOf(i), MaxFrameZoom);
        var (l, cx, cy) = ComputeLayout(vw, vh, SourceAspect(i), _frameZoom[i], _frameCx[i], _frameCy[i]);
        _frameCx[i] = cx;
        _frameCy[i] = cy;
        _layouts[i] = l;
        img.Width = l.Width;
        img.Height = l.Height;
        Canvas.SetLeft(img, l.OffsetX);
        Canvas.SetTop(img, l.OffsetY);
        UpdateZoomIndicator(i);
    }

    private void UpdateZoomIndicator(int i)
    {
        _frameZoom[i] = Math.Clamp(_frameZoom[i], MinZoomOf(i), MaxFrameZoom);
        if (_zoomSliders[i] is { } slider)
        {
            _syncingSlider = true;
            slider.Minimum = MinZoomOf(i);
            slider.Maximum = MaxFrameZoom;
            slider.Value = _frameZoom[i];
            _syncingSlider = false;
        }
        if (_zoomBadges[i] is { } badge) badge.Text = FormatZoom(_frameZoom[i]);
    }

    private void DropFrameSubjects(int frameIndex)
    {
        for (int k = _subjects.Count - 1; k >= 0; k--)
        {
            if (_subjects[k].FrameIndex != frameIndex) continue;
            var sub = _subjects[k];
            _subjects.RemoveAt(k);
            _suggestions.Remove(sub);
            int c = _cards.FindIndex(x => x.Subject == sub);
            if (c >= 0)
            {
                _container?.Children.Remove(_cards[c].Card);
                _cards.RemoveAt(c);
            }
        }
        _anchors[frameIndex - 1] = null;
        if (_hovered?.FrameIndex == frameIndex) _hovered = null;
        if (_currentSelected != null && _currentSelected.FrameIndex == frameIndex)
        {
            _currentSelected = Array.Find(_anchors, a => a != null);
            SelectedSubject = _currentSelected;
        }
        if (_cards.Count == 0 && this.FindNameScope()?.Find("SuggestionsRow") is Border row) row.IsVisible = false;
    }

    private async Task<bool> ReplacePictureAsync(int i, double t)
    {
        int frameIndex = i + 1;
        if (_loadingNext[i] || string.IsNullOrEmpty(_videoPath) || !File.Exists(_videoPath)) return false;
        _loadingNext[i] = true;
        UpdatePictureButtons(i);
        if (_badges[i] is { } loadingBadge) loadingBadge.Text = "Loading another picture…";
        try
        {
            PickerFrame? frame = await _frameSource.FetchAsync(_videoPath, t, string.IsNullOrEmpty(_framePaths[i]) ? null : _framePaths[i], _lifetime.Token);
            if (frame == null)
            {
                if (_lifetime.IsCancellationRequested) return false;
                UpdateFrameBadge(frameIndex);
                if (_badges[i] is { } b) b.Text = "Could not load another picture. Try again.";
                return false;
            }
            _framePaths[i] = frame.Path;
            Bitmap? previous = _fullBitmaps[i];
            _fullBitmaps[i] = Own(frame.Bitmap);
            _frameSk[i]?.Dispose();
            _frameSk[i] = null;
            _frameTimes[i] = t;
            if (_images[i] is { } img) img.Source = frame.Bitmap;
            DropFrameSubjects(frameIndex);
            Release(previous);
            _frameStates[i] = FrameChoiceState.Unanswered;
            ResetFrameZoom(i);
            if (_pictureControls.TryGetValue($"Frame{frameIndex}TimeLabel", out var lbl) && lbl is TextBlock timeLabel) timeLabel.Text = PictureLabel(i);
            UpdateFrameBadge(frameIndex);
            UpdateWizardState();
            RedrawHighlights();
            return true;
        }
        catch (OperationCanceledException)
        {
            RuntimeLog.Info("AI picker", "Loading another picture stopped because the picker closed.");
            return false;
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            if (_badges[i] is { } b) b.Text = "Could not load another picture. Try again.";
            return false;
        }
        finally
        {
            _loadingNext[i] = false;
            UpdatePictureButtons(i);
        }
    }

    private void OnPickerClosed()
    {
        _closed = true;
        _choiceTcs.TrySetResult(Choice);
        _reviewTcs?.TrySetResult(AiZoomPreviewAction.Discard);
        if (_reviewPanel != null) _reviewPanel.StopAsync().Forget();
        _lifetime.Cancel();
        ReleaseAllBitmaps();
        _frameSource.DeleteOwned();
        _lifetime.Dispose();
    }

    public const string BoundsKey = "AiSubjectPickerBounds";

    public Task<bool> ShowOverAsync(Window owner)
    {
        OwnerSizedDialog.Prepare(this, owner, BoundsKey);
        return ShowDialog<bool>(owner);
    }
}
