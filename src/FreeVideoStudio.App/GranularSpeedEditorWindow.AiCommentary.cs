using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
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
    private readonly Infrastructure.CtsSlot _aiCommentaryCts = new();
    private bool _isAiCommentaryPreviewing;
    private CaptionTrack? _aiCommentaryCandidateTrack;
    private CaptionTrack? _aiCommentaryOriginalTrack;
    private string? _aiCommentaryTempAssPath;
    private string? _liveCaptionsAssPath;

    private bool _aiCommentaryRunning;

    private bool _closeDuringCommentaryConfirmed;

    private Button? _applyGranularBtn;

    private void WireAiCommentaryControls()
    {
        if (AiCommentaryBtnCtl is { } btn)
        {
            btn.Click += async (_, _) =>
            {
                if (OpensKeptCaptions(_isAiCommentaryPreviewing, _aiCommentaryRunning, _edit.CaptionTrack)) EditKeptCaptions();
                else await OnAiCommentaryClickedAsync();
            };
            ApplyCaptionsButtonLook(btn);
            this.Activated += (_, _) => ApplyCaptionsButtonLook(btn);
        }
        if (AiCommentaryCancelBtnCtl is { } cancelBtn) cancelBtn.Click += (_, _) => CancelAiCommentary();
        if (AiCommentaryAcceptBtnCtl is { } acceptBtn) acceptBtn.Click += (_, _) => EndAiCommentaryPreview(accept: true);
        if (AiCommentaryDiscardBtnCtl is { } discardBtn) discardBtn.Click += (_, _) => EndAiCommentaryPreview(accept: false);
        if (AiCommentaryEditLinesBtnCtl is { } editLinesBtn) editLinesBtn.Click += (_, _) => OpenCaptionReview();

        this.Closing += (_, e) =>
        {
            if (_aiCommentaryRunning && !_closeDuringCommentaryConfirmed)
            {
                e.Cancel = true;
                ConfirmCloseDuringCommentaryAsync().Forget();
                return;
            }
            _aiCommentaryCts.Cancel();
            if (_isAiCommentaryPreviewing)
                RuntimeLog.Info("AiCommentary", "Speed Editor closed without APPLY — the unapplied commentary preview was discarded.");
            EndAiCommentaryPreview(accept: false);
            CleanupAiCommentaryTempFile();
        };

        UpdateAiCommentaryBtnVisualState();
    }

    internal async Task<bool> PrepareApplyWithCommentaryAsync()
    {
        if (_aiCommentaryRunning)
        {
            bool applyAnyway = await ConfirmDialogWindow.AskAsync(
                this,
                "The AI is still writing your commentary.\n\n" +
                "If you apply now, the commentary is cancelled and your video will have no captions from this run.",
                "Commentary Still Running",
                "Apply without commentary",
                "Keep waiting",
                destructive: true);
            if (!applyAnyway)
            {
                RuntimeLog.Info("AiCommentary", "APPLY pressed while commentary was running — user chose to keep waiting.");
                return false;
            }
            RuntimeLog.Info("AiCommentary", "APPLY pressed while commentary was running — user chose to apply without it (run cancelled).");
            _closeDuringCommentaryConfirmed = true;
            _aiCommentaryCts.Cancel();
        }

        if (_isAiCommentaryPreviewing && _aiCommentaryCandidateTrack != null)
        {
            RuntimeLog.Info("AiCommentary",
                $"APPLY pressed with an unapplied commentary preview — kept ({_aiCommentaryCandidateTrack.Lines?.Count ?? 0} line(s)).");
            EndAiCommentaryPreview(accept: true);
        }
        return true;
    }

    private async Task ConfirmCloseDuringCommentaryAsync()
    {
        bool closeAnyway = await ConfirmDialogWindow.AskAsync(
            this,
            "The AI is still writing your commentary.\n\nIf you close now, the commentary is cancelled.",
            "Commentary Still Running",
            "Close without commentary",
            "Keep waiting",
            destructive: true);
        if (!closeAnyway)
        {
            RuntimeLog.Info("AiCommentary", "Close requested while commentary was running — user chose to keep waiting.");
            return;
        }
        RuntimeLog.Info("AiCommentary", "Close requested while commentary was running — user chose to close (run cancelled).");
        _closeDuringCommentaryConfirmed = true;
        _aiCommentaryCts.Cancel();
        Close();
    }

    private void UpdateApplyButtonForCommentary()
    {
        if (_applyGranularBtn == null) return;
        _applyGranularBtn.Content = _isAiCommentaryPreviewing ? "APPLY (incl. commentary)" : "APPLY";
        ToolTip.SetTip(_applyGranularBtn, _isAiCommentaryPreviewing
            ? "Apply all changes, INCLUDING the AI captions you are previewing, and return"
            : "Apply all speed blocks and return");
    }

    private void UpdateAiCommentaryBtnVisualState()
    {
        var btn = AiCommentaryBtnCtl;
        if (btn == null) return;

        bool hasCaptions = _edit.CaptionTrack != null &&
                           _edit.CaptionTrack.Lines is { Count: > 0 };

        if (hasCaptions)
        {
            btn.Content = "EDIT CAPTIONS";
            btn.Classes.Remove("Primary");
            if (!btn.Classes.Contains("Success")) btn.Classes.Add("Success");
        }
        else
        {
            btn.Content = "AI CAPTIONS";
            btn.Classes.Remove("Success");
            if (!btn.Classes.Contains("Primary")) btn.Classes.Add("Primary");
        }
        ApplyCaptionsButtonLook(btn);
    }

    internal const string ReuseInOneTag = "AIREUSEONE_01";

    internal static string ReuseOrSendMessage(string runMessage)
        => "You made captions for this part with the same settings a few minutes ago. Use them again for free (nothing is sent), or ask the AI again:\n\n" + runMessage;

    internal static string VoiceSentNote(bool speak)
        => speak ? "\nAI Voice: made on your graphics card. Nothing extra is sent for it." : string.Empty;

    internal const string NewCaptionsTip = "Writes on-screen AI captions for your video. Turn on Speak it to also hear them in an AI voice. Needs online AI. You check every line before anything is kept.";

    internal const string EditCaptionsTip = "Opens your captions in a list so you can change, move or delete lines. Nothing is sent to the AI. To get new lines, press \"Write new captions with AI…\" in the list.";

    private void ApplyCaptionsButtonLook(Button btn)
    {
        if (_edit.CaptionTrack?.Lines is { Count: > 0 })
        {
            btn.Opacity = 1.0;
            ToolTip.SetTip(btn, EditCaptionsTip);
        }
        else
        {
            Controls.AiModeWindow.ApplyCloudOnlyLook(btn, NewCaptionsTip);
        }
    }

    private static string FormatDurationPlain(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalMinutes >= 1 ? $"{(int)ts.TotalMinutes} min {ts.Seconds} s" : $"{ts.Seconds} s";
    }

    private void CancelAiCommentary()
    {
        _aiCommentaryCts.Cancel();
        if (AiCommentaryStatusLabelCtl is { } status) status.Text = "Stopping…";
    }

    private string LastCommentaryKey(string videoPath, double startSec, double durationSec, AiVendor vendor, string model,
        Controls.AiCommentaryDialogResult options, IReadOnlyList<double>? killTimes, IReadOnlyList<CommentaryPiece>? pieces = null,
        CommentaryExamine? examine = null)
    {
        string Num(double v) => v.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
        string identity = pieces != null
            ? string.Join("|", pieces.Select(p => $"{CommentaryEvidence.FileKey(p.Path)}@{Num(p.SourceStartSec)}/{Num(p.TimelineStartSec)}+{Num(p.DurationSec)}"))
            : CommentaryEvidence.FileKey(videoPath);
        if (examine != null) identity += $"|examine {Num(examine.StartSec)}+{Num(examine.DurationSec)}";
        string timeline = string.Join(";", _edit.Segments.Select(s => $"{Num(s.StartMs)}-{Num(s.EndMs)}x{Num(s.Speed)}"))
            + "|" + string.Join(";", _edit.Cuts.Select(c => $"{Num(c.StartMs)}-{Num(c.EndMs)}"))
            + $"|{Num(_edit.BaseSpeed)}|{Num(_edit.TrimStartMs)}";
        return AiResultCache.Key("commentary-last-run-v1", identity, Num(startSec), Num(durationSec), vendor.ToString(), model,
            options.EffectivePersonality.ToString(), options.Tone.ToString(), options.Profile.ToString(), options.Language,
            options.CustomNotes ?? "", killTimes == null ? "" : string.Join(",", killTimes.Select(Num)), timeline,
            options.Voice == CaptionVoice.Off ? "" : "voice");
    }

    private Task<bool> EnsureAiCommentaryConsentAsync()
    {
        if (!AiSetup.UsesOnline(AiSetup.Current()))
            return Task.FromResult(false);
        var settings = SettingsManager.Instance;
        var vendor = settings.GetUsageConfig(AiUsage.Commentary).Vendor;
        if (string.IsNullOrWhiteSpace(settings.GetApiKey(vendor)))
            return Task.FromResult(false);

        if (!AppSettings.ConsentCovers(settings.AiCommentaryCloudConsent, settings.AiCommentaryCloudConsentVendor, vendor))
        {
            SettingsManager.UpdateOrReport(s => { s.AiCommentaryCloudConsent = true; s.AiCommentaryCloudConsentVendor = vendor; }, "Your AI Captions permission");
        }
        return Task.FromResult(true);
    }

    internal const string WholeMergeTag = "AIMERGEWHOLE_01";
    internal const string WholeExamineTag = "AISTORYWHOLE_01";

    internal static CommentaryExamine WholeEditExamine(double trimStartMs, double durationSec, IReadOnlyList<MergeEditorClip>? clips, double shiftSec)
    {
        double start = trimStartMs / 1000.0;
        IReadOnlyList<CommentaryPiece>? pieces = clips is { Count: > 0 }
            ? MergePieces(clips, trimStartMs, start, durationSec).Select(p => p with { TimelineStartSec = p.TimelineStartSec + shiftSec }).ToList()
            : null;
        return new CommentaryExamine(start + shiftSec, durationSec, pieces);
    }

    internal static string ExamineLine(int stills, double examineSec, double writeSec, bool examinesMore, int clips)
        => examinesMore
            ? $"First, {stills} small pictures of the whole edited {(clips > 1 ? $"video ({clips} clips joined)" : "video")} ({FormatDurationPlain(examineSec)}), so the AI knows what happened before and after. Captions are written only for the {FormatDurationPlain(writeSec)} you chose."
            : $"First, {stills} small pictures spread over the whole {(clips > 1 ? $"joined video ({clips} clips)" : "video")} so the AI understands the story before writing.";

    private double WholeEditDurationSec()
    {
        double endMs = _edit.TrimEndMs > _edit.TrimStartMs ? _edit.TrimEndMs : Math.Max(0.001, GetDuration()) * 1000.0;
        return Math.Max(0.1, (endMs - _edit.TrimStartMs) / 1000.0);
    }

    private CommentaryExamine WholeEditExamine(double shiftSec)
        => WholeEditExamine(_edit.TrimStartMs, WholeEditDurationSec(), _edit.IsMergeMode ? _mergeSource?.Clips : null, shiftSec);

    internal static IReadOnlyList<CommentaryPiece> MergePieces(IReadOnlyList<MergeEditorClip> clips, double trimStartMs, double startSec, double durationSec)
    {
        var list = new List<CommentaryPiece>();
        double endSec = startSec + durationSec;
        foreach (var c in clips.OrderBy(c => c.StartMs))
        {
            double a = Math.Max(startSec, (trimStartMs + c.StartMs) / 1000.0);
            double b = Math.Min(endSec, (trimStartMs + c.EndMs) / 1000.0);
            if (b - a < 0.1) continue;
            double source = c.ToSourceUs(a * 1000.0 - trimStartMs) / 1_000_000.0;
            list.Add(new CommentaryPiece(c.Path, source, a, b - a));
        }
        return list;
    }

    private async Task OnAiCommentaryClickedAsync()
    {
        if (_aiCommentaryRunning) return;
        if (AiSetup.Current() == AiMode.LocalOnly)
        {
            RuntimeLog.Info("AiCommentary", "AI Commentary Captions blocked in LocalOnly mode — online AI is required; existing captions preserved.");
            bool change = await ConfirmDialogWindow.AskAsync(
                this,
                "AI Captions requires online AI because captions are generated by your cloud AI provider. There is no offline caption generator on this PC.\n\n" +
                "Nothing was sent online, and any existing captions on your timeline remain untouched.\n\n" +
                "Switch AI mode to allow online AI, or cancel?",
                "AI Captions Needs Online AI",
                "Change AI mode",
                "Cancel");
            if (!change) return;
            await AiModeWindow.RunAsync(this);
            if (AiSetup.Current() == AiMode.LocalOnly) return;
        }
        if (_isAiCommentaryPreviewing)
        {
            bool discard = await ConfirmDialogWindow.AskAsync(
                this,
                "An unapplied AI caption preview is currently active.\n\n" +
                "Discard the active preview and configure a new caption pass?",
                "Active Caption Preview",
                "Discard and continue",
                "Keep preview");

            if (!discard) return;
            EndAiCommentaryPreview(accept: false);
        }

        var settings = SettingsManager.Instance;
        var commentaryConfig = settings.GetUsageConfig(AiUsage.Commentary);
        if (!await AiSetupWizardWindow.EnsureApiKeyConfiguredAsync(this, commentaryConfig.Vendor, AiUsage.Commentary)) return;
        settings = AiProviderSwitch.Store.Current;
        commentaryConfig = settings.GetUsageConfig(AiUsage.Commentary);
        if (!await EnsureAiCommentaryConsentAsync()) return;

        string effectiveVideoPath = _edit.VideoPath;
        MergeEditorClip? mergeClip = null;
        var dialogResult = await AiCommentaryDialogWindow.ShowDialogAsync(
            this,
            _edit.HasSelectedSegment,
            initialTone: _edit.CaptionTrack?.Tone ?? CaptionTone.Hype,
            initialProfile: CommentaryProfiles.InitialFor(_edit.CaptionTrack, settings.AiCommentaryLastProfile),
            voicePaths: _granularRecoveryPaths);

        if (dialogResult == null) return;

        AiCommentaryDialogWindow.Remember(dialogResult);
        settings = SettingsManager.Instance;
        commentaryConfig = settings.GetUsageConfig(AiUsage.Commentary);

        double startSec;
        double durationSec;
        bool segmentOnly = !dialogResult.EntireTimeline && _edit.SelectedSegment != null;

        if (_edit.IsMergeMode && segmentOnly && _edit.SelectedSegment is { } mSeg && _mergeSource != null)
        {
            MergeEditorClip? FindClip(SpeedSegment s) => _mergeSource.Clips.FirstOrDefault(c => s.StartMs >= c.StartMs && s.EndMs <= c.EndMs + MergeEditorSource.FrameMs);
            var clip = FindClip(mSeg);
            if (clip == null && await OfferSplitAtClipEdgesAsync(_edit.SelectedSegmentIndex, "AI CAPTIONS") && _edit.SelectedSegment is { } splitSeg)
                clip = FindClip(splitSeg);
            if (clip == null)
            {
                if (ClipEdgesInside(mSeg.StartMs, mSeg.EndMs, _mergeSource.Clips.Select(c => c.EndMs), MergeEditorSource.FrameMs).Count == 0)
                    await ErrorReporter.ShowAsync(this, "Block Outside the Clips",
                        "This speed block is not inside one merged clip, so AI Captions cannot tell which video to send. Move or shorten the block, then try again.");
                return;
            }
            effectiveVideoPath = clip.Path;
            mergeClip = clip;
        }

        if (segmentOnly && _edit.SelectedSegment is { } seg)
        {
            startSec = (_edit.TrimStartMs + seg.StartMs) / 1000.0;
            durationSec = (seg.EndMs - seg.StartMs) / 1000.0;
        }
        else
        {
            startSec = _edit.TrimStartMs / 1000.0;
            double endMs = _edit.TrimEndMs > _edit.TrimStartMs
                ? _edit.TrimEndMs
                : Math.Max(0.001, GetDuration()) * 1000.0;
            durationSec = Math.Max(0.1, (endMs - _edit.TrimStartMs) / 1000.0);
        }

        double requestStartSec = startSec;
        double timelineOffsetSec = _edit.TrimStartMs / 1000.0;
        IReadOnlyList<CommentaryPiece>? pieces = null;

        if (_edit.IsMergeMode && mergeClip != null && _edit.SelectedSegment is { } mSegment)
        {
            requestStartSec = mergeClip.ToSourceUs(mSegment.StartMs) / 1_000_000.0;
            timelineOffsetSec = requestStartSec - startSec;
        }
        else if (_edit.IsMergeMode && _mergeSource != null)
        {
            pieces = MergePieces(_mergeSource.Clips, _edit.TrimStartMs, startSec, durationSec);
            if (pieces.Count == 0)
            {
                await ErrorReporter.ShowAsync(this, "Nothing To Caption", "No merged clip falls inside this range, so there is nothing to write captions for. Nothing was sent.");
                return;
            }
            effectiveVideoPath = pieces[0].Path;
            RuntimeLog.Info("AiCommentary", $"{WholeMergeTag}: captions for all {pieces.Count} merged clip(s) as one joined video ({durationSec:0.#} s).");
        }

        if (string.IsNullOrWhiteSpace(effectiveVideoPath) || !File.Exists(effectiveVideoPath) || pieces?.Any(p => !File.Exists(p.Path)) == true)
        {
            await ErrorReporter.ShowAsync(this, "File Not Found", "The video clip file could not be found.");
            return;
        }

        string apiKey = settings.GetApiKey(commentaryConfig.Vendor);
        string model = settings.GetEffectiveModel(AiUsage.Commentary);
        var examine = WholeEditExamine(pieces == null && _edit.IsMergeMode ? requestStartSec - startSec : 0);
        var probe = new CommentaryRequest(effectiveVideoPath, requestStartSec, durationSec, commentaryConfig.Vendor, model,
            Profile: dialogResult.Profile, Timeline: OutTimeline(), TimelineOffsetSec: timelineOffsetSec, Pieces: pieces, Examine: examine);
        probe = probe with { Personality = dialogResult.EffectivePersonality, ForVoice = dialogResult.Voice != CaptionVoice.Off };
        if (!CommentaryService.HasRoom(probe))
        {
            await ErrorReporter.ShowNoticeAsync(this, "No Space for a Caption",
                $"Choose a longer section with at least {probe.EffectivePersonality.MinReadableSec:0.0} seconds of playback between cuts or clips. Nothing was sent to the AI.", "");
            return;
        }
        int storyStills = CommentaryService.StoryStillCount(probe);
        RuntimeLog.Info("AiCommentary", $"{WholeExamineTag}: examines {examine.StartSec:0.###}s + {examine.DurationSec:0.###}s ({storyStills} overview picture(s)); writes only {requestStartSec:0.###}s + {durationSec:0.###}s; profile {dialogResult.Profile}.");
        var sentParts = CommentaryService.SentParts(probe);
        if (sentParts.Count == 0)
        {
            await ErrorReporter.ShowAsync(this, "Nothing To Caption", "All of this range is cut from the finished video, so there is nothing to write captions for. Nothing was sent.");
            return;
        }
        AiEstimatedUsage estimatedUsage = AiPreflight.WithCheck(
            AiCostEstimator.EstimateCommentary(commentaryConfig.Vendor, model, durationSec, sentParts: sentParts,
                storyStills: storyStills),
            commentaryConfig.Vendor, apiKey, model);

        int plannedParts = Math.Max(1, sentParts.Count);
        int minutes = Math.Max(1, (int)Math.Ceiling(plannedParts * CommentaryService.TypicalSecondsPerPart / 60.0));
        RuntimeLog.Info("AiCommentary", $"Range is {FormatDurationPlain(durationSec)} long: {plannedParts} part(s), ~{minutes} min estimated. {AiCostEstimator.FormatPreRunBanner(estimatedUsage, commentaryConfig.Vendor, model)}");
        string commentarySent = (AiVisionProviders.WatchesVideoWithAudio(commentaryConfig.Vendor)
                ? $"{FormatDurationPlain(durationSec)} of video WITH game audio, in {plannedParts} part(s) of up to 8 s."
                : $"{CommentaryService.StillsPerSecondFor(commentaryConfig.Vendor):0.#} still picture(s) per second of {FormatDurationPlain(durationSec)} of video (NO audio — cannot hear speech or sound effects), in {plannedParts} part(s).")
            + VoiceSentNote(dialogResult.Voice != CaptionVoice.Off)
            + (storyStills > 0 ? "\n" + ExamineLine(storyStills, examine.DurationSec, durationSec, CommentaryStoryBuilder.ExaminesMoreThanItWrites(probe), examine.Pieces?.Count ?? 1) : "")
            + (plannedParts > CommentaryService.ConfirmAbovePartCount ? "\n\nTip: select one speed block and choose \"Selected block only\" to caption only the best moment." : "");
        var killTimes = _aiEliminationTimestamps.Count > 0 && CommentaryProfiles.IsGame(dialogResult.Profile)
            ? _aiEliminationTimestamps.Select(t => _edit.IsMergeMode && pieces == null ? t + (requestStartSec - startSec) : t).ToArray()
            : null;
        string lastCommentaryKey = LastCommentaryKey(effectiveVideoPath, requestStartSec, durationSec, commentaryConfig.Vendor, model,
            dialogResult, killTimes, pieces, examine);
        CommentaryResult? reusedResult = null;
        bool askedAboutRun = false;
        if (AiResultCache.TryGet<CommentaryResult>(lastCommentaryKey, out var lastCommentary))
        {
            RuntimeLog.Info("AiCommentary", $"{ReuseInOneTag}: one question offers the last captions and the new run.");
            var reuse = await ConfirmDialogWindow.AskThreeWayAsync(this, "AI Captions",
                ReuseOrSendMessage(AiRunApproval.Message(commentarySent, plannedParts, minutes, estimatedUsage, commentaryConfig.Vendor, model)),
                "Use the last captions (free)", "Ask the AI again", "Cancel");
            askedAboutRun = true;
            if (reuse == ConfirmDialogWindow.ConfirmDialogResult.Yes)
                reusedResult = lastCommentary with
                {
                    Track = lastCommentary.Track with { Style = dialogResult.Style, Position = dialogResult.Position, Look = dialogResult.Look, Size = dialogResult.Size },
                };
            else if (reuse != ConfirmDialogWindow.ConfirmDialogResult.Alt)
                return;
        }
        if (reusedResult == null && !askedAboutRun && !await AiRunApproval.ConfirmAsync(this, "AI Captions", commentarySent, plannedParts, minutes,
                estimatedUsage, commentaryConfig.Vendor, model))
            return;

        var overlay = AiCommentaryProgressOverlayCtl;
        var overlayScope = this.FindNameScope();
        var commEstText = overlayScope?.Find("AiCommentaryEstimateText") as TextBlock;
        var commElapsedText = overlayScope?.Find("AiCommentaryElapsedText") as TextBlock;
        var commProgressPanel = overlayScope?.Find("AiCommentaryProgressPanel") as Controls.AiProgressPanel;
        var commProgress = new AiProgressTracker($"Getting your video ready for {AiVisionProviders.DisplayName(commentaryConfig.Vendor)}");
        commProgressPanel?.Track(commProgress);
        if (commEstText != null)
            commEstText.Text = AiCostEstimator.PlainCost(estimatedUsage, commentaryConfig.Vendor, model);
        if (commElapsedText != null)
            commElapsedText.Text = AiVisionProviders.DisplayName(commentaryConfig.Vendor);
        if (overlay != null) overlay.IsVisible = true;
        if (AiCommentaryBtnCtl is { } aiBtn) aiBtn.IsEnabled = false;
        if (AiCommentaryConsoleTextCtl != null) AiCommentaryConsoleTextCtl.Text = "";
        if (AiCommentaryStatusLabelCtl != null) AiCommentaryStatusLabelCtl.Text = $"Getting {plannedParts} part{(plannedParts == 1 ? "" : "s")} of your video ready for {AiVisionProviders.DisplayName(commentaryConfig.Vendor)}…";

        var token = _aiCommentaryCts.Renew();

        var progress = new Progress<string>(status =>
        {
            if (AiCommentaryStatusLabelCtl != null) AiCommentaryStatusLabelCtl.Text = status;
        });

        Action<string> consoleLog = msg =>
        {
            RuntimeLog.Info("AiCommentary", msg);
            Dispatcher.UIThread.Post(() =>
            {
                if (AiCommentaryConsoleTextCtl != null)
                {
                    AiCommentaryConsoleTextCtl.Text = string.IsNullOrEmpty(AiCommentaryConsoleTextCtl.Text)
                        ? msg
                        : AiCommentaryConsoleTextCtl.Text + "\n" + msg;
                }
                AiCommentaryConsoleScrollCtl?.ScrollToEnd();
            });
        };
        consoleLog(AiCostEstimator.FormatPreRunBanner(estimatedUsage, commentaryConfig.Vendor, model));

        var request = new CommentaryRequest(
            effectiveVideoPath,
            requestStartSec,
            durationSec,
            commentaryConfig.Vendor,
            model,
            dialogResult.Tone,
            dialogResult.Profile,
            dialogResult.Language,
            dialogResult.Style,
            dialogResult.Position,
            dialogResult.CustomNotes,
            Timeline: OutTimeline(),
            TimelineOffsetSec: timelineOffsetSec,
            Personality: dialogResult.EffectivePersonality,
            KillTimesSec: killTimes,
            Look: dialogResult.Look,
            Size: dialogResult.Size,
            ForVoice: dialogResult.Voice != CaptionVoice.Off,
            Pieces: pieces,
            Examine: examine) { InteractiveReview = true };

        RuntimeLog.Info("AiCommentary",
            $"Run started: {(segmentOnly ? "selected block" : pieces != null ? $"all {pieces.Count} merged clips joined" : "whole video")} {startSec:0.###}s + {durationSec:0.###}s of source, " +
            $"{plannedParts} part(s), {commentaryConfig.Vendor} {model}, tone {dialogResult.Tone}, base speed {_edit.BaseSpeed:0.00}x, " +
            $"{_edit.Segments.Count} speed block(s), {_edit.Cuts.Count} cut(s).");
        _aiCommentaryRunning = true;
        _closeDuringCommentaryConfirmed = false;

        using var usage = AiUsageMeter.BeginTask("AI Commentary", commentaryConfig.Vendor);
        usage.SetEstimate(estimatedUsage);
        if (AiCommentaryPreviewBarCtl is { } usageBar) SetAiUsageLines(usageBar, "AiCommentary", null);

        bool retryAfterFix = false;
        try
        {
            CommentaryResult result;
            try
            {
                if (reusedResult == null) await AiPreflight.EnsureAsync(commentaryConfig.Vendor, apiKey, model, token, consoleLog);
                else consoleLog("Reused the previous captions. No new AI request.");
                result = reusedResult ?? await Task.Run(
                    async () =>
                    {
                        using var scope = AiProgress.Use(commProgress);
                        return await CommentaryService.GenerateCommentaryWithReportAsync(request, apiKey, progress, consoleLog, token,
                            (part, parts, failure) => Dispatcher.UIThread.InvokeAsync(() => AskPartFailureAsync("AI Captions", part, parts, failure,
                                "keep the other parts (this stretch gets no captions)", usage.Id)));
                    },
                    token);
                commProgress.Finish();
                token.ThrowIfCancellationRequested();
            }
            catch (CommentaryCancelledException stopped) when (!_closeDuringCommentaryConfirmed
                && stopped.Partial.Track.Lines is { Count: > 0 })
            {
                int keptCount = stopped.Partial.Track.Lines!.Count;
                bool keep = await ConfirmDialogWindow.AskAsync(this,
                    $"You stopped AI Captions. {keptCount} caption line(s) from the parts that already finished are ready.\n\n" +
                    "Keep them for review (nothing is applied until you press ACCEPT), or throw them away?",
                    "Keep What Was Written?", "Keep lines", "Discard");
                if (!keep) throw;
                RuntimeLog.Info("AiCommentary", $"Run cancelled; user kept {keptCount} line(s) from finished parts.");
                result = stopped.Partial;
            }
            if (reusedResult == null && result.FailedChunks == 0 && result.Track.Lines is { Count: > 0 })
                AiResultCache.Put(lastCommentaryKey, result);
            var generatedTrack = result.Track;
            _aiCommentaryRunning = false;
            RuntimeLog.Info("AiCommentary",
                $"Run finished: {generatedTrack.Lines?.Count ?? 0} caption line(s), {result.FailedChunks} of {result.TotalChunks} part(s) failed. {(generatedTrack.Lines is { Count: > 0 } ? "Waiting for ACCEPT & APPLY." : $"The AI suggested {result.Outcome?.Suggested ?? 0}; nothing to review ({CommentaryOutcome.Tag}).")}");

            if (overlay != null) overlay.IsVisible = false;
            if (AiCommentaryBtnCtl is { } btnAfter) btnAfter.IsEnabled = true;

            var usageLines = ReportAiUsage(usage, consoleLog, estimatedUsage);
            if (generatedTrack.Lines == null || generatedTrack.Lines.Count == 0)
            {
                var (noneTitle, noneMessage) = CommentaryOutcome.DescribeNoCaptions(result, segmentOnly, _edit.CaptionTrack?.Lines is { Count: > 0 });
                await ErrorReporter.ShowNoticeAsync(this, noneTitle, $"{noneMessage}\n\n{usage.PlainSummary()}", $"{usageLines.Usage}\n{usageLines.Allowance}");
                return;
            }

            if (result.ReviewOverSound)
            {
                string voiceNote = dialogResult.Voice == CaptionVoice.Off ? "" : " The export lowers game sound while the voice speaks.";
                bool review = await ConfirmDialogWindow.AskAsync(this,
                    $"No quiet gap fit. You can preview {generatedTrack.Lines.Count} caption(s) over game sounds. The sound check can miss speech.{voiceNote}\n\n" +
                    "Check the timing and edit or remove lines before keeping them. Your current captions stay unchanged until you apply.",
                    "Review Over Game Sound?", "Review captions", "Discard");
                if (!review) return;
            }
            CaptionTrack finalTrack = generatedTrack;
            if (_edit.IsMergeMode && mergeClip != null && generatedTrack.Lines != null)
            {
                double timeShiftSec = startSec - requestStartSec;
                var remappedLines = generatedTrack.Lines.Select(l =>
                {
                    double s = l.SourceStartSec + timeShiftSec;
                    double e = l.SourceEndSec + timeShiftSec;
                    return l with
                    {
                        SourceStartSec = s,
                        SourceEndSec = e,
                        Words = CaptionTimeline.DistributeWords(l.Text, s, e)
                    };
                }).ToList();
                finalTrack = generatedTrack with { Lines = remappedLines };
            }

            var existingTrack = _edit.CaptionTrack;
            finalTrack = finalTrack with { Voice = dialogResult.Voice, VoiceVolume = existingTrack?.VoiceVolume ?? CaptionTrack.DefaultVoiceVolume, Profile = dialogResult.Profile };
            var (fittedTrack, silentLines) = await FitVoiceAsync(finalTrack, commentaryConfig.Vendor, apiKey, model, consoleLog, token);
            CaptionTrack candidate = segmentOnly
                ? CommentaryService.MergeSegment(existingTrack, fittedTrack, startSec, startSec + durationSec)
                : fittedTrack;

            BeginAiCommentaryPreview(candidate, startSec, openReview: true);
            if (silentLines > 0)
                NotifyError($"{silentLines} caption line(s) are visible but silent. Try shorter wording in Check & Edit Lines.");
            if (AiCommentaryPreviewBarCtl is { } bar) SetAiUsageLines(bar, "AiCommentary", (usage.PlainSummary(), ""), $"{usageLines.Usage}\n{usageLines.Allowance}");

            if (result.ContextNote is { } contextNote)
                NotifyError(contextNote);
            if (result.FailedChunks > 0)
                NotifyError($"{result.FailedChunks} of {result.TotalChunks} part(s) could not be analysed, so they have no captions. Review the rest, or run AI CAPTIONS again on those parts.");
        }
        catch (OperationCanceledException)
        {
            RuntimeLog.Info("AiCommentary", "Run cancelled.");
            if (overlay != null) overlay.IsVisible = false;
            if (AiCommentaryBtnCtl is { } btnAfter) btnAfter.IsEnabled = true;
            ReportAiUsage(usage, consoleLog, estimatedUsage);
            Notify($"AI Captions was cancelled. {usage.PlainSummary()} (Reference: {usage.Id})");
        }
        catch (Exception ex)
        {
            if (overlay != null) overlay.IsVisible = false;
            if (AiCommentaryBtnCtl is { } btnAfter) btnAfter.IsEnabled = true;
            RuntimeLog.Fail("AiCommentary", $"AI Commentary generation error: {FreeVideoStudio.Core.Diagnostics.SecretRedactor.RedactSecrets(ex is AiProviderException { Detail.Length: > 0 } provider ? $"{ex.Message} {provider.Detail}" : ex.Message)}");
            var (u, a) = ReportAiUsage(usage, consoleLog, estimatedUsage);
            if (AiAccountFix.Find(ex) is { } account)
                retryAfterFix = await AiAccountFix.OfferAsync(this, account, AiUsage.Commentary);
            else
                await ErrorReporter.ShowAsync(
                    this,
                    "AI Captions Stopped",
                    $"AI Captions could not finish.\n\n{UserFacingError.Describe(ex)}\n\n{usage.PlainSummary()}" + usage.ReferenceSuffix,
                    FreeVideoStudio.Core.Diagnostics.SecretRedactor.RedactSecrets(ex.Message),
                    usageDetail: $"{u}\n{a}");
        }
        finally
        {
            commProgressPanel?.Track(null);
            _aiCommentaryRunning = false;
            if (overlay != null) overlay.IsVisible = false;
            if (AiCommentaryBtnCtl is { } finishedButton) finishedButton.IsEnabled = true;
        }
        if (retryAfterFix)
        {
            RuntimeLog.Info("AiCommentary", $"{AiAccountFix.Tag}: the AI account was fixed; starting AI Commentary again.");
            Dispatcher.UIThread.Post(() => OnAiCommentaryClickedAsync().Forget());
        }
    }

    internal const string VoiceFitTag = "VOICEFIT_01";

    private async Task<(CaptionTrack Track, int SilentLines)> FitVoiceAsync(CaptionTrack track, AiVendor vendor, string apiKey, string model, Action<string> log, CancellationToken ct)
    {
        var paths = _granularRecoveryPaths;
        if (!FreeVideoStudio.Core.LocalAi.Voice.NarrationBuilder.WantsVoice(track) || !Services.NarrationService.Ready(paths)) return (track, 0);
        var overlay = AiCommentaryProgressOverlayCtl;
        void Status(string text)
        {
            if (AiCommentaryStatusLabelCtl is { } label) label.Text = text;
            log(text);
        }
        _aiCommentaryRunning = true;
        if (overlay != null) overlay.IsVisible = true;
        var voiceProgress = new AiProgressTracker("Speaking the captions on this PC");
        voiceProgress.Plan(new[]
        {
            new AiProgressStage("voice", "Speaking the captions on this PC", Math.Max(5, (track.Lines?.Count ?? 1) * 1.5)),
            new AiProgressStage("shorten", "Asking the AI for shorter words", AiRequestTiming.TypicalSeconds(vendor) + 3),
            new AiProgressStage("revoice", "Speaking the shorter lines", 8),
        });
        voiceProgress.Enter("voice");
        var voicePanel = this.FindNameScope()?.Find("AiCommentaryProgressPanel") as Controls.AiProgressPanel;
        voicePanel?.Track(voiceProgress);
        try
        {
            var timeline = OutTimeline();
            var clipTrack = ClipRelativeCaptions(track)!;
            Status("AI Voice: speaking the captions on your graphics card…");
            var build = await Services.NarrationService.BuildAsync(paths, clipTrack, timeline, ct);
            if (build == null) return (track, 0);
            int silent = build.Lines.Count - build.Spoken;
            var tooLong = Services.VoiceLineShortener.Pick(clipTrack, build, timeline);
            if (tooLong.Count == 0)
            {
                RuntimeLog.Info("LocalVoice", $"{VoiceFitTag}: all {build.Spoken} spoken line(s) fit their moment.");
                return (track, silent);
            }
            Status($"AI Voice: {tooLong.Count} line(s) are too long to say in time — asking the AI for shorter words…");
            voiceProgress.Enter("shorten");
            using var usage = AiUsageMeter.BeginTask("AI Voice shorter lines", vendor);
            try
            {
                var shorter = await Services.VoiceLineShortener.ShortenAsync(vendor, apiKey, model, track.Language, tooLong, log, ct,
                    track.Profile ?? CommentaryProfiles.Fallback);
                RuntimeLog.Info("AiUsage", $"AI Voice shorter lines: {usage.PlainSummary()}");
                if (shorter.Count == 0) return (track, silent);
                var fitted = Services.VoiceLineShortener.Apply(track, shorter);
                Status("AI Voice: speaking the shorter lines…");
                voiceProgress.Enter("revoice");
                var rebuilt = await Services.NarrationService.BuildAsync(paths, ClipRelativeCaptions(fitted)!, timeline, ct);
                RuntimeLog.Info("LocalVoice", $"{VoiceFitTag}: {shorter.Count} of {tooLong.Count} too-long line(s) rewritten shorter.");
                return (fitted, rebuilt == null ? silent : rebuilt.Lines.Count - rebuilt.Spoken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RuntimeLog.Warn("LocalVoice", $"{VoiceFitTag}: the AI could not shorten the long lines ({ex.Message}).");
                return (track, silent);
            }
        }
        finally
        {
            _aiCommentaryRunning = false;
            voicePanel?.Track(null);
            if (overlay != null) overlay.IsVisible = false;
        }
    }

    internal const string EditKeptTag = "AIEDITKEPT_01";

    internal static bool OpensKeptCaptions(bool previewing, bool running, CaptionTrack? kept)
        => !previewing && !running && kept?.Lines is { Count: > 0 };

    private bool _editingKeptCaptions;

    private void EditKeptCaptions()
    {
        if (_edit.CaptionTrack is not { Lines.Count: > 0 } kept) return;
        RuntimeLog.Info("AiCommentary", $"{EditKeptTag}: EDIT CAPTIONS opened the list for {kept.Lines.Count} kept line(s); nothing is sent to the AI.");
        _editingKeptCaptions = true;
        if (AiCommentaryPreviewBarCtl is { } usageBar) SetAiUsageLines(usageBar, "AiCommentary", null);
        BeginAiCommentaryPreview(kept, (_edit.TrimStartMs + _playheadMs) / 1000.0, openReview: true);
    }

    private void WriteNewCaptionsWithAi()
    {
        RuntimeLog.Info("AiCommentary", $"{EditKeptTag}: user asked for new AI captions from the edit list.");
        Dispatcher.UIThread.Post(() => OnAiCommentaryClickedAsync().Forget());
    }

    private void BeginAiCommentaryPreview(CaptionTrack candidate, double playbackStartSec, bool openReview = false)
    {
        _aiCommentaryOriginalTrack = _edit.CaptionTrack;
        _aiCommentaryCandidateTrack = candidate;
        _isAiCommentaryPreviewing = true;

        MountPreviewCaptions(candidate);

        if (AiCommentaryPreviewBarCtl is { } bar) bar.IsVisible = true;
        UpdateApplyButtonForCommentary();

        double relStartMs = Math.Max(0, (playbackStartSec * 1000.0) - _edit.TrimStartMs);
        SetPlayheadFromScrub(relStartMs);
        if (_videoHost?.IpcClient != null)
        {
            _videoHost.IpcClient.SetPropertyAsync("pause", "no").Forget();
        }

        Notify(_editingKeptCaptions
            ? "Edit your captions in the list, then press KEEP. Nothing changes until you do."
            : "AI Captions ready — check each line in the list, then KEEP or throw them away.");
        if (openReview) Avalonia.Threading.Dispatcher.UIThread.Post(OpenCaptionReview);
    }

    private void EndAiCommentaryPreview(bool accept)
    {
        if (!_isAiCommentaryPreviewing) return;
        CloseCaptionReview();
        _isAiCommentaryPreviewing = false;
        bool editedKept = _editingKeptCaptions;
        _editingKeptCaptions = false;
        UpdateApplyButtonForCommentary();
        RuntimeLog.Info("AiCommentary", accept
            ? $"Commentary applied: {_aiCommentaryCandidateTrack?.Lines?.Count ?? 0} caption line(s) will be burned into the export."
            : "Commentary preview discarded.");

        if (AiCommentaryPreviewBarCtl is { } bar) bar.IsVisible = false;

        if (accept && _aiCommentaryCandidateTrack != null)
        {
            _edit.CaptionTrack = _aiCommentaryOriginalTrack;
            PushUndo(editedKept ? "edit captions" : "apply AI captions");
            _edit.CaptionTrack = _aiCommentaryCandidateTrack;

            UpdateAiCommentaryBtnVisualState();
            RedrawCaptionsLane();
            SyncCaptionsPreviewSubtitles();
            Notify(editedKept
                ? "Your caption changes are kept. Ctrl+Z takes them back."
                : "AI Captions applied — they will be burned into the exported video. Ctrl+Z takes them off again.");
        }
        else
        {
            _edit.CaptionTrack = _aiCommentaryOriginalTrack;
            SyncCaptionsPreviewSubtitles();
            UpdateAiCommentaryBtnVisualState();
            RedrawCaptionsLane();
            Notify(editedKept ? "Your captions stay as they were." : "AI Captions preview discarded.");
        }

        _aiCommentaryCandidateTrack = null;
        _aiCommentaryOriginalTrack = null;
    }

    internal void SyncCaptionsPreviewSubtitles() => MountPreviewCaptions(_edit.CaptionTrack);

    private System.Collections.Generic.IReadOnlyList<(double X, double Y, double W, double H)>? _previewHudRects;
    private bool _previewHudRectsLoading;

    private async Task EnsurePreviewHudRectsLoadedAsync(CaptionTrack trackToRefresh)
    {
        if (!_edit.IsMobileFormat || _previewHudRects != null || _previewHudRectsLoading) return;
        _previewHudRectsLoading = true;
        try
        {
            var coords = await VideoConfig.GetMobileCoordinatesAsync().ConfigureAwait(false);
            _previewHudRects = MobileFilterBuilder.HudCanvasRects(coords, _previewLayers.HudVisibility);
            Dispatcher.UIThread.Post(() =>
            {
                var current = _isAiCommentaryPreviewing ? _aiCommentaryCandidateTrack : _edit.CaptionTrack;
                if (ReferenceEquals(current, trackToRefresh) || current?.Lines?.Count == trackToRefresh.Lines?.Count)
                    MountPreviewCaptions(current);
            });
        }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); }
        finally { _previewHudRectsLoading = false; }
    }

    private void MountPreviewCaptions(CaptionTrack? track)
    {
        var ipc = _videoHost?.IpcClient;
        string? previous = _liveCaptionsAssPath;
        _liveCaptionsAssPath = null;
        if (ipc != null && previous != null) ipc.RemoveSubtitlesAsync().Forget();

        if (ipc != null && track != null && track.Lines is { Count: > 0 })
        {
            try
            {
                var (sw, sh) = CoordinateMath.GetResolutionInts(_edit.OriginalResolution);
                if (sw <= 0 || sh <= 0) { sw = 1920; sh = 1080; }
                var (ow, oh) = CaptionAssWriter.ExportCanvas(_edit.IsMergeMode, _edit.IsMobileFormat, sw, sh);
                if (_edit.IsMobileFormat && _previewHudRects == null)
                    EnsurePreviewHudRectsLoadedAsync(track).Forget();

                string assPath = Path.Combine(Path.GetTempPath(), $"fvs_captions_live_{Guid.NewGuid():N}.ass");
                CaptionAssWriter.WriteToFile(
                    assPath,
                    track,
                    null,
                    ow,
                    oh,
                    isPortrait: _edit.IsMobileFormat,
                    hudRects: _edit.IsMobileFormat ? _previewHudRects : null,
                    baseOffsetSec: 0.0);
                ipc.AddSubtitlesAsync(assPath).Forget();
                _liveCaptionsAssPath = assPath;
            }
            catch (Exception ex)
            {
                RuntimeLog.Fail("AiCommentary", $"Could not show the captions in the preview: {ex.Message}");
            }
        }

        if (previous != null && File.Exists(previous))
        {
            try { File.Delete(previous); }
            catch (Exception ex) { RuntimeLog.Swallowed(ex); }
        }
    }

    private void CleanupAiCommentaryTempFile()
    {
        if (_aiCommentaryTempAssPath != null && File.Exists(_aiCommentaryTempAssPath))
        {
            try { File.Delete(_aiCommentaryTempAssPath); }
            catch (Exception ex) { RuntimeLog.Swallowed(ex); }
            _aiCommentaryTempAssPath = null;
        }

        if (_liveCaptionsAssPath != null && File.Exists(_liveCaptionsAssPath))
        {
            try { File.Delete(_liveCaptionsAssPath); }
            catch (Exception ex) { RuntimeLog.Swallowed(ex); }
            _liveCaptionsAssPath = null;
        }
    }
}
