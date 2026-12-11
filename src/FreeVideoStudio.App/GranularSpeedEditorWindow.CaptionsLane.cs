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

        bool hasCaptions = _edit.CaptionTrack?.Lines is { Count: > 0 };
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
        var lines = _edit.CaptionTrack!.Lines!;

        var selectedBg = new SolidColorBrush(Color.FromArgb(120, 245, 158, 11));
        var normalBg = new SolidColorBrush(Color.FromArgb(65, 217, 119, 6));
        var selectedBorder = new SolidColorBrush(Color.Parse("#fef08a"));
        var normalBorder = new SolidColorBrush(Color.Parse("#f59e0b"));
        var textColor = new SolidColorBrush(Color.Parse("#fef3c7"));

        foreach (var line in lines)
        {
            double startRelMs = Math.Max(0, (line.SourceStartSec * 1000.0) - _edit.TrimStartMs);
            double endRelMs = Math.Max(0, (line.SourceEndSec * 1000.0) - _edit.TrimStartMs);

            double x1 = SrcMsToX(startRelMs, w);
            double x2 = SrcMsToX(endRelMs, w);
            double blockW = Math.Max(28.0, x2 - x1);

            bool isSelected = _selectedCaptionLineId == line.Id;
            int lineId = line.Id;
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
                [Canvas.LeftProperty] = x1,
                [Canvas.TopProperty] = 3.0
            };

            ToolTip.SetTip(border,
                $"Caption #{line.Id}: [{TimelineLanesControl.FormatClock(line.SourceStartSec)} - {TimelineLanesControl.FormatClock(line.SourceEndSec)}] \"{line.Text}\"\n" +
                "• Drag left/right edges to adjust timing\n" +
                "• Drag center to move in time\n" +
                "• Double-click to edit text, regenerate with AI, or delete");

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("6,*,6"),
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
                var fresh = canvas.Children.OfType<Border>().FirstOrDefault(b => b.Tag is int id && id == lineId) ?? border;
                BeginCaptionDrag(CaptionDragTarget.Move, lineId, currentLine, e.GetPosition(canvas), fresh, e.Pointer);
                e.Handled = true;
            };

            centerBody.DoubleTapped += async (_, e) =>
            {
                e.Handled = true;
                await ShowEditCaptionDialogAsync(lineId);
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

        double startRelMs = Math.Max(0, (_captionDragOriginalStartSec * 1000.0) - _edit.TrimStartMs);
        double curX1 = SrcMsToX(startRelMs, w);
        double newX1 = curX1 + dx;
        double newSrcMs = XToSrcMs(newX1, w);
        double deltaSec = ((_edit.TrimStartMs + newSrcMs) / 1000.0) - _captionDragOriginalStartSec;

        var (minStart, maxEnd) = CaptionTimeBounds();

        switch (_captionDragTarget)
        {
            case CaptionDragTarget.LeftEdge:
            {
                double candidateStart = Math.Clamp(_captionDragOriginalStartSec + deltaSec, minStart, _captionDragOriginalEndSec - 0.2);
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
                double candidateEnd = Math.Clamp(_captionDragOriginalEndSec + deltaSec, _captionDragOriginalStartSec + 0.2, maxEnd);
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

        if (_edit.CaptionTrack?.Lines == null) return;

        var track = _edit.CaptionTrack;
        var existingLine = track.Lines.FirstOrDefault(l => l.Id == lineId);
        if (existingLine == null) return;

        if (Math.Abs(existingLine.SourceStartSec - newStart) < 0.01 &&
            Math.Abs(existingLine.SourceEndSec - newEnd) < 0.01)
        {
            return;
        }

        string actionDesc = target == CaptionDragTarget.Move ? "move caption line" : "adjust caption timing";
        PushUndo(actionDesc);

        var updatedLines = track.Lines.Select(l =>
        {
            if (l.Id != lineId) return l;
            var distributedWords = CaptionTimeline.DistributeWords(l.Text, newStart, newEnd);
            return l with
            {
                SourceStartSec = newStart,
                SourceEndSec = newEnd,
                Words = distributedWords
            };
        }).ToList();

        _edit.CaptionTrack = track with { Lines = updatedLines };
        SyncCaptionsPreviewSubtitles();
        RedrawCaptionsLane();
        ScheduleGranularRecoverySave();
        Notify($"Caption timing updated: {TimelineLanesControl.FormatClock(newStart)} - {TimelineLanesControl.FormatClock(newEnd)}.");
    }

    public void DeleteCaptionLine(int lineId)
    {
        if (_edit.CaptionTrack?.Lines == null) return;

        var track = _edit.CaptionTrack;
        var lineToDelete = track.Lines.FirstOrDefault(l => l.Id == lineId);
        if (lineToDelete == null) return;

        PushUndo("delete caption line");

        var remainingLines = track.Lines.Where(l => l.Id != lineId).ToList();
        _edit.CaptionTrack = remainingLines.Count > 0
            ? track with { Lines = remainingLines }
            : null;

        _selectedCaptionLineId = null;
        SyncCaptionsPreviewSubtitles();
        RedrawCaptionsLane();
        UpdateAiCommentaryBtnVisualState();
        ScheduleGranularRecoverySave();
        Notify($"Caption line #{lineId} deleted. Ctrl+Z to undo.");
    }

    private (double MinSec, double MaxSec) CaptionTimeBounds()
    {
        double minStart = _edit.TrimStartMs / 1000.0;
        double maxEnd = (_edit.TrimEndMs > _edit.TrimStartMs)
            ? _edit.TrimEndMs / 1000.0
            : (minStart + GetDuration());
        return (minStart, maxEnd);
    }

    private async Task ShowEditCaptionDialogAsync(int lineId)
    {
        if (_edit.CaptionTrack?.Lines == null) return;
        var line = _edit.CaptionTrack.Lines.FirstOrDefault(l => l.Id == lineId);
        if (line == null) return;

        var (minSec, maxSec) = CaptionTimeBounds();
        var dialog = new EditCaptionDialogWindow(line, minSec, maxSec > minSec ? maxSec : null);
        await dialog.ShowDialog(this);

        if (dialog.Result == null) return;

        var res = dialog.Result;
        switch (res.Action)
        {
            case EditCaptionAction.Delete:
                DeleteCaptionLine(lineId);
                break;

            case EditCaptionAction.Regenerate:
                await RegenerateCaptionLineAsync(lineId, res.StartSec, res.EndSec);
                break;

            case EditCaptionAction.Save:
                UpdateCaptionLine(lineId, res.Text, res.StartSec, res.EndSec);
                break;
        }
    }

    private void UpdateCaptionLine(int lineId, string newText, double newStart, double newEnd)
    {
        if (_edit.CaptionTrack?.Lines == null) return;
        var track = _edit.CaptionTrack;

        PushUndo("edit caption line");

        var updatedLines = track.Lines.Select(l =>
        {
            if (l.Id != lineId) return l;
            var distributedWords = CaptionTimeline.DistributeWords(newText, newStart, newEnd);
            return l with
            {
                Text = newText,
                SourceStartSec = newStart,
                SourceEndSec = newEnd,
                Words = distributedWords
            };
        }).ToList();

        _edit.CaptionTrack = track with { Lines = updatedLines };
        SyncCaptionsPreviewSubtitles();
        RedrawCaptionsLane();
        ScheduleGranularRecoverySave();
        Notify($"Caption #{lineId} saved. Ctrl+Z to undo.");
    }

    private ContextMenu BuildCaptionContextMenu(int lineId, CaptionLine line)
    {
        var rewrite = new MenuItem { Header = "✨ Rewrite this line" };
        ToolTip.SetTip(rewrite, "The AI writes a new line for this moment, in your last commentary style.");
        rewrite.Click += async (_, _) => await RegenerateCaptionLineAsync(lineId, line.SourceStartSec, line.SourceEndSec);
        var edit = new MenuItem { Header = "✏ Edit…" };
        edit.Click += async (_, _) => await ShowEditCaptionDialogAsync(lineId);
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

    internal static string RewriteNotice(int lineId, AiVendor vendor)
        => $"Rewriting line #{lineId} with {AiConnectWindowName(vendor)}…";

    private static string AiConnectWindowName(AiVendor vendor) => Controls.AiConnectWindow.CompanyName(vendor);

    private async Task RegenerateCaptionLineAsync(int lineId, double startSec, double endSec)
    {
        if (_edit.CaptionTrack == null || _aiCommentaryRunning || _isAiCommentaryPreviewing) return;
        var track = _edit.CaptionTrack;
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
                await ErrorReporter.ShowAsync(this, "Cross-Clip Caption",
                    "This caption spans across two merged clips. Shorten or adjust the caption timing so it lies within one clip to rewrite it.");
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
        var rewriteProgress = new AiProgressTracker($"Rewriting line #{lineId}");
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
        Notify(RewriteNotice(lineId, config.Vendor));

        bool retryAfterFix = false;
        try
        {
            CommentaryResult genResult;
            using (AiProgress.Use(rewriteProgress))
                genResult = await CommentaryService.GenerateCommentaryWithReportAsync(request, apiKey, statusProgress, stepLog, ct);
            var genTrack = genResult.Track;
            rewriteProgress.Finish();
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(track, _edit.CaptionTrack))
            {
                Notify("Captions changed while writing. Your edits were kept; try again.");
                return;
            }
            string summary = usage.SummaryWithEstimate(est);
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
                Notify($"AI did not generate replacement text for this block. {summary}");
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
                await ErrorReporter.ShowAsync(this, "Regeneration Failed", $"The caption line could not be rewritten. {FreeVideoStudio.App.Infrastructure.UserFacingError.Describe(ex)}\n\n{usage.SummaryWithEstimate(est)}", ex.ToString());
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
