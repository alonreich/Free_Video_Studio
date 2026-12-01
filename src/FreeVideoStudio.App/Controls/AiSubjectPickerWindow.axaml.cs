using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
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

public enum AiPickerChoice
{
    Cancelled,
    Track,
    SkipBlock,
    DescribeManually,
    ResampleMoments,
    UseResult,
}

public enum FrameChoiceState
{
    Unanswered,
    Selected,
    NotVisible,
}

public sealed record AiCorrectionResult(
    bool Proceed,
    bool NotVisible,
    PixelBox? CorrectedBox,
    bool ReviewAnyway,
    (int Ymin, int Xmin, int Ymax, int Xmax)? GridBox = null);

public partial class AiSubjectPickerWindow : Window
{
    public const string EllipseGlowTag = "AIPICKERELLIPSE_01";

    public const string SuggestionsTag = "AIPICKSUGGEST_01";

    public DiscoveredSubject? SelectedSubject { get; private set; }

    public AiPickerChoice Choice { get; private set; } = AiPickerChoice.Cancelled;

    public string ManualDescription { get; private set; } = string.Empty;

    public const string FocusViewTag = "AIPICKFOCUS_01";

    internal const string PickIntro = "";

    internal const string PickHeadline = "Mark which object to track/follow in each picture:";
    public const string PickerTitle = "Choose what to track/follow";
    public const string PickerTextTag = "AIPICKTEXT_02";

    internal const string TrackButtonText = "PROCEED";

    internal const string NothingMarkedText = "Nothing marked yet.";

    internal const string MarkedBadgeText = "✓ Marked";

    internal const string NotMarkedBadgeText = "Not marked";

    public double ChosenZoomStrength { get; private set; } = ViewModels.AiZoomTuning.DefaultStrength;

    private readonly Bitmap?[] _fullBitmaps = new Bitmap?[MaxPictures];
    private readonly HashSet<Bitmap> _ownedBitmaps = new(ReferenceEqualityComparer.Instance);

    private StackPanel? _container;

    private readonly List<DiscoveredSubject> _subjects;
    private readonly List<DiscoveredSubject> _suggestions;
    private readonly List<(DiscoveredSubject Subject, Border Card)> _cards = new();
    private readonly Image?[] _images = new Image?[MaxPictures];
    private readonly Canvas?[] _canvases = new Canvas?[MaxPictures];
    private readonly Border?[] _frameBorders = new Border?[MaxPictures];
    private readonly TextBlock?[] _badges = new TextBlock?[MaxPictures];
    private readonly FrameChoiceState[] _frameStates = new FrameChoiceState[MaxPictures];
    private readonly DiscoveredSubject?[] _anchors = new DiscoveredSubject?[MaxPictures];
    private readonly double _segmentStartSec;
    private readonly double _segmentDurationSec;
    private readonly AiGameProfile _profile;
    private readonly bool _isLocalFreeMode;
    private readonly string? _previousDescription;
    private readonly string _batchPrefix;
    private DiscoveredSubject? _currentSelected;
    private DiscoveredSubject? _hovered;

    public AiSubjectPickerWindow() : this(new AiDiscoveryResult(new List<DiscoveredSubject>(), "", "", "", 0, 0, 0, 0), 0, 0)
    {
    }

    public AiSubjectPickerWindow(
        AiDiscoveryResult discovery,
        double segmentStartSec,
        double segmentDurationSec,
        bool isLocalFreeMode = false,
        AiGameProfile profile = AiGameProfile.ThirdPerson,
        string? batchContextHeader = null,
        bool? allowDescribeManually = null,
        string? previousDescription = null,
        DiscoveredSubject? initialSubject = null,
        bool portrait = false,
        string? videoPath = null,
        int sourceWidth = 0,
        int sourceHeight = 0)
    {
        _portrait = portrait;
        _videoPath = videoPath;
        _sourceW = sourceWidth > 0 ? sourceWidth : 1920;
        _sourceH = sourceHeight > 0 ? sourceHeight : 1080;
        _subjects = discovery.Subjects != null ? new List<DiscoveredSubject>(discovery.Subjects) : new List<DiscoveredSubject>();
        _suggestions = new List<DiscoveredSubject>(_subjects);
        _segmentStartSec = segmentStartSec;
        _segmentDurationSec = segmentDurationSec;
        _isLocalFreeMode = isLocalFreeMode;
        _profile = profile;
        _previousDescription = previousDescription;
        _batchPrefix = string.IsNullOrWhiteSpace(batchContextHeader) ? string.Empty : $"{batchContextHeader.Trim()} · ";

        InitializeComponent();
        DialogFit.Apply(this, drag: true);
        Closing += OnPickerClosing;
        Closed += (_, _) => OnPickerClosed();
        KeyDown += OnPickerKeyDown;
        var scope = this.FindNameScope();

        Title = $"{_batchPrefix}AI Zoom · {PickerTitle}";
        if (scope?.Find("PickerWindowTitleText") is TextBlock titleLbl)
            titleLbl.Text = Title;

        if (scope?.Find("FallbackNoticeText") is TextBlock fallbackLbl)
        {
            var notes = new List<string>();
            if (discovery.UsedLocalFallback && !string.IsNullOrWhiteSpace(discovery.FallbackReason))
                notes.Add(discovery.FallbackReason!);
            if (discovery.UsedLocalFallback && discovery.DetectorStatus is { IsInstalled: false } det)
                notes.Add(det.Message);
            if (notes.Count > 0)
            {
                fallbackLbl.Text = string.Join(" ", notes);
                fallbackLbl.IsVisible = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(batchContextHeader) && scope?.Find("SkipBlockBtn") is Button skipBtn)
        {
            skipBtn.IsVisible = true;
            skipBtn.Click += (_, _) => CloseWith(AiPickerChoice.SkipBlock);
        }

        var container = scope?.Find("SubjectsContainer") as StackPanel;
        _container = container;

        LoadPictures(discovery.AllPictures, null, unsure: false);

        Opened += (_, _) =>
        {
            for (int k = 0; k < _count; k++) LayoutFrame(k);
            RedrawHighlights();
        };

        double saved = SettingsManager.Instance.AiZoomBaseScale > 0 ? SettingsManager.Instance.AiZoomBaseScale : ViewModels.AiZoomTuning.DefaultStrength;
        ChosenZoomStrength = Math.Clamp(saved, ViewModels.AiZoomTuning.PickerMinStrength, ViewModels.AiZoomTuning.MaxStrength);
        WireZoomLevel();

        if (scope?.Find("CancelPickerBtn") is Button cancelBtn)
            cancelBtn.Click += (_, _) => OnCancelClicked();

        if (scope?.Find("DescribeManuallyBtn") is Button describeBtn)
        {
            bool canDescribe = allowDescribeManually ?? !_isLocalFreeMode;
            describeBtn.IsVisible = canDescribe;
            describeBtn.Click += async (_, _) =>
            {
                string? entered = await AskManualDescriptionAsync(this, _previousDescription);
                if (!string.IsNullOrWhiteSpace(entered))
                {
                    ManualDescription = entered;
                    CloseWith(AiPickerChoice.DescribeManually);
                }
            };
        }

        if (scope?.Find("ResampleBtn") is Button resampleBtn)
            resampleBtn.Click += (_, _) => CloseWith(AiPickerChoice.ResampleMoments);

        if (scope?.Find("ConfirmPickerBtn") is Button confirmBtn)
            confirmBtn.Click += (_, _) => OnTrackClicked();

        if (scope?.Find("UseResultBtn") is Button useResultBtn)
            useResultBtn.Click += (_, _) => OnUseResultClicked();

        if (container != null && _suggestions.Count > 0)
        {
            for (int i = 0; i < _suggestions.Count; i++)
            {
                var card = CreateSubjectCard(_suggestions[i], i + 1);
                _cards.Add((_suggestions[i], card));
                container.Children.Add(card);
            }
            if (scope?.Find("SuggestionsRow") is Border row) row.IsVisible = true;
        }

        if (initialSubject != null)
        {
            ApplyAnchor(initialSubject);
            if (initialSubject.AdditionalAnchors is { Count: > 0 } extras)
                foreach (var extra in extras) ApplyAnchor(extra, makeCurrent: false);
        }

        UpdateWizardState();
    }

    private void ApplyAnchor(DiscoveredSubject sub, bool makeCurrent = true)
    {
        int frame = Slot(sub.FrameIndex);
        _frameStates[frame - 1] = FrameChoiceState.Selected;
        _anchors[frame - 1] = sub;
        if (!_subjects.Contains(sub)) _subjects.Insert(0, sub);
        if (makeCurrent)
        {
            _currentSelected = sub;
            SelectedSubject = sub;
        }
        UpdateFrameBadge(frame);
    }

    internal bool HasAnyMark => MarkedCount > 0;

    private bool HasNewMark => _anchors.Take(_count).Any(a => a != null);

    private void OnTrackClicked()
    {
        if (_state != PickerState.Mark || !HasNewMark) return;
        var marks = AllMarks().ToList();
        var firstSelected = marks.Count > 0 ? marks[0] : _currentSelected;
        if (firstSelected == null) return;
        var extraAnchors = marks.Where(a => a != firstSelected).ToList();
        SelectedSubject = extraAnchors.Count == 0 ? firstSelected : firstSelected with { AdditionalAnchors = extraAnchors };
        Choice = AiPickerChoice.Track;
        if (StaysOpenForReview)
        {
            ShowTracking("Getting ready…");
            _choiceTcs.TrySetResult(AiPickerChoice.Track);
            return;
        }
        CloseWith(AiPickerChoice.Track);
    }

    private void OnFrameClearClicked(int frameIndex)
    {
        int idx = Slot(frameIndex) - 1;
        _frameStates[idx] = FrameChoiceState.Unanswered;
        var old = _anchors[idx];
        _anchors[idx] = null;
        if (old != null && !_suggestions.Contains(old)) _subjects.Remove(old);
        if (_currentSelected != null && _currentSelected.FrameIndex == frameIndex)
        {
            _currentSelected = Array.Find(_anchors, a => a != null);
            SelectedSubject = _currentSelected;
        }
        ResetFrameZoom(idx);
        UpdateFrameBadge(frameIndex);
        RefreshCardHighlights();
        RedrawHighlights();
        UpdateWizardState();
    }

    private void UpdateFrameBadge(int frameIndex)
    {
        int idx = Slot(frameIndex) - 1;
        UpdatePictureButtons(idx);
        var badge = _badges[idx];
        var border = _frameBorders[idx];
        if (badge == null || border == null) return;

        if (_frameStates[idx] == FrameChoiceState.Selected)
        {
            badge.Text = MarkedBadgeText;
            badge.Foreground = ThemeResources.Brush(this, "AppSuccessBrush", Brushes.ForestGreen);
            border.BorderBrush = ThemeResources.Brush(this, "AppSuccessBrush", Brushes.ForestGreen);
        }
        else
        {
            badge.Text = NotMarkedBadgeText;
            badge.Foreground = ThemeResources.Brush(this, "AppTextMutedBrush", Brushes.Gray);
            border.BorderBrush = ThemeResources.Brush(this, _fixFrame == idx ? "AppWarningBrush" : "AppBorderBrush", Brushes.Gray);
        }
    }

    private void UpdateWizardState()
    {
        var scope = this.FindNameScope();
        var confirmBtn = scope?.Find("ConfirmPickerBtn") as Button;
        var statusText = scope?.Find("SelectionStatusText") as TextBlock;
        var resampleBtn = scope?.Find("ResampleBtn") as Button;
        var headline = scope?.Find("PickerHeadlineText") as TextBlock;
        var intro = scope?.Find("PickerIntroText") as TextBlock;
        var useResultBtn = scope?.Find("UseResultBtn") as Button;

        int selectedCount = _frameStates.Take(_count).Count(s => s == FrameChoiceState.Selected);
        if (headline != null) headline.Text = $"{_batchPrefix}{PickHeadline}";
        if (intro != null)
        {
            intro.Text = _fixIntro ?? PickIntro;
            intro.IsVisible = !string.IsNullOrEmpty(intro.Text) && _state != PickerState.Review;
        }
        if (resampleBtn != null) resampleBtn.IsVisible = !_isLocalFreeMode && _suggestions.Count == 0 && _fixIntro == null;
        if (confirmBtn != null)
        {
            confirmBtn.Content = TrackButtonText;
            confirmBtn.IsEnabled = selectedCount > 0 && _state == PickerState.Mark;
        }
        if (useResultBtn != null) useResultBtn.IsVisible = _askingUnsure && _state == PickerState.Mark;
        if (statusText != null)
        {
            if (selectedCount == 0)
            {
                statusText.Text = NothingMarkedText;
                statusText.Foreground = ThemeResources.Brush(this, "AppTextPrimaryBrush", Brushes.White);
            }
            else
            {
                statusText.Text = selectedCount == _count
                    ? (_count == 1 ? "✓ Marked. Press PROCEED." : $"✓ Marked in all {_count} pictures. Press PROCEED.")
                    : $"✓ Marked in {selectedCount} of {_count} pictures. Mark the others too, or press PROCEED.";
                statusText.Foreground = ThemeResources.Brush(this, "AppSuccessBrush", Brushes.ForestGreen);
            }
        }
        UpdateZoomLevelEnabled();
        ApplySuggestedZoom();
        UpdateFinalShot();
    }

    internal void MarkAt(int frameIndex, Point viewportPoint)
    {
        int i = Slot(frameIndex) - 1;
        if (_state != PickerState.Mark || _layouts[i] is not { } l) return;
        if (viewportPoint.X < 0 || viewportPoint.Y < 0 || viewportPoint.X > l.ViewW || viewportPoint.Y > l.ViewH) return;
        double nx = (viewportPoint.X - l.OffsetX) / l.Width, ny = (viewportPoint.Y - l.OffsetY) / l.Height;
        if (nx < 0 || nx > 1 || ny < 0 || ny > 1) return;

        DiscoveredSubject? suggestion = SuggestionAt(frameIndex, nx * 1000.0, ny * 1000.0);
        if (suggestion != null)
        {
            SelectSuggestion(suggestion);
            return;
        }

        var visible = VisibleRegion(l);
        var box = SnapInView(i, frameIndex, nx, ny, visible);
        var added = new DiscoveredSubject
        {
            Id = 100 + _subjects.Count,
            Label = $"Target on Picture {frameIndex}",
            FrameIndex = frameIndex,
            ExactTimeSec = Math.Clamp(_frameTimes[i] - _segmentStartSec, 0, _segmentDurationSec),
            Ymin = box.Ymin,
            Xmin = box.Xmin,
            Ymax = box.Ymax,
            Xmax = box.Xmax,
        };

        bool firstMark = _anchors[i] == null;
        if (_anchors[i] is { } oldAnchor && !_suggestions.Contains(oldAnchor)) _subjects.Remove(oldAnchor);
        ApplyAnchor(added);
        if (firstMark) ZoomToMarked(i, added);
        if (_fixFrame == i) _fixFrame = -1;
        UpdateFrameBadge(frameIndex);
        RefreshCardHighlights();
        RedrawHighlights();
        UpdateWizardState();
    }

    private DiscoveredSubject? SuggestionAt(int frameIndex, double x1000, double y1000)
    {
        DiscoveredSubject? best = null;
        double bestArea = double.MaxValue;
        foreach (var s in _suggestions)
        {
            if (Slot(s.FrameIndex) != frameIndex) continue;
            if (x1000 < s.Xmin || x1000 > s.Xmax || y1000 < s.Ymin || y1000 > s.Ymax) continue;
            double area = (double)(s.Xmax - s.Xmin) * (s.Ymax - s.Ymin);
            if (area < bestArea) { best = s; bestArea = area; }
        }
        return best;
    }

    internal void SelectSuggestion(DiscoveredSubject sub)
    {
        if (_state != PickerState.Mark) return;
        int fIdx = Slot(sub.FrameIndex);
        if (_anchors[fIdx - 1] is { } old && !_suggestions.Contains(old)) _subjects.Remove(old);
        ApplyAnchor(sub);
        RefreshCardHighlights();
        RedrawHighlights();
        UpdateWizardState();
    }

    private static Bitmap? LoadFrameBitmap(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            return new Bitmap(stream);
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            return null;
        }
    }

    private Bitmap? Own(Bitmap? bitmap)
    {
        if (bitmap != null) _ownedBitmaps.Add(bitmap);
        return bitmap;
    }

    private void Release(Bitmap? bitmap)
    {
        if (bitmap == null || Array.IndexOf(_fullBitmaps, bitmap) >= 0) return;
        if (_ownedBitmaps.Remove(bitmap)) bitmap.Dispose();
    }

    private void ReleaseAllBitmaps()
    {
        foreach (var img in _images) if (img != null) img.Source = null;
        foreach (var bitmap in _ownedBitmaps) bitmap.Dispose();
        _ownedBitmaps.Clear();
        Array.Clear(_fullBitmaps);
        for (int i = 0; i < _frameSk.Length; i++)
        {
            _frameSk[i]?.Dispose();
            _frameSk[i] = null;
        }
    }

    internal int OwnedBitmapCountForTesting => _ownedBitmaps.Count;

    private static SKColor TargetSkColor(byte alpha) => new(0xff, 0x1f, 0x1f, alpha);

    private IBrush TargetBrush => ThemeResources.Brush(this, "AppTargetBrush", new SolidColorBrush(Color.FromRgb(0xff, 0x1f, 0x1f)));

    private static byte[]? RenderThumbnailWithOval(string path, DiscoveredSubject sub)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            using var src = SKBitmap.Decode(path);
            if (src == null || src.Width <= 0 || src.Height <= 0) return null;
            int tw = Math.Min(src.Width, 360);
            int th = Math.Max(1, (int)Math.Round(src.Height * (tw / (double)src.Width)));
            using var surface = SKSurface.Create(new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (surface == null) return null;
            var canvas = surface.Canvas;
            using (var scaled = src.Resize(new SKImageInfo(tw, th), new SKSamplingOptions(SKFilterMode.Linear)))
            {
                if (scaled == null) return null;
                canvas.DrawBitmap(scaled, 0, 0);
            }
            float x1 = sub.Xmin / 1000f * tw, y1 = sub.Ymin / 1000f * th;
            float x2 = sub.Xmax / 1000f * tw, y2 = sub.Ymax / 1000f * th;
            var rect = new SKRect(Math.Max(1f, x1), Math.Max(1f, y1), Math.Min(tw - 1f, Math.Max(x1 + 6f, x2)), Math.Min(th - 1f, Math.Max(y1 + 6f, y2)));
            using (var fill = new SKPaint { Style = SKPaintStyle.Fill, Color = TargetSkColor(48), IsAntialias = true })
                canvas.DrawOval(rect, fill);
            using (var stroke = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f, Color = TargetSkColor(255), IsAntialias = true })
                canvas.DrawOval(rect, stroke);
            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 88);
            return data.ToArray();
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            return null;
        }
    }

    internal void RedrawHighlights()
    {
        foreach (Canvas? c in _canvases) c?.Children.Clear();
        foreach (var sub in _suggestions)
        {
            if (_anchors.Contains(sub)) continue;
            Draw(sub, isSelected: false, isHovered: sub == _hovered);
        }
        for (int a = 0; a < _anchors.Length; a++)
            if (_anchors[a] is { } anchor) Draw(anchor, isSelected: true, isHovered: _hovered == anchor);
        DrawFinalShotBoxes();
        DrawAimMarkers();
        UpdateFinalShot();
    }

    private void Draw(DiscoveredSubject? sub, bool isSelected, bool isHovered)
    {
        if (sub == null) return;
        int i = Slot(sub.FrameIndex) - 1;
        if (_canvases[i] is not { } canvas || _layouts[i] is not { } l) return;
        double cw = l.ViewW, ch = l.ViewH;
        double x = l.OffsetX + sub.Xmin / 1000.0 * l.Width;
        double y = l.OffsetY + sub.Ymin / 1000.0 * l.Height;
        double w = Math.Max(10, (sub.Xmax - sub.Xmin) / 1000.0 * l.Width);
        double h = Math.Max(10, (sub.Ymax - sub.Ymin) / 1000.0 * l.Height);
        double padX = Math.Max(2, w * 0.04);
        double padY = Math.Max(2, h * 0.04);
        double ex = x - padX, ey = y - padY, ew = w + 2 * padX, eh = h + 2 * padY;
        if (ex + ew < 0 || ey + eh < 0 || ex > cw || ey > ch) return;

        var target = TargetBrush;
        if (isSelected || isHovered)
        {
            var outerHalo = new Ellipse { Width = ew + 12, Height = eh + 12, Stroke = Brushes.White, StrokeThickness = 2.0, Opacity = isSelected ? 0.95 : 0.6 };
            Canvas.SetLeft(outerHalo, ex - 6);
            Canvas.SetTop(outerHalo, ey - 6);
            canvas.Children.Add(outerHalo);
            var glow = new Ellipse { Width = ew + 8, Height = eh + 8, Stroke = target, StrokeThickness = isSelected ? 8 : 6, Opacity = isSelected ? 0.6 : 0.35 };
            Canvas.SetLeft(glow, ex - 4);
            Canvas.SetTop(glow, ey - 4);
            canvas.Children.Add(glow);
        }

        var ellipse = new Ellipse
        {
            Width = ew,
            Height = eh,
            Stroke = target,
            StrokeThickness = isSelected ? 3.5 : (isHovered ? 2.8 : 2.0),
            Opacity = isSelected ? 1.0 : (isHovered ? 0.95 : 0.75),
            StrokeDashArray = !isSelected ? new Avalonia.Collections.AvaloniaList<double> { 5, 3 } : null,
        };
        Canvas.SetLeft(ellipse, ex);
        Canvas.SetTop(ellipse, ey);
        canvas.Children.Add(ellipse);

        var pill = new Border
        {
            Background = target,
            BorderBrush = isSelected ? Brushes.White : null,
            BorderThickness = isSelected ? new Thickness(1.5) : new Thickness(0),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 3),
            Opacity = isSelected || isHovered ? 1.0 : 0.85,
            Child = new TextBlock
            {
                Text = isSelected ? "🎯 TARGET" : TruncateLabel(sub.Label, 22),
                Foreground = Brushes.White,
                FontWeight = FontWeight.Bold,
                [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize11"),
            }
        };
        Canvas.SetLeft(pill, Math.Clamp(ex, 2, Math.Max(2, cw - 110)));
        Canvas.SetTop(pill, Math.Clamp(ey - 26, 2, Math.Max(2, ch - 26)));
        canvas.Children.Add(pill);
    }

    private static string TruncateLabel(string? label, int maxLen)
    {
        string s = string.IsNullOrWhiteSpace(label) ? "Suggestion" : label.Trim();
        return s.Length <= maxLen ? s : s[..maxLen] + "…";
    }

    private Border CreateSubjectCard(DiscoveredSubject sub, int index)
    {
        string label = string.IsNullOrWhiteSpace(sub.Label) ? $"Suggestion {index}" : sub.Label;
        var card = new Border
        {
            Name = $"SuggestionCard{index}",
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8),
            Width = 220,
            Focusable = true,
            Cursor = new Cursor(StandardCursorType.Hand),
            Background = ThemeResources.Brush(this, "AppSurfaceBrush", Brushes.Transparent),
            BorderBrush = ThemeResources.Brush(this, "AppBorderBrush", Brushes.Gray),
        };
        AutomationProperties.SetName(card, $"Suggestion {index}: {label}, Picture {Slot(sub.FrameIndex)}. Press Enter to follow it.");
        ToolTip.SetTip(card, "Follow this suggestion.");

        var sp = new StackPanel { Spacing = 6 };
        var thumbImg = new Image { Stretch = Stretch.Uniform, Height = 84 };
        var thumbBorder = new Border
        {
            Height = 88,
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Background = ThemeResources.Brush(this, "AppScrimBrush", Brushes.Black),
            Child = thumbImg,
        };
        sp.Children.Add(thumbBorder);
        sp.Children.Add(new TextBlock
        {
            Text = $"{index}. {label}",
            [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize12"),
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeResources.Brush(this, "AppTextPrimaryBrush", Brushes.White),
        });
        card.Child = sp;

        string path = _framePaths[Slot(sub.FrameIndex) - 1];
        Task.Run(() => RenderThumbnailWithOval(path, sub)).ContinueWith(t =>
        {
            if (t.Status != TaskStatus.RanToCompletion || t.Result is not { } bytes || _closed) return;
            try
            {
                using var ms = new MemoryStream(bytes);
                thumbImg.Source = Own(new Bitmap(ms));
            }
            catch (Exception ex)
            {
                RuntimeLog.Swallowed(ex);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext()).Forget();

        card.PointerEntered += (_, _) => { _hovered = sub; RefreshCardHighlights(); RedrawHighlights(); };
        card.PointerExited += (_, _) => { _hovered = null; RefreshCardHighlights(); RedrawHighlights(); };
        card.PointerPressed += (_, _) => SelectSuggestion(sub);
        card.GotFocus += (_, _) => { _hovered = sub; RefreshCardHighlights(); RedrawHighlights(); };
        card.LostFocus += (_, _) => { if (_hovered == sub) _hovered = null; RefreshCardHighlights(); RedrawHighlights(); };
        card.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space)
            {
                SelectSuggestion(sub);
                e.Handled = true;
            }
        };
        return card;
    }

    private void RefreshCardHighlights()
    {
        foreach (var (sub, card) in _cards)
        {
            bool chosen = _anchors.Contains(sub);
            bool hot = sub == _hovered || card.IsFocused;
            card.BorderBrush = chosen
                ? ThemeResources.Brush(this, "AppSuccessBrush", Brushes.ForestGreen)
                : hot ? TargetBrush : ThemeResources.Brush(this, "AppBorderBrush", Brushes.Gray);
        }
    }
}
