using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App.Controls;

internal enum PickerState
{
    Mark,
    Tracking,
    Review,
}

public partial class AiSubjectPickerWindow
{
    public const string OneScreenTag = "AIONESCREEN_01";

    public const string CancelGuardTag = "AIPICKCANCEL_01";

    private PickerState _state = PickerState.Mark;
    private TaskCompletionSource<AiPickerChoice> _choiceTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<AiZoomPreviewAction>? _reviewTcs;
    private AiZoomReviewPanel? _reviewPanel;
    private bool _closingAllowed;
    private bool _asking;
    private bool _closed;
    private int _fixFrame = -1;
    private string? _fixIntro;

    public bool StaysOpenForReview { get; init; }

    public event Action? CancelTrackingRequested;

    internal PickerState StateForTesting => _state;

    public Task<AiPickerChoice> WaitForChoiceAsync() => _choiceTcs.Task;

    private void CloseWith(AiPickerChoice choice)
    {
        Choice = choice;
        _choiceTcs.TrySetResult(choice);
        _closingAllowed = true;
        Close(choice == AiPickerChoice.Track || choice == AiPickerChoice.DescribeManually);
    }

    public void CloseSession()
    {
        if (_closed) return;
        _closingAllowed = true;
        Close(false);
    }

    private void OnCancelClicked()
    {
        if (_state == PickerState.Tracking)
        {
            RequestCancelTracking();
            return;
        }
        Close(false);
    }

    private void RequestCancelTracking()
    {
        SetStatus("Stopping…");
        CancelTrackingRequested?.Invoke();
    }

    private void OnPickerClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closingAllowed || _closed) return;
        switch (_state)
        {
            case PickerState.Tracking:
                e.Cancel = true;
                RequestCancelTracking();
                return;
            case PickerState.Review:
                e.Cancel = true;
                if (!_asking) ConfirmDiscardReviewAsync().Forget();
                return;
            default:
                if (!HasAnyMark)
                {
                    Choice = AiPickerChoice.Cancelled;
                    return;
                }
                e.Cancel = true;
                if (!_asking) ConfirmCancelMarksAsync().Forget();
                return;
        }
    }

    private async Task ConfirmCancelMarksAsync()
    {
        _asking = true;
        try
        {
            bool leave = await ConfirmDialogWindow.AskAsync(this,
                "You marked what to follow. Close AI Zoom and lose those marks?",
                "Discard your marks?", "Discard marks", "Keep marking", destructive: true);
            if (!leave) return;
            Choice = AiPickerChoice.Cancelled;
            _closingAllowed = true;
            Close(false);
        }
        finally
        {
            _asking = false;
        }
    }

    private async Task ConfirmDiscardReviewAsync()
    {
        _asking = true;
        try
        {
            bool discard = await ConfirmDialogWindow.AskAsync(this,
                "Throw this AI zoom away? Your block stays as it was.",
                "Discard AI zoom?", AiZoomReviewPanel.DiscardText, "Keep reviewing", destructive: true);
            if (discard) _reviewTcs?.TrySetResult(AiZoomPreviewAction.Discard);
        }
        finally
        {
            _asking = false;
        }
    }

    private void OnPickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_state == PickerState.Tracking) RequestCancelTracking();
            else Close(false);
            return;
        }
        if (_state == PickerState.Review && _reviewPanel != null && e.Source is not TextBox && _reviewPanel.HandleKey(e))
            e.Handled = true;
    }

    private void SetStatus(string text)
    {
        if (this.FindNameScope()?.Find("SelectionStatusText") is TextBlock status)
        {
            status.Text = text;
            status.Foreground = ThemeResources.Brush(this, "AppTextPrimaryBrush", Avalonia.Media.Brushes.White);
        }
    }

    private void SetMarkingEnabled(bool on)
    {
        var scope = this.FindNameScope();
        if (scope?.Find("MarkArea") is Grid mark) mark.IsEnabled = on;
        if (scope?.Find("SuggestionsRow") is Border row) row.IsEnabled = on;
        foreach (var name in new[] { "DescribeManuallyBtn", "ResampleBtn", "SkipBlockBtn" })
            if (scope?.Find(name) is Button b) b.IsEnabled = on;
    }

    public void ShowTracking(string status)
    {
        _state = PickerState.Tracking;
        _askingUnsure = false;
        _fixIntro = null;
        _fixFrame = -1;
        var scope = this.FindNameScope();
        SetMarkingEnabled(false);
        if (scope?.Find("ConfirmPickerBtn") is Button track)
        {
            track.IsEnabled = false;
            track.Content = "Tracking…";
        }
        if (scope?.Find("PickerProgressPanel") is AiProgressPanel panel)
        {
            _pickerProgress = new Services.AiProgressTracker(status);
            panel.Track(_pickerProgress);
        }
        if (scope?.Find("CancelPickerBtn") is Button cancel) ToolTip.SetTip(cancel, "Stop tracking. Your marks are kept.");
        SetStatus(status);
        UpdateZoomLevelEnabled();
        RedrawHighlights();
    }

    private Services.AiProgressTracker? _pickerProgress;

    public void ReportProgress(string? status, double? fraction)
    {
        if (_state != PickerState.Tracking) return;
        if (!string.IsNullOrWhiteSpace(status))
        {
            SetStatus(status);
            _pickerProgress?.Enter("follow", status);
        }
        if (fraction is double f) _pickerProgress?.Fraction(f);
    }

    public void BackToMarks(string? note = null)
    {
        _state = PickerState.Mark;
        var scope = this.FindNameScope();
        if (scope?.Find("PickerProgressPanel") is AiProgressPanel panel) panel.Track(null);
        _pickerProgress = null;
        if (scope?.Find("CancelPickerBtn") is Button cancel) ToolTip.SetTip(cancel, "Close without zooming. Nothing changes in your video.");
        SetMarkingEnabled(true);
        if (scope?.Find("MarkArea") is Grid mark) mark.IsVisible = true;
        if (scope?.Find("PickerFooter") is Grid footer) footer.IsVisible = true;
        if (scope?.Find("SuggestionsRow") is Border row) row.IsVisible = _cards.Count > 0;
        if (scope?.Find("PickerIntroText") is TextBlock intro) intro.IsVisible = !string.IsNullOrEmpty(intro.Text);
        if (scope?.Find("ReviewHost") is ContentControl host)
        {
            host.Content = null;
            host.IsVisible = false;
        }
        _choiceTcs = new TaskCompletionSource<AiPickerChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        Choice = AiPickerChoice.Cancelled;
        UpdateWizardState();
        if (!string.IsNullOrWhiteSpace(note)) SetStatus(note);
        RedrawHighlights();
    }

    public Task<AiZoomPreviewAction> ReviewAsync(AiZoomReviewPanel panel)
    {
        _state = PickerState.Review;
        _reviewPanel = panel;
        _reviewTcs = new TaskCompletionSource<AiZoomPreviewAction>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcs = _reviewTcs;
        panel.ActionChosen += a => tcs.TrySetResult(a);
        var scope = this.FindNameScope();
        if (scope?.Find("MarkArea") is Grid mark) mark.IsVisible = false;
        if (scope?.Find("PickerFooter") is Grid footer) footer.IsVisible = false;
        if (scope?.Find("SuggestionsRow") is Border row) row.IsVisible = false;
        if (scope?.Find("PickerIntroText") is TextBlock intro) intro.IsVisible = false;
        if (scope?.Find("FallbackNoticeText") is TextBlock fallback) fallback.IsVisible = false;
        if (scope?.Find("PickerHeadlineText") is TextBlock headline) headline.Text = $"{_batchPrefix}{AiZoomReviewPanel.ReviewHeadline}";
        if (scope?.Find("ReviewHost") is ContentControl host)
        {
            host.Content = panel;
            host.IsVisible = true;
        }
        return tcs.Task;
    }

    public async Task EndReviewAsync()
    {
        var panel = _reviewPanel;
        _reviewPanel = null;
        _reviewTcs = null;
        if (panel != null) await panel.StopAsync();
    }

    public async Task<bool> BeginFixAsync(double absTimeSec)
    {
        await EndReviewAsync();
        int k = 0;
        double best = double.MaxValue;
        for (int i = 0; i < _count; i++)
        {
            double d = Math.Abs(_frameTimes[i] - absTimeSec);
            if (d < best) { best = d; k = i; }
        }
        BackToMarks();
        double t = Math.Clamp(absTimeSec, _segmentStartSec, _segmentStartSec + Math.Max(0, _segmentDurationSec));
        bool replaced = await ReplacePictureAsync(k, t);
        _fixFrame = k;
        string clock = AiZoomReviewPanel.FormatClock(t - _segmentStartSec);
        _fixIntro = replaced
            ? $"Picture {k + 1} now shows {clock}, where it went wrong. Click the target there, then press Track. Your other marks are kept."
            : $"Mark the target again in Picture {k + 1}, then press Track. Your other marks are kept.";
        if (!replaced)
        {
            OnFrameClearClicked(k + 1);
            _fixFrame = k;
        }
        UpdateFrameBadge(k + 1);
        UpdateWizardState();
        _hitGrids[k]?.Focus();
        return replaced;
    }
}
