using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App;

public partial class GranularSpeedEditorWindow : ICaptionReviewHost
{
    internal const string CaptionReviewTag = CaptionReviewEdits.Tag;
    private AiCaptionReviewWindow? _captionReview;

    private void OpenCaptionReview()
    {
        if (!_isAiCommentaryPreviewing || _aiCommentaryCandidateTrack is not { } candidate) return;
        if (_captionReview != null) { _captionReview.Activate(); return; }
        var review = new AiCaptionReviewWindow(this, candidate, _editingKeptCaptions ? WriteNewCaptionsWithAi : null,
            _editingKeptCaptions ? _aiCommentaryOriginalTrack ?? new CaptionTrack(Lines: Array.Empty<CaptionLine>()) : null);
        review.Closed += (_, _) => { if (ReferenceEquals(_captionReview, review)) _captionReview = null; };
        _captionReview = review;
        review.Closed += (_, _) => SetBarKeepVisible(true);
        SetBarKeepVisible(false);
        RuntimeLog.Info("AiCommentary", $"{CaptionReviewTag}: opened the caption review list with {candidate.Lines?.Count ?? 0} line(s).");
        review.Show(this);
    }

    private void SetBarKeepVisible(bool visible)
    {
        if (AiCommentaryAcceptBtnCtl is { } keep) keep.IsVisible = visible;
        if (AiCommentaryDiscardBtnCtl is { } discard) discard.IsVisible = visible;
    }

    internal const string ShownClockTag = "CAPTIONCLOCK_01";

    double ICaptionReviewHost.ToShownSec(double sourceSec) => ShownSec(sourceSec);

    double ICaptionReviewHost.FromShownSec(double shownSec) => SourceSecFromShown(shownSec);

    internal static double ShownSecFor(OutputTimeline timeline, double trimStartSec, double sourceSec)
        => timeline.SourceToOutput(Math.Max(0, sourceSec - trimStartSec));

    internal static double SourceSecFor(OutputTimeline timeline, double trimStartSec, double shownSec)
        => trimStartSec + timeline.OutputToSourceRelative(Math.Clamp(shownSec, 0, Math.Max(0.001, timeline.TotalOutputSeconds)));

    private double ShownSec(double sourceSec) => ShownSecFor(OutTimeline(), _edit.TrimStartMs / 1000.0, sourceSec);

    private double SourceSecFromShown(double shownSec) => SourceSecFor(OutTimeline(), _edit.TrimStartMs / 1000.0, shownSec);

    private void CloseCaptionReview()
    {
        var review = _captionReview;
        _captionReview = null;
        review?.CloseFromHost();
    }

    (double Min, double Max) ICaptionReviewHost.ReviewBounds => CaptionTimeBounds();

    double ICaptionReviewHost.ReviewPlayheadSec => (_edit.TrimStartMs + _playheadMs) / 1000.0;

    bool ICaptionReviewHost.ReviewVoiceReady => _granularRecoveryPaths != null && NarrationService.Ready(_granularRecoveryPaths);

    void ICaptionReviewHost.ReviewTogglePlay() => TogglePlayPause();

    Task<bool> ICaptionReviewHost.ReviewConfirmThrowAwayAsync(Avalonia.Controls.Window owner, string message)
        => ConfirmDialogWindow.AskAsync(owner, message, AiCaptionReviewWindow.ThrowAwayTitle, "Throw away", "Keep editing", destructive: true);

    private async Task ThrowAwayPreviewAsync()
    {
        if (!_isAiCommentaryPreviewing) return;
        bool changed = !Equals(_aiCommentaryCandidateTrack, _aiCommentaryOriginalTrack);
        string? ask = AiCaptionReviewWindow.ThrowAwayQuestion(_editingKeptCaptions, changed);
        if (ask != null && !await ConfirmDialogWindow.AskAsync(this, ask, AiCaptionReviewWindow.ThrowAwayTitle, "Throw away", "Keep editing", destructive: true))
        {
            RuntimeLog.Info("AiCommentary", $"{AiCaptionReviewWindow.EaseTag}: throw away cancelled from the editor bar.");
            return;
        }
        EndAiCommentaryPreview(accept: false);
    }

    void ICaptionReviewHost.ReviewPlayFrom(double sec)
    {
        SetPlayheadFromScrub(Math.Max(0, sec * 1000.0 - _edit.TrimStartMs));
        _videoHost?.IpcClient?.SetPropertyAsync("pause", "no").Forget();
    }

    void ICaptionReviewHost.ReviewPause() => _videoHost?.IpcClient?.SetPropertyAsync("pause", "yes").Forget();

    void ICaptionReviewHost.ReviewPreview(CaptionTrack track)
    {
        if (!_isAiCommentaryPreviewing) return;
        _aiCommentaryCandidateTrack = track;
        MountPreviewCaptions(track);
        WantNarrationPreview();
        RedrawCaptionsLane();
    }

    async Task<(CaptionTrack Track, string Message)> ICaptionReviewHost.ReviewAskHowToSayAsync(CaptionTrack track, IReadOnlyList<int> lineIds, CancellationToken ct)
    {
        var settings = AiProviderSwitch.Store.Current;
        var config = settings.GetUsageConfig(AiUsage.Commentary);
        if (!AiAccountFix.IsUsable(settings, config.Vendor))
            return (track, "No AI is connected, so the voice guesses how to say your new words.");
        var lines = CaptionReviewEdits.Lines(track).Where(l => lineIds.Contains(l.Id)).ToList();
        string model = settings.GetEffectiveModel(AiUsage.Commentary);
        using var usage = AiUsageMeter.BeginTask("AI Voice: how to say edited lines", config.Vendor);
        try
        {
            var hints = await VoicePronunciationHints.AskAsync(config.Vendor, settings.GetApiKey(config.Vendor), model, lines,
                m => RuntimeLog.Info("AiCommentary", m), ct);
            int count = hints.Values.Sum(h => h.Count);
            return (CaptionReviewEdits.ApplyPronunciations(track, hints),
                $"The AI checked {lines.Count} line(s) and gave {count} hint(s) for hard words. {usage.PlainSummary()}");
        }
        catch (OperationCanceledException)
        {
            return (track, "Stopped. The voice guesses how to say your new words.");
        }
        catch (Exception ex)
        {
            RuntimeLog.Warn("LocalVoice", $"{VoicePronunciationHints.Tag}: {ex.Message}");
            return (track, $"Could not reach the AI ({UserFacingError.Describe(ex)}). Your words are kept; the voice guesses how to say them.");
        }
    }

    internal const string NoLinesToKeepNotice = "There are no caption lines to keep. Add a line or throw them away.";

    private async Task KeepFromBarAsync()
    {
        if (!_isAiCommentaryPreviewing) return;
        if (_captionReview is { } review) { await review.KeepFromHostAsync(); return; }
        if (_aiCommentaryCandidateTrack?.Lines is not { Count: > 0 }) { Notify(NoLinesToKeepNotice); return; }
        EndAiCommentaryPreview(accept: true);
    }

    void ICaptionReviewHost.ReviewRewriteLine(int lineId)
    {
        if (SpeakingTrack?.Lines?.FirstOrDefault(l => l.Id == lineId) is not { } line) return;
        RegenerateCaptionLineAsync(lineId, line.SourceStartSec, line.SourceEndSec).Forget();
    }

    void ICaptionReviewHost.ReviewFinish(bool accept, CaptionTrack track)
    {
        if (!_isAiCommentaryPreviewing) return;
        _captionReview = null;
        _aiCommentaryCandidateTrack = track;
        EndAiCommentaryPreview(accept && track.Lines is { Count: > 0 });
    }
}
