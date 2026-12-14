using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App;

public partial class GranularSpeedEditorWindow
{
    private Canvas? _captionsCanvas;
    private int? _selectedCaptionLineId;

    private enum CaptionDragTarget { None, LeftEdge, RightEdge, Move }
    private CaptionDragTarget _captionDragTarget = CaptionDragTarget.None;
    private int _captionDragLineId = -1;
    private Point _captionDragStartPoint;
    private double _captionDragOriginalStartSec;
    private double _captionDragOriginalEndSec;
    private double _captionDragCurrentStartSec;
    private double _captionDragCurrentEndSec;
    private Border? _captionDragElement;

    private void SetupCaptionsLane()
    {
        var lanes = GranularLanesCtl;
        if (lanes?.LaneCHost == null) return;

        var canvas = new Canvas
        {
            Name = "GranularCaptionsCanvas",
            MinHeight = 36,
            Height = 36,
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent
        };

        canvas.PointerMoved += OnCaptionsCanvasPointerMoved;
        canvas.PointerReleased += OnCaptionsCanvasPointerReleased;
        canvas.PointerCaptureLost += (_, _) => CommitCaptionDrag(null);
        canvas.PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.Source, canvas))
            {
                _selectedCaptionLineId = null;
                RedrawCaptionsLane();
            }
        };
        canvas.DoubleTapped += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, canvas) || canvas.Bounds.Width <= 0) return;
            e.Handled = true;
            double srcSec = (_edit.TrimStartMs + XToSrcMs(e.GetPosition(canvas).X, canvas.Bounds.Width)) / 1000.0;
            AddCaptionLineAt(srcSec);
        };

        _captionsCanvas = canvas;
        lanes.LaneCHost.Children.Add(canvas);
        lanes.LaneCSeekable = false;

        RedrawCaptionsLane();
    }

    internal void RedrawCaptionsLane()
    {
        var lanes = GranularLanesCtl;
        var canvas = _captionsCanvas;
        if (lanes == null || canvas == null) return;

        var laneTrack = SpeakingTrack;
        bool hasCaptions = laneTrack?.Lines is { Count: > 0 };
        lanes.LaneCVisible = hasCaptions;

        if (!hasCaptions)
        {
            canvas.Children.Clear();
            return;
        }

        double w = canvas.Bounds.Width;
        if (w <= 0 && lanes.LaneCHost != null) w = lanes.LaneCHost.Bounds.Width;
        if (w <= 0) w = lanes.Bounds.Width;
        if (w <= 0) return;

        canvas.Children.Clear();
        var lines = CaptionReviewEdits.Lines(laneTrack);

        var (normalBorder, selectedBorder, normalBg, selectedBg, textColor) = CaptionLaneBrushes();
        int number = 0;

        foreach (var line in lines)
        {
            double startRelMs = Math.Max(0, (line.SourceStartSec * 1000.0) - _edit.TrimStartMs);
            double endRelMs = Math.Max(0, (line.SourceEndSec * 1000.0) - _edit.TrimStartMs);

            double x1 = SrcMsToX(startRelMs, w);
            double x2 = SrcMsToX(endRelMs, w);
            double blockW = Math.Max(28.0, x2 - x1);

            bool isSelected = _selectedCaptionLineId == line.Id;
            int lineId = line.Id;
            int lineNumber = ++number;
            var currentLine = line;

            var border = new Border
            {
                Width = blockW,
                Height = 30,
                CornerRadius = new CornerRadius(3),
                Background = isSelected ? selectedBg : normalBg,
                BorderBrush = isSelected ? selectedBorder : normalBorder,
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                ClipToBounds = true,
                Tag = line.Id,
                Focusable = true,
                [Canvas.LeftProperty] = x1,
                [Canvas.TopProperty] = 3.0
            };

            string shownStart = AiCaptionReviewWindow.ClockText(ShownSec(line.SourceStartSec));
            string shownEnd = AiCaptionReviewWindow.ClockText(ShownSec(line.SourceEndSec));
            Avalonia.Automation.AutomationProperties.SetName(border, $"Caption line {lineNumber}, {shownStart} to {shownEnd}: {line.Text}");
            ToolTip.SetTip(border,
                $"Line {lineNumber}: {shownStart} – {shownEnd} \"{line.Text}\"\n" +
                "• Drag an edge to change its length, drag the middle to move it\n" +
                "• Double-click or Enter to change its words; ← → move it 0.1 s (Shift: 0.5 s)\n" +
                "• Double-click an empty spot to add a line there\n" +
                "• Right-click to rewrite it with AI or delete it");

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions(blockW >= 60 ? "12,*,12" : "10,*,10"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };

            var leftHandle = new Border
            {
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.SizeWestEast),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            leftHandle.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(canvas).Properties.IsLeftButtonPressed) return;
                BeginCaptionDrag(CaptionDragTarget.LeftEdge, lineId, currentLine, e.GetPosition(canvas), border, e.Pointer);
                e.Handled = true;
            };
            Grid.SetColumn(leftHandle, 0);
            grid.Children.Add(leftHandle);

            var centerBody = new Border
            {
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.SizeAll),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Padding = new Thickness(4, 0)
            };

            var textBlock = new TextBlock
            {
                Text = line.Text,
                FontSize = ThemeManager.ScaledFontSize(10),
                FontWeight = FontWeight.Bold,
                Foreground = textColor,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            };
            centerBody.Child = textBlock;

            centerBody.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(canvas).Properties.IsLeftButtonPressed) return;
                _selectedCaptionLineId = lineId;
                RedrawCaptionsLane();
                Focus();
                _captionReview?.ShowLine(lineId, focusWords: false);
                var fresh = canvas.Children.OfType<Border>().FirstOrDefault(b => b.Tag is int id && id == lineId) ?? border;
                BeginCaptionDrag(CaptionDragTarget.Move, lineId, currentLine, e.GetPosition(canvas), fresh, e.Pointer);
                e.Handled = true;
            };

            centerBody.DoubleTapped += async (_, e) =>
            {
                e.Handled = true;
                await OpenCaptionLineAsync(lineId);
            };

            centerBody.ContextMenu = BuildCaptionContextMenu(lineId, currentLine);

            Grid.SetColumn(centerBody, 1);
            grid.Children.Add(centerBody);

            var rightHandle = new Border
            {
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.SizeWestEast),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            rightHandle.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(canvas).Properties.IsLeftButtonPressed) return;
                BeginCaptionDrag(CaptionDragTarget.RightEdge, lineId, currentLine, e.GetPosition(canvas), border, e.Pointer);
                e.Handled = true;
            };
            Grid.SetColumn(rightHandle, 2);
            grid.Children.Add(rightHandle);

            border.Child = grid;
            canvas.Children.Add(border);
        }
    }

    private void BeginCaptionDrag(CaptionDragTarget target, int lineId, CaptionLine line, Point pt, Border element, IPointer? pointer)
    {
        _captionDragTarget = target;
        _captionDragLineId = lineId;
        _captionDragStartPoint = pt;
        _captionDragOriginalStartSec = line.SourceStartSec;
        _captionDragOriginalEndSec = line.SourceEndSec;
        _captionDragCurrentStartSec = line.SourceStartSec;
        _captionDragCurrentEndSec = line.SourceEndSec;
        _captionDragElement = element;
        if (pointer != null && _captionsCanvas != null) pointer.Capture(_captionsCanvas);
    }

    private void OnCaptionsCanvasPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_captionDragTarget == CaptionDragTarget.None || _captionDragElement == null) return;
        var canvas = _captionsCanvas;
        if (canvas == null) return;

        double w = canvas.Bounds.Width;
        if (w <= 0) return;

        Point pt = e.GetPosition(canvas);
        double dx = pt.X - _captionDragStartPoint.X;

        double anchorSec = _captionDragTarget == CaptionDragTarget.RightEdge ? _captionDragOriginalEndSec : _captionDragOriginalStartSec;
        double deltaSec = DragDeltaSec(ms => SrcMsToX(ms, w), x => XToSrcMs(x, w), _edit.TrimStartMs, anchorSec, dx);

        var (minStart, maxEnd) = CaptionTimeBounds();

        try { UpdateCaptionDrag(dx, deltaSec, minStart, maxEnd, w); }
        finally { ShowCaptionDragTime(); }
    }

    internal const string DragEdgeTag = "CAPTIONDRAGEDGE_01";

    internal static double DragDeltaSec(Func<double, double> srcRelMsToX, Func<double, double> xToSrcRelMs, double trimStartMs, double anchorSec, double dx)
    {
        double anchorRelMs = Math.Max(0, (anchorSec * 1000.0) - trimStartMs);
        double newSrcMs = xToSrcRelMs(srcRelMsToX(anchorRelMs) + dx);
        return ((trimStartMs + newSrcMs) / 1000.0) - anchorSec;
    }

    private void ShowCaptionDragTime()
    {
        if (_captionDragElement is not { } element) return;
        var label = element.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault();
        if (label != null) label.Text = $"{AiCaptionReviewWindow.ClockText(ShownSec(_captionDragCurrentStartSec))} – {AiCaptionReviewWindow.ClockText(ShownSec(_captionDragCurrentEndSec))}";
    }

    private void UpdateCaptionDrag(double dx, double deltaSec, double minStart, double maxEnd, double w)
    {
        switch (_captionDragTarget)
        {
            case CaptionDragTarget.LeftEdge:
            {
                double candidateStart = Math.Clamp(_captionDragOriginalStartSec + deltaSec, minStart, _captionDragOriginalEndSec - CaptionReviewEdits.MinLineSec);
                _captionDragCurrentStartSec = candidateStart;
                double sRelMs = Math.Max(0, (candidateStart * 1000.0) - _edit.TrimStartMs);
                double eRelMs = Math.Max(0, (_captionDragOriginalEndSec * 1000.0) - _edit.TrimStartMs);
                double x1 = SrcMsToX(sRelMs, w);
                double x2 = SrcMsToX(eRelMs, w);
                Canvas.SetLeft(_captionDragElement, x1);
                _captionDragElement.Width = Math.Max(28.0, x2 - x1);
                break;
            }
            case CaptionDragTarget.RightEdge:
            {
                double candidateEnd = Math.Clamp(_captionDragOriginalEndSec + deltaSec, _captionDragOriginalStartSec + CaptionReviewEdits.MinLineSec, maxEnd);
                _captionDragCurrentEndSec = candidateEnd;
                double sRelMs = Math.Max(0, (_captionDragOriginalStartSec * 1000.0) - _edit.TrimStartMs);
                double eRelMs = Math.Max(0, (candidateEnd * 1000.0) - _edit.TrimStartMs);
                double x1 = SrcMsToX(sRelMs, w);
                double x2 = SrcMsToX(eRelMs, w);
                Canvas.SetLeft(_captionDragElement, x1);
                _captionDragElement.Width = Math.Max(28.0, x2 - x1);
                break;
            }
            case CaptionDragTarget.Move:
            {
                double dur = _captionDragOriginalEndSec - _captionDragOriginalStartSec;
                double candidateStart = Math.Clamp(_captionDragOriginalStartSec + deltaSec, minStart, maxEnd - dur);
                double candidateEnd = candidateStart + dur;
                _captionDragCurrentStartSec = candidateStart;
                _captionDragCurrentEndSec = candidateEnd;
                double sRelMs = Math.Max(0, (candidateStart * 1000.0) - _edit.TrimStartMs);
                double eRelMs = Math.Max(0, (candidateEnd * 1000.0) - _edit.TrimStartMs);
                double x1 = SrcMsToX(sRelMs, w);
                double x2 = SrcMsToX(eRelMs, w);
                Canvas.SetLeft(_captionDragElement, x1);
                _captionDragElement.Width = Math.Max(28.0, x2 - x1);
                break;
            }
        }
    }

    private void OnCaptionsCanvasPointerReleased(object? sender, PointerReleasedEventArgs e) => CommitCaptionDrag(e.Pointer);

    private void CommitCaptionDrag(IPointer? pointer)
    {
        if (_captionDragTarget == CaptionDragTarget.None) return;

        var target = _captionDragTarget;
        int lineId = _captionDragLineId;
        double newStart = _captionDragCurrentStartSec;
        double newEnd = _captionDragCurrentEndSec;

        _captionDragTarget = CaptionDragTarget.None;
        _captionDragLineId = -1;
        _captionDragElement = null;
        pointer?.Capture(null);

        if (SpeakingTrack is not { Lines: not null } track) return;
        var existingLine = track.Lines.FirstOrDefault(l => l.Id == lineId);
        if (existingLine == null) return;

        if (Math.Abs(existingLine.SourceStartSec - newStart) < 0.01 &&
            Math.Abs(existingLine.SourceEndSec - newEnd) < 0.01)
        {
            RedrawCaptionsLane();
            return;
        }

        string actionDesc = target == CaptionDragTarget.Move ? "move caption line" : "adjust caption timing";
        var updatedLines = track.Lines.Select(l => l.Id != lineId ? l : l with
        {
            SourceStartSec = newStart,
            SourceEndSec = newEnd,
            Words = CaptionTimeline.DistributeWords(l.Text, newStart, newEnd)
        }).ToList();
        ApplyCaptionEdit(track with { Lines = updatedLines }, lineId, actionDesc,
            $"Caption timing updated: {AiCaptionReviewWindow.ClockText(ShownSec(newStart))} – {AiCaptionReviewWindow.ClockText(ShownSec(newEnd))}.");
    }

    internal const string OverlapNotice = "This line overlaps another one. Move one of them so both can be read.";
    internal const string FinishListFirstNotice = "Finish checking the captions first: KEEP or throw them away.";
    internal const string WaitForAiNotice = "Wait until AI Captions has finished writing.";

    internal static int CaptionNumber(CaptionTrack? track, int lineId)
    {
        var lines = CaptionReviewEdits.Lines(track);
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].Id == lineId) return i + 1;
        return 0;
    }

    private (IBrush Border, IBrush SelectedBorder, IBrush Background, IBrush SelectedBackground, IBrush Text) CaptionLaneBrushes()
    {
        var warning = ThemeResources.Brush(this, "AppWarningBrush", Brushes.Orange);
        var accent = ThemeResources.Brush(this, "AppAccentBrush", Brushes.Gold);
        var text = ThemeResources.Brush(this, "AppTextPrimaryBrush", Brushes.White);
        Color c = warning is ISolidColorBrush solid ? solid.Color : Colors.Orange;
        return (warning, accent, new SolidColorBrush(c, 0.28), new SolidColorBrush(c, 0.5), text);
    }

    private void ApplyCaptionEdit(CaptionTrack next, int lineId, string undoLabel, string message)
    {
        next = CaptionReviewEdits.MakeRoom(next, CaptionTimeBounds().MaxSec);
        if (_isAiCommentaryPreviewing)
        {
            _aiCommentaryCandidateTrack = next;
            MountPreviewCaptions(next);
            WantNarrationPreview();
            _captionReview?.ApplyFromHost(next, message);
            RuntimeLog.Info("AiCommentary", $"{AiCaptionReviewWindow.EaseTag}: timeline edit '{undoLabel}' went into the captions being checked.");
        }
        else
        {
            PushUndo(undoLabel);
            _edit.CaptionTrack = next.Lines is { Count: > 0 } ? next : null;
            SyncCaptionsPreviewSubtitles();
            UpdateAiCommentaryBtnVisualState();
            ScheduleGranularRecoverySave();
            WantNarrationPreview();
        }
        RedrawCaptionsLane();
        if (CaptionReviewEdits.Overlapping(next).Contains(lineId)) NotifyError(OverlapNotice);
        else Notify(message);
    }

    private void MoveSelectedCaption(double deltaSec)
    {
        if (_selectedCaptionLineId is not { } id || SpeakingTrack is not { } track) return;
        var (min, max) = CaptionTimeBounds();
        if (CaptionReviewEdits.Lines(track).FirstOrDefault(l => l.Id == id) is not { } line) return;
        double shownStart = ShownSec(line.SourceStartSec) + deltaSec;
        double shownLen = ShownSec(line.SourceEndSec) - ShownSec(line.SourceStartSec);
        shownStart = Math.Clamp(shownStart, ShownSec(min), Math.Max(ShownSec(min), ShownSec(max) - shownLen));
        var next = CaptionReviewEdits.SetTimes(track, id, SourceSecFromShown(shownStart), SourceSecFromShown(shownStart + shownLen), min, max);
        if (next.Equals(track)) { Notify("That line cannot move any further."); return; }
        var moved = CaptionReviewEdits.Lines(next).First(l => l.Id == id);
        ApplyCaptionEdit(next, id, "move caption line",
            $"Line {CaptionNumber(next, id)} moved to {AiCaptionReviewWindow.ClockText(ShownSec(moved.SourceStartSec))}.");
    }

    private bool HandleCaptionKey(int lineId, Key key, KeyModifiers mods)
    {
        if (mods is not (KeyModifiers.None or KeyModifiers.Shift)) return false;
        if (key == Key.Enter && mods == KeyModifiers.None) { OpenCaptionLineAsync(lineId).Forget(); return true; }
        if (key is not (Key.Left or Key.Right)) return false;
        double step = mods == KeyModifiers.Shift ? AiCaptionReviewWindow.NudgeSec : AiCaptionReviewWindow.FineStepSec;
        MoveSelectedCaption(key == Key.Left ? -step : step);
        return true;
    }

    public void DeleteCaptionLine(int lineId)
    {
        if (SpeakingTrack is not { Lines: not null } track) return;
        if (track.Lines.All(l => l.Id != lineId)) return;
        int number = CaptionNumber(track, lineId);
        _selectedCaptionLineId = null;
        ApplyCaptionEdit(track with { Lines = track.Lines.Where(l => l.Id != lineId).ToList() }, lineId, "delete caption line",
            $"Caption line {number} deleted. Ctrl+Z to undo.");
    }

    private (double MinSec, double MaxSec) CaptionTimeBounds()
    {
        double minStart = _edit.TrimStartMs / 1000.0;
        double maxEnd = (_edit.TrimEndMs > _edit.TrimStartMs)
            ? _edit.TrimEndMs / 1000.0
            : (minStart + GetDuration());
        return (minStart, maxEnd);
    }

    internal const string OneEditorTag = "CAPTIONONEEDITOR_01";

    private Task OpenCaptionLineAsync(int lineId)
    {
        if (!EnsureCaptionListOpen()) return Task.CompletedTask;
        _captionReview?.ShowLine(lineId, focusWords: true);
        return Task.CompletedTask;
    }

    private bool EnsureCaptionListOpen()
    {
        if (_captionReview != null) return true;
        if (_aiCommentaryRunning) { Notify(WaitForAiNotice); return false; }
        if (_isAiCommentaryPreviewing) OpenCaptionReview();
        else if (OpensKeptCaptions(false, false, _edit.CaptionTrack)) EditKeptCaptions();
        if (_captionReview == null) return false;
        RuntimeLog.Info("AiCommentary", $"{OneEditorTag}: the caption list opened from the timeline.");
        return true;
    }

    private void AddCaptionLineAt(double sourceSec)
    {
        if (!EnsureCaptionListOpen()) return;
        _captionReview?.AddAt(sourceSec);
    }

    private ContextMenu BuildCaptionContextMenu(int lineId, CaptionLine line)
    {
        var rewrite = new MenuItem { Header = "✨ Rewrite this line" };
        ToolTip.SetTip(rewrite, "The AI writes a new line for this moment, in your last caption style.");
        rewrite.Click += async (_, _) => await RegenerateCaptionLineAsync(lineId, line.SourceStartSec, line.SourceEndSec);
        var edit = new MenuItem { Header = "✏ Edit…" };
        edit.Click += async (_, _) => await OpenCaptionLineAsync(lineId);
        var delete = new MenuItem { Header = "🗑 Delete" };
        delete.Click += (_, _) => DeleteCaptionLine(lineId);
        return new ContextMenu { ItemsSource = new object[] { rewrite, edit, new Separator(), delete } };
    }

    internal const string RewriteKillTimesTag = "AIREWRITEKILLS_01";
    internal const string RewriteSetupTag = "AIREWRITESETUP_01";

    internal static double[]? ShiftKillTimes(IReadOnlyList<double> killTimes, double shiftSec)
        => killTimes.Count > 0 ? killTimes.Select(t => t + shiftSec).ToArray() : null;

    private double[]? RewriteKillTimes(double shiftSec)
        => ShiftKillTimes(_aiEliminationTimestamps, _edit.IsMergeMode ? shiftSec : 0);

    internal const string RewriteNoticeTag = "AIREWRITENOTICE_01";
    internal const string RewriteInListTag = "AIREWRITELIST_01";

    internal static string RewriteNotice(int lineId, AiVendor vendor)
        => $"Rewriting line {lineId} with {AiConnectWindowName(vendor)}…";

    private static string AiConnectWindowName(AiVendor vendor) => Controls.AiConnectWindow.CompanyName(vendor);

    private async Task RegenerateCaptionLineAsync(int lineId, double startSec, double endSec)
    {
        if (_aiCommentaryRunning) { Notify(WaitForAiNotice); return; }
        bool checking = _isAiCommentaryPreviewing;
        if (SpeakingTrack is not { } track) return;
        var settings = SettingsManager.Instance;
        var config = settings.GetUsageConfig(AiUsage.Commentary);
        string? oldText = track.Lines?.FirstOrDefault(l => l.Id == lineId)?.Text;

        string apiKey = settings.GetApiKey(config.Vendor);
        if (!AiAccountFix.IsUsable(settings, config.Vendor))
        {
            RuntimeLog.Info("AiCommentary", $"{RewriteSetupTag}: no usable AI for the rewrite; opening the setup.");
            if (!await AiSetupWizardWindow.EnsureApiKeyConfiguredAsync(this, config.Vendor, AiUsage.Commentary)) return;
            settings = SettingsManager.Instance;
            config = settings.GetUsageConfig(AiUsage.Commentary);
            apiKey = settings.GetApiKey(config.Vendor);
            if (string.IsNullOrWhiteSpace(apiKey)) return;
        }

        double duration = Math.Max(0.5, endSec - startSec);
        string videoPath = _edit.VideoPath;
        double requestStartSec = startSec;
        double timelineOffsetSec = _edit.TrimStartMs / 1000.0;
        double examineShiftSec = 0;
        if (_edit.IsMergeMode && _mergeSource != null)
        {
            var clip = _mergeSource.Clips.FirstOrDefault(c => (startSec * 1000.0) >= (c.StartMs - MergeEditorSource.FrameMs) && (endSec * 1000.0) <= (c.EndMs + MergeEditorSource.FrameMs));
            if (clip != null)
            {
                videoPath = clip.Path;
                double clampedStartMs = Math.Clamp(startSec * 1000.0, clip.StartMs, clip.EndMs);
                requestStartSec = clip.ToSourceUs(clampedStartMs) / 1_000_000.0;
                timelineOffsetSec = requestStartSec - startSec;
                examineShiftSec = timelineOffsetSec;
            }
            else
            {
                await ErrorReporter.ShowAsync(this, "Caption Crosses Two Clips",
                    "This caption runs across two merged clips. Move or shorten it so it sits inside one clip, then rewrite it.");
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
        {
            await ErrorReporter.ShowAsync(this, "File Not Found", "The video clip file could not be found.");
            return;
        }

        string effectiveModel = settings.GetEffectiveModel(AiUsage.Commentary);
        var profile = CommentaryProfiles.InitialFor(track, settings.AiCommentaryLastProfile);
        var request = new CommentaryRequest(
            videoPath,
            requestStartSec,
            duration,
            config.Vendor,
            effectiveModel,
            track.Tone,
            profile,
            track.Language,
            track.Style,
            track.Position,
            Timeline: OutTimeline(),
            TimelineOffsetSec: timelineOffsetSec,
            Personality: Services.CommentaryPersonalitySettings.Remembered(settings, track.Tone),
            KillTimesSec: CommentaryProfiles.IsGame(profile) ? RewriteKillTimes(requestStartSec - startSec) : null,
            RewriteOf: oldText,
            Look: track.Look,
            Size: track.Size,
            ForVoice: track.Voice != CaptionVoice.Off,
            Examine: WholeEditExamine(examineShiftSec),
            OtherLines: track.Lines!.Where(l => l.Id != lineId).Select(l => l.Text).ToList());

        var est = AiCostEstimator.EstimateCommentary(config.Vendor, effectiveModel, duration, isRewrite: true,
            storyStills: CommentaryService.StoryStillCount(request));
        using var usage = AiUsageMeter.BeginTask("AI Commentary Rewrite", config.Vendor);
        var ct = _aiCommentaryCts.Renew();
        _aiCommentaryRunning = true;
        _closeDuringCommentaryConfirmed = false;
        if (AiCommentaryBtnCtl is { } rewriteButton) rewriteButton.IsEnabled = false;
        if (AiCommentaryProgressOverlayCtl is { } rewriteOverlay) rewriteOverlay.IsVisible = true;
        var rewriteProgress = new AiProgressTracker($"Rewriting line {CaptionNumber(track, lineId)}");
        var rewritePanel = this.FindNameScope()?.Find("AiCommentaryProgressPanel") as Controls.AiProgressPanel;
        rewritePanel?.Track(rewriteProgress);
        var statusProgress = new Progress<string>(msg =>
        {
            if (!ct.IsCancellationRequested && AiCommentaryStatusLabelCtl is { } label) label.Text = msg;
        });
        Action<string> stepLog = msg =>
        {
            RuntimeLog.Info("AiCommentary", msg);
        };
        RuntimeLog.Info("AiCommentary", $"Rewriting line #{lineId} via {AiVisionProviders.DisplayName(config.Vendor)} ({effectiveModel}) · {AiCostEstimator.FormatPreRunBanner(est, config.Vendor, effectiveModel)}");
        Notify(RewriteNotice(CaptionNumber(track, lineId), config.Vendor));

        bool retryAfterFix = false;
        try
        {
            CommentaryResult genResult;
            using (AiProgress.Use(rewriteProgress))
                genResult = await CommentaryService.GenerateCommentaryWithReportAsync(request, apiKey, statusProgress, stepLog, ct);
            var genTrack = genResult.Track;
            rewriteProgress.Finish();
            ct.ThrowIfCancellationRequested();
            string summary = usage.SummaryWithEstimate(est);
            if (checking)
            {
                RuntimeLog.Info("AiUsage", $"AI Commentary Rewrite: {summary}");
                if (!_isAiCommentaryPreviewing || SpeakingTrack is not { Lines: not null } current || current.Lines.All(l => l.Id != lineId))
                {
                    Notify("The captions were kept or thrown away while writing, so the new line was not used.");
                    return;
                }
                if (genTrack.Lines is not { Count: > 0 } || genTrack.Lines[0] is not { } fresh)
                {
                    Notify($"The AI wrote no new words for this line. {summary}");
                    return;
                }
                RuntimeLog.Info("AiCommentary", $"{RewriteInListTag}: line #{lineId} rewritten while the captions are being checked.");
                var rewritten = current.Lines.Select(l => l.Id != lineId ? l : l with
                {
                    Text = fresh.Text,
                    Confidence = fresh.Confidence,
                    Emphasis = fresh.Emphasis,
                    Pronunciations = null,
                    Words = CaptionTimeline.DistributeWords(fresh.Text, l.SourceStartSec, l.SourceEndSec)
                }).ToList();
                ApplyCaptionEdit(current with { Lines = rewritten }, lineId, "rewrite caption line",
                    $"Line {CaptionNumber(current, lineId)} rewritten. Undo brings the old words back.");
                return;
            }
            if (!ReferenceEquals(track, _edit.CaptionTrack))
            {
                Notify("Captions changed while writing. Your edits were kept; try again.");
                return;
            }
            RuntimeLog.Info("AiUsage", $"AI Commentary Rewrite: {summary}");
            if (genTrack.Lines is { Count: > 0 } && genTrack.Lines[0] is { } newLine)
            {
                var updatedLines = track.Lines!.Select(l =>
                {
                    if (l.Id != lineId) return l;
                    var words = CaptionTimeline.DistributeWords(newLine.Text, startSec, endSec);
                    return l with
                    {
                        Text = newLine.Text,
                        SourceStartSec = startSec,
                        SourceEndSec = endSec,
                        Confidence = newLine.Confidence,
                        Emphasis = newLine.Emphasis,
                        Words = words
                    };
                }).ToList();

                BeginAiCommentaryPreview(track with { Lines = updatedLines, Profile = profile }, startSec);
                if (AiCommentaryPreviewBarCtl is { } bar)
                    SetAiUsageLines(bar, "AiCommentary", (summary, genResult.ContextNote ?? "Review the new line, then Keep or Discard."));
            }
            else
            {
                Notify($"The AI wrote no new words for this line. {summary}");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Notify($"Caption rewrite cancelled. {usage.SummaryWithEstimate(est)}");
        }
        catch (Exception ex)
        {
            RuntimeLog.Fail("AiCommentary", $"Regeneration failed: {ex.Message}");
            if (AiAccountFix.Find(ex) is { } account)
                retryAfterFix = await AiAccountFix.OfferAsync(this, account, AiUsage.Commentary);
            else
                await ErrorReporter.ShowAsync(this, "Rewrite Failed", $"The caption line could not be rewritten. {FreeVideoStudio.App.Infrastructure.UserFacingError.Describe(ex)}\n\n{usage.SummaryWithEstimate(est)}", ex.ToString());
        }
        finally
        {
            _aiCommentaryRunning = false;
            rewritePanel?.Track(null);
            if (AiCommentaryProgressOverlayCtl is { } overlay) overlay.IsVisible = false;
            if (AiCommentaryBtnCtl is { } button) button.IsEnabled = true;
        }
        if (retryAfterFix)
            Dispatcher.UIThread.Post(() => RegenerateCaptionLineAsync(lineId, startSec, endSec).Forget());
    }
}
