using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Controls;

internal readonly record struct FinalShotBox(double X, double Y, double W, double H);

public partial class AiSubjectPickerWindow
{
    public const string FinalShotTag = "AIPICKSHOT_01";

    public const string ZoomLevelTag = "AIPICKZOOMLEVEL_01";

    internal const double FinalShotPanelInnerWidth = 206;

    internal const double FinalShotMaxHeight = 300;

    private int _sourceW = 1920;
    private int _sourceH = 1080;
    private bool _syncingZoomLevel;
    private bool _zoomTouched;
    private Bitmap? _extremeBitmap;
    private DiscoveredSubject? _extremeBox;

    public const string SuggestedZoomTag = "AIPICKZOOMSUGGEST_01";

    internal const double SuggestedZoomShare = 0.75;

    internal const double TargetPadding = 0.15;

    internal static double FitZoom(DiscoveredSubject s, bool portrait, double sourceAspect)
    {
        double w = Math.Max(0.005, (s.Xmax - s.Xmin) / 1000.0) * (1 + 2 * TargetPadding);
        double h = Math.Max(0.005, (s.Ymax - s.Ymin) / 1000.0) * (1 + 2 * TargetPadding);
        double widthRoom = portrait && sourceAspect > 0 ? Math.Min(1.0, PortraitViewAspect / sourceAspect) : 1.0;
        return Math.Max(1.0, Math.Min(widthRoom / w, 1.0 / h));
    }

    internal static double SuggestedZoom(IEnumerable<DiscoveredSubject> marks, bool portrait, double sourceAspect, double min, double max)
    {
        double fit = double.MaxValue;
        foreach (var m in marks) fit = Math.Min(fit, FitZoom(m, portrait, sourceAspect));
        if (fit == double.MaxValue) return min;
        double top = Math.Clamp(fit, min, max);
        return Math.Clamp(min + SuggestedZoomShare * (top - min), min, max);
    }

    internal bool ZoomLevelTouchedForTesting => _zoomTouched;

    private void ApplySuggestedZoom()
    {
        if (_zoomTouched || !HasAnyMark || this.FindNameScope()?.Find("ZoomLevelSlider") is not Slider slider) return;
        double value = SuggestedZoom(AllMarks(), _portrait, _sourceW / (double)Math.Max(1, _sourceH), slider.Minimum, slider.Maximum);
        ChosenZoomStrength = Math.Clamp(value / AiTrajectorySmoother.StrengthToZoom,
            ViewModels.AiZoomTuning.PickerMinStrength, ViewModels.AiZoomTuning.MaxStrength);
        SyncZoomLevel(slider);
    }

    public async Task SetExtremeMomentAsync(double segmentTimeSec, DiscoveredSubject box)
    {
        if (string.IsNullOrEmpty(_videoPath) || _closed) return;
        double t = Math.Clamp(_segmentStartSec + segmentTimeSec, _segmentStartSec, _segmentStartSec + Math.Max(0, _segmentDurationSec));
        try
        {
            var frame = await _frameSource.FetchAsync(_videoPath, t, null, _lifetime.Token);
            if (frame == null) return;
            if (_closed)
            {
                frame.Bitmap.Dispose();
                return;
            }
            if (_extremeBitmap is { } old && _ownedBitmaps.Remove(old)) old.Dispose();
            _extremeBitmap = Own(frame.Bitmap);
            _extremeBox = box with { ExactTimeSec = segmentTimeSec, FrameIndex = 0 };
            UpdateFinalShot();
        }
        catch (OperationCanceledException)
        {
            RuntimeLog.Info("AI picker", "Loading the widest moment stopped because the picker closed.");
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
        }
    }

    internal double EffectiveZoom => AiTrajectorySmoother.EffectiveBaseScale(ChosenZoomStrength, _sourceW, _sourceH, _portrait);

    internal double ZoomLevelMin => AiTrajectorySmoother.EffectiveBaseScale(ViewModels.AiZoomTuning.PickerMinStrength, _sourceW, _sourceH, _portrait);

    internal double ZoomLevelMax => AiTrajectorySmoother.EffectiveBaseScale(ViewModels.AiZoomTuning.MaxStrength, _sourceW, _sourceH, _portrait);

    internal bool ZoomLevelHasEffect => ZoomLevelMin < ZoomLevelMax - 1e-6;

    internal static FinalShotBox FinalShotRect(double targetCx, double targetCy, double scale, bool portrait, double sourceAspect)
    {
        double s = Math.Max(1.0, scale);
        double cropW = 1.0 / s, cropH = 1.0 / s;
        double x0 = Math.Clamp(targetCx - cropW / 2.0, 0, 1 - cropW);
        double y0 = Math.Clamp(targetCy - AiTrajectorySmoother.PreferredTargetY * cropH, 0, 1 - cropH);
        if (!portrait || sourceAspect <= 0) return new FinalShotBox(x0, y0, cropW, cropH);
        double visW = Math.Min(cropW, cropW * PortraitViewAspect / sourceAspect);
        return new FinalShotBox(x0 + (cropW - visW) / 2.0, y0, visW, cropH);
    }

    internal static double EdgeReach(DiscoveredSubject s)
    {
        double cx = (s.Xmin + s.Xmax) / 2000.0, cy = (s.Ymin + s.Ymax) / 2000.0;
        return Math.Max(Math.Abs(cx - 0.5), Math.Abs(cy - 0.5)) * 2.0;
    }

    private void WireZoomLevel()
    {
        var scope = this.FindNameScope();
        if (scope?.Find("ZoomLevelSlider") is not Slider slider) return;
        slider.Minimum = ZoomLevelMin;
        slider.Maximum = Math.Max(ZoomLevelMin + 0.01, ZoomLevelMax);
        slider.SmallChange = 0.05;
        slider.LargeChange = 0.25;
        SyncZoomLevel(slider);
        LayoutBlurScale(slider);
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty || _syncingZoomLevel) return;
            _zoomTouched = true;
            ChosenZoomStrength = Math.Clamp(slider.Value / AiTrajectorySmoother.StrengthToZoom,
                ViewModels.AiZoomTuning.PickerMinStrength, ViewModels.AiZoomTuning.MaxStrength);
            SyncZoomLevelText();
            RedrawHighlights();
        };
        UpdateZoomLevelEnabled();
    }

    private void SyncZoomLevel(Slider slider)
    {
        _syncingZoomLevel = true;
        slider.Value = Math.Clamp(EffectiveZoom, slider.Minimum, slider.Maximum);
        _syncingZoomLevel = false;
        SyncZoomLevelText();
    }

    public const string BlurMarkTag = "AIPICKBLUR_01";

    internal double BlurryFrom => AiTrajectorySmoother.BlurryFromScale(_sourceH);

    internal bool ZoomLevelIsBlurry => EffectiveZoom >= BlurryFrom - 1e-6;

    private void LayoutBlurScale(Slider slider)
    {
        var scope = this.FindNameScope();
        if (scope?.Find("ZoomLevelScale") is not Grid scale) return;
        double span = slider.Maximum - slider.Minimum;
        double sharp = span <= 0 ? 1 : Math.Clamp((BlurryFrom - slider.Minimum) / span, 0, 1);
        scale.ColumnDefinitions[0].Width = new GridLength(Math.Max(sharp, 0.0001), GridUnitType.Star);
        scale.ColumnDefinitions[1].Width = new GridLength(Math.Max(1 - sharp, 0.0001), GridUnitType.Star);
        scale.IsVisible = sharp < 1;
        if (scope.Find("ZoomLevelBlurNote") is TextBlock note)
            note.Text = sharp < 1 ? $"Sharp up to {FormatZoom(BlurryFrom)}" : string.Empty;
    }

    private void SyncZoomLevelText()
    {
        if (this.FindNameScope()?.Find("ZoomLevelValueText") is not TextBlock value) return;
        bool blurry = ZoomLevelIsBlurry;
        value.Text = blurry ? FormatZoom(EffectiveZoom) + " · blurry" : FormatZoom(EffectiveZoom);
        value.Foreground = ThemeResources.Brush(this, blurry ? "AppWarningBrush" : "AppTextPrimaryBrush", Brushes.White);
    }

    private void UpdateZoomLevelEnabled()
    {
        if (this.FindNameScope()?.Find("ZoomLevelSlider") is not Slider slider) return;
        bool on = HasAnyMark && ZoomLevelHasEffect && _state == PickerState.Mark;
        slider.IsEnabled = on;
        ToolTip.SetTip(slider, on
            ? "Slide right to zoom closer. The dashed YOUR VIDEO box and the picture below show exactly what your video will show."
            : "Mark what to follow first.");
    }

    internal DiscoveredSubject? FinalShotTarget()
    {
        DiscoveredSubject? best = null;
        double reach = -1;
        for (int k = 0; k < _count; k++)
        {
            if (_anchors[k] is not { } a) continue;
            double r = EdgeReach(a);
            if (r > reach) { reach = r; best = a; }
        }
        if (_extremeBox != null && _extremeBitmap != null && EdgeReach(_extremeBox) >= reach) return _extremeBox;
        return best;
    }

    private Bitmap? FinalShotBitmap(DiscoveredSubject target)
        => target.FrameIndex == 0 ? _extremeBitmap : _fullBitmaps[Slot(target.FrameIndex) - 1];

    private FinalShotBox BoxFor(DiscoveredSubject sub)
    {
        double aspect = FinalShotBitmap(sub) is { } b && b.Size.Height > 0 ? b.Size.Width / b.Size.Height : _sourceW / (double)Math.Max(1, _sourceH);
        double cx = (sub.Xmin + sub.Xmax) / 2000.0, cy = (sub.Ymin + sub.Ymax) / 2000.0;
        return FinalShotRect(cx, cy, EffectiveZoom, _portrait, aspect);
    }

    private void DrawFinalShotBox(DiscoveredSubject sub)
    {
        int i = Slot(sub.FrameIndex) - 1;
        if (_canvases[i] is not { } canvas || _layouts[i] is not { } l) return;
        var box = BoxFor(sub);
        double x = l.OffsetX + box.X * l.Width, y = l.OffsetY + box.Y * l.Height;
        double w = box.W * l.Width, h = box.H * l.Height;
        var stroke = ThemeResources.Brush(this, "AppZoomBrush", Brushes.RoyalBlue);
        var rect = new Rectangle
        {
            Width = Math.Max(4, w),
            Height = Math.Max(4, h),
            Stroke = stroke,
            StrokeThickness = 2.5,
            StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 4, 3 },
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        canvas.Children.Add(rect);
        var label = new Border
        {
            Background = stroke,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 1),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "YOUR VIDEO",
                Foreground = ThemeResources.Brush(this, "AppOnAccentTextBrush", Brushes.White),
                FontWeight = FontWeight.Bold,
                [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize10"),
            },
        };
        Canvas.SetLeft(label, Math.Clamp(x + 4, 2, Math.Max(2, l.ViewW - 90)));
        Canvas.SetTop(label, Math.Clamp(y + h - 22, 2, Math.Max(2, l.ViewH - 22)));
        canvas.Children.Add(label);
    }

    private void DrawFinalShotBoxes()
    {
        for (int a = 0; a < _count; a++)
            if (_anchors[a] is { } anchor) DrawFinalShotBox(anchor);
    }

    private void UpdateFinalShot()
    {
        var scope = this.FindNameScope();
        if (scope?.Find("FinalShotFrame") is not Border frame || scope.Find("FinalShotImage") is not Image img) return;
        var hint = scope.Find("FinalShotHint") as TextBlock;
        var source = scope.Find("FinalShotSourceText") as TextBlock;
        double aspect = _portrait ? PortraitViewAspect : _sourceW / (double)Math.Max(1, _sourceH);
        double fw = FinalShotPanelInnerWidth, fh = fw / aspect;
        if (fh > FinalShotMaxHeight) { fh = FinalShotMaxHeight; fw = fh * aspect; }
        frame.Width = Math.Round(fw);
        frame.Height = Math.Round(fh);
        var target = FinalShotTarget();
        if (target == null || FinalShotBitmap(target) is not Bitmap bmp || bmp.PixelSize.Width < 2 || bmp.PixelSize.Height < 2)
        {
            img.Source = null;
            if (hint != null) hint.IsVisible = true;
            if (source != null) source.Text = string.Empty;
            return;
        }
        var box = BoxFor(target);
        int pw = bmp.PixelSize.Width, ph = bmp.PixelSize.Height;
        int x = Math.Clamp((int)Math.Round(box.X * pw), 0, Math.Max(0, pw - 2));
        int y = Math.Clamp((int)Math.Round(box.Y * ph), 0, Math.Max(0, ph - 2));
        int w = Math.Clamp((int)Math.Round(box.W * pw), 2, pw - x);
        int h = Math.Clamp((int)Math.Round(box.H * ph), 2, ph - y);
        img.Source = new CroppedBitmap(bmp, new PixelRect(x, y, w, h));
        if (hint != null) hint.IsVisible = false;
        if (source != null)
        {
            string clock = AiZoomReviewPanel.FormatClock(target.ExactTimeSec ?? 0);
            source.Text = target.FrameIndex == 0
                ? $"Your video at {clock}: where the target gets closest to the edge"
                : MarkedCount > 1 ? $"Your video · Picture {target.FrameIndex}: the target closest to the edge" : $"Your video · Picture {target.FrameIndex}";
        }
    }
}
