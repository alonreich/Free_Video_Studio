using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App;

public partial class MusicWizardWindow
{
    internal const string AutoFitDeadlineTag = "AIMUSICDEADLINE_01";

    private CancellationTokenSource? _aiAutoFitCts;

    private TextBlock? _aiAutoFitStatusText;

    public void CancelAiAutoFit()
    {
        try
        {
            _aiAutoFitCts?.Cancel();
            SetAiAutoFitStatus("Stopping…");
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
        }
    }

    private void OnAiAutoFitClicked(object? sender, RoutedEventArgs e)
    {
        if (_aiAutoFitCts != null)
        {
            CancelAiAutoFit();
            return;
        }
        if (sender is Button button)
        {
            _aiAutoFitStatusText ??= (button.Parent as Panel)?.Children.OfType<TextBlock>()
                .FirstOrDefault(t => t.Name == "AiAutoFitStatusText");
            ApplyAiAutoFitAsync(button).Forget();
        }
    }

    internal const string SuggestChoiceTag = "AIMUSICCHOICE_01";

    internal static string SuggestionReplaceNote(int songsInList) => songsInList switch
    {
        0 => "Press Listen first to hear it from the suggested start.",
        1 => "Your list has 1 song. You can replace it or add this one at the end. Press Listen first to hear it from the suggested start.",
        _ => $"Your list has {songsInList} songs. You can replace them or add this one at the end. Press Listen first to hear it from the suggested start.",
    };

    private void ListenToSuggestion(MusicTrackItem track, double startSec)
    {
        StopPreview();
        if (!File.Exists(track.FilePath)) return;
        _rowPreviewTrack = track;
        track.IsPreviewing = true;
        _previewCurrentOffset = startSec;
        StartPreviewInternal(startSec);
    }

    private void SetAiAutoFitStatus(string? text, string brushKey = "AppTextMutedBrush")
    {
        if (_aiAutoFitStatusText is not { } status) return;
        status.IsVisible = !string.IsNullOrWhiteSpace(text);
        status.Text = text ?? string.Empty;
        status.Foreground = ThemeResources.Brush(this, brushKey, status.Foreground ?? Avalonia.Media.Brushes.Gray);
    }

    private async Task ApplyAiAutoFitAsync(Button button)
    {
        if (string.IsNullOrWhiteSpace(_videoPath) || !File.Exists(_videoPath))
        {
            SetAiAutoFitStatus("⚠ No video is loaded to analyze.", "AppWarningBrush");
            return;
        }

        if (AvailableTracks.Count == 0)
        {
            SetAiAutoFitStatus("⚠ No songs found. Add songs or click 'Get more songs' first.", "AppWarningBrush");
            return;
        }

        var settings = SettingsManager.Instance;
        var usageConfig = settings.GetUsageConfig(AiUsage.MusicAutoFit);
        var vendor = usageConfig.Vendor;

        if (!await Controls.AiSetupWizardWindow.EnsureApiKeyConfiguredAsync(this, vendor, AiUsage.MusicAutoFit))
        {
            SetAiAutoFitStatus("AI Auto-Fit needs an AI connected. Press AI Auto-Fit again: a short window shows where to get a key.", "AppWarningBrush");
            return;
        }

        settings = SettingsManager.Instance;
        usageConfig = settings.GetUsageConfig(AiUsage.MusicAutoFit);
        vendor = usageConfig.Vendor;
        string apiKey = settings.GetApiKey(vendor);
        if (string.IsNullOrWhiteSpace(apiKey)) return;

        string model = settings.GetEffectiveModel(AiUsage.MusicAutoFit);
        string vendorName = AiVisionProviders.DisplayName(vendor);

        string originalContent = button.Content?.ToString() ?? "AI AUTO-FIT";
        using var usage = AiUsageMeter.BeginTask("AI Music Auto-Fit", vendor);
        using var cts = new CancellationTokenSource();
        using var aiDeadline = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        aiDeadline.CancelAfter(AiMusicAutoFitService.OverallDeadline);
        _aiAutoFitCts = cts;
        var started = DateTime.UtcNow;
        AiEstimatedUsage? est = null;
        bool suggestionApplied = false;
        string estBanner = string.Empty;
        string step = "Getting ready…";
        void Refresh()
        {
            int secs = (int)(DateTime.UtcNow - started).TotalSeconds;
            button.Content = $"✖ CANCEL AI ({secs} s)";
            SetAiAutoFitStatus(string.IsNullOrEmpty(estBanner)
                ? $"🤖 {step}  ·  {secs} s"
                : $"🤖 {step}  ·  {secs} s  ·  {estBanner}");
        }
        string ReportUsageNotice()
        {
            if (usage.Tally.TotalTokens <= 0) return string.Empty;
            RuntimeLog.Info("MUSIC_WIZARD", "AI Auto-Fit usage: " + usage.SummaryWithEstimate(est));
            string line = usage.PlainSummary();
            FloatingNotice.Info(this, line);
            return line;
        }
        var progress = new AiProgressTracker("Finding scenes across your finished video on this PC");
        var progressPanel = this.FindControl<AiProgressPanel>("AiAutoFitProgressPanel");
        progressPanel?.Track(progress);
        var ticker = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        ticker.Tick += (_, _) => Refresh();
        ticker.Start();
        Refresh();
        RuntimeLog.Info("MUSIC_WIZARD", $"AI Auto-Fit started ({vendorName}, model {model}, {AvailableTracks.Count} songs).");

        bool retryAfterFix = false;
        try
        {
            string ffmpegPath = ResolveFfmpegPath();
            step = "Step 1 of 3 — finding scenes across your finished video timeline…";
            Refresh();
            var (scenes, outputDurationSec) = await BuildAiMusicScenesAsync(ffmpegPath, aiDeadline.Token);
            est = AiCostEstimator.EstimateMusicAutoFit(vendor, model, Math.Max(1, scenes.Count), Math.Min(AvailableTracks.Count, AiMusicAutoFitService.MaxSongsInPrompt));
            estBanner = AiCostEstimator.PlainCostShort(est, vendor, model);
            step = $"Step 1 of 3 — taking {scenes.Count} pictures of your video for {vendorName}…";
            Refresh();
            var recommendation = await Task.Run(async () =>
            {
                using var scope = AiProgress.Use(progress);
                return await AiMusicAutoFitService.AutoFitMusicAsync(
                ffmpegPath,
                scenes,
                outputDurationSec,
                AvailableTracks.ToList(),
                vendor,
                apiKey,
                model,
                status =>
                {
                    RuntimeLog.Info("MUSIC_WIZARD", "AI Auto-Fit: " + status);
                    Dispatcher.UIThread.Post(() => { step = status; Refresh(); });
                },
                aiDeadline.Token).ConfigureAwait(false);
            }, aiDeadline.Token);
            progress.Finish();
            progressPanel?.Track(null);
            aiDeadline.Token.ThrowIfCancellationRequested();
            aiDeadline.CancelAfter(Timeout.InfiniteTimeSpan);

            if (recommendation == null)
            {
                ReportUsageNotice();
                SetAiAutoFitStatus($"⚠ {vendorName} could not recommend a song for this video. Nothing was changed.", "AppWarningBrush");
                return;
            }

            var track = AvailableTracks.FirstOrDefault(t => string.Equals(t.FilePath, recommendation.TrackFilePath, StringComparison.OrdinalIgnoreCase));
            if (track == null)
            {
                ReportUsageNotice();
                SetAiAutoFitStatus("⚠ The chosen song is no longer in the list. Nothing was changed.", "AppWarningBrush");
                return;
            }

            _highlightedTrack = track;
            var listbox = MusicListBoxCtl;
            if (listbox != null)
            {
                listbox.SelectedItem = track;
                listbox.ScrollIntoView(track);
            }

            bool append = false;
            int songsBefore = _playlist.Count;
            string songTitle = Path.GetFileNameWithoutExtension(track.FilePath);
            while (true)
            {
                var choice = await ConfirmDialogWindow.AskThreeWayAsync(this, "Suggested song",
                    $"Use '{songTitle}'?\n\n{recommendation.Reason}\n\n{SuggestionReplaceNote(songsBefore)}",
                    "Use song", "▶ Listen first", "Keep my songs");
                cts.Token.ThrowIfCancellationRequested();
                if (choice == ConfirmDialogWindow.ConfirmDialogResult.Alt)
                {
                    ListenToSuggestion(track, recommendation.InSec);
                    continue;
                }
                StopPreview();
                if (choice != ConfirmDialogWindow.ConfirmDialogResult.Yes) { SetAiAutoFitStatus("Your songs were kept."); return; }
                if (songsBefore > 0)
                {
                    var how = await ConfirmDialogWindow.AskThreeWayAsync(this, "Replace your songs?",
                        $"You already have {songsBefore} song{(songsBefore == 1 ? "" : "s")} in your list. Replace {(songsBefore == 1 ? "it" : "them")} with '{songTitle}', or add '{songTitle}' at the end?\n\nCtrl+Z undoes either choice.",
                        $"Replace my {songsBefore} song{(songsBefore == 1 ? "" : "s")}", "Add at the end", "Cancel");
                    cts.Token.ThrowIfCancellationRequested();
                    if (how == ConfirmDialogWindow.ConfirmDialogResult.Alt) append = true;
                    else if (how != ConfirmDialogWindow.ConfirmDialogResult.Yes) { SetAiAutoFitStatus("Your songs were kept."); return; }
                }
                break;
            }
            if (!append) _playlist.Clear();
            double full = track.DurationSec > 0 ? track.DurationSec : recommendation.OutSec;
            var entry = new MusicPlaylistEntry(track.FilePath, full, recommendation.InSec, recommendation.OutSec, UserTrimmed: true);
            _playlist.Add(entry);
            int newIndex = _playlist.Count - 1;
            _selectedSongIndex = newIndex;
            _songStartSeconds = recommendation.InSec;
            suggestionApplied = true;

            StopPreview();

            await EnsurePlaylistDurationsAsync();
            cts.Token.ThrowIfCancellationRequested();
            if (_playlist[newIndex].FullSec > 0) _trackDuration = _playlist[newIndex].FullSec;
            _lastConfiguredTrackPath = _playlist[newIndex].Path;
            QueueSilenceAnalysis();
            EndWizardGesture();

            CancelPhase3Load();
            _phase3Ready = false;
            _previewCurrentOffset = _songStartSeconds;
            _currentStep = StepFit;
            _visitedFit = true;
            _editIndex = newIndex;
            _pendingNewIndex = -1;
            _replaceIndex = -1;
            _addingSong = false;
            _playlistExplicit = true;
            Vm.View = ViewModels.MusicWizardView.Part;
            OnPlaylistChanged();
            UpdateStepVisibility();
            UpdateNextButtonState();

            _phase3LoadCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            int loadVersion = ++_phase3LoadVersion;
            await LoadPhase3DataAsync(_phase3LoadCts.Token, loadVersion);
            cts.Token.ThrowIfCancellationRequested();
            if (loadVersion == _phase3LoadVersion && _currentStep == StepFit) AfterFitLoaded();

            string songName = Path.GetFileNameWithoutExtension(recommendation.TrackFilePath);
            string usageSummary = ReportUsageNotice();
            string done = $"✨ {vendorName} ({model}) picked '{songName}'. {recommendation.Reason}"
                + (string.IsNullOrEmpty(usageSummary) ? "" : $" [{usageSummary}]")
                + " (Ctrl+Z puts your previous songs back.)";
            SetSmartFitStatus(done);
            SetAiAutoFitStatus(done, "AppSuccessBrush");
            RuntimeLog.Info("MUSIC_WIZARD", $"AI Auto-Fit picked '{songName}' at {recommendation.InSec:0.0}s.");
            ShowToastSuccess($"✨ AI picked '{songName}'");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested || aiDeadline.IsCancellationRequested)
        {
            ReportUsageNotice();
            bool timedOut = !cts.IsCancellationRequested;
            string text = timedOut
                ? $"⚠ {vendorName} took longer than {(int)AiMusicAutoFitService.OverallDeadline.TotalSeconds} seconds, so AI Auto-Fit stopped. Nothing was changed — try again in a moment."
                : "AI Auto-Fit cancelled. Nothing was changed.";
            if (suggestionApplied) text = "Preview loading stopped. The song you approved is kept; Ctrl+Z restores your previous songs.";
            SetAiAutoFitStatus(text, timedOut ? "AppWarningBrush" : "AppTextMutedBrush");
            RuntimeLog.Info("MUSIC_WIZARD", timedOut ? "AI Auto-Fit timed out." : "AI Auto-Fit cancelled by the user.");
        }
        catch (AiMusicAutoFitException ex)
        {
            ReportUsageNotice();
            SetAiAutoFitStatus("⚠ " + ex.Message, "AppWarningBrush");
            RuntimeLog.Info("MUSIC_WIZARD", "AI Auto-Fit: " + ex.Message);
        }
        catch (AiProviderException ex)
        {
            ReportUsageNotice();
            SetAiAutoFitStatus($"⚠ AI Auto-Fit failed: {ex.Message} (Reference: {usage.Id})", "AppDangerBrush");
            RuntimeLog.Fail("MUSIC_WIZARD", GeminiClient.Redact($"AI Auto-Fit failed: {ex.Kind} {ex.Message} {ex.Detail}", apiKey));
            if (AiAccountFix.KindFor(ex.Kind) != AiFixKind.None)
                retryAfterFix = await AiAccountFix.OfferAsync(this, ex, AiUsage.MusicAutoFit);
        }
        catch (Exception ex)
        {
            ReportUsageNotice();
            RuntimeLog.Fail("MUSIC_WIZARD", GeminiClient.Redact($"AI Auto-Fit failed: {ex.Message}", apiKey));
            SetAiAutoFitStatus($"⚠ AI Auto-Fit failed. {FreeVideoStudio.App.Infrastructure.UserFacingError.Describe(ex)} Nothing was changed.", "AppDangerBrush");
        }
        finally
        {
            ticker.Stop();
            progressPanel?.Track(null);
            if (ReferenceEquals(_aiAutoFitCts, cts)) _aiAutoFitCts = null;
            button.Content = originalContent;
            button.IsEnabled = true;
        }
        if (retryAfterFix)
        {
            SetAiAutoFitStatus("AI connected. Starting AI Auto-Fit again…", "AppTextMutedBrush");
            Dispatcher.UIThread.Post(() => ApplyAiAutoFitAsync(button).Forget());
        }
    }

    private async Task<(System.Collections.Generic.List<AiMusicScene> Scenes, double OutputSec)> BuildAiMusicScenesAsync(
        string ffmpegPath,
        CancellationToken ct = default)
    {
        var scenes = new System.Collections.Generic.List<AiMusicScene>();
        double outputSec = GetPhase3VideoDurationSeconds();

        if (!_isMergerMode || _mergerVideos == null || _mergerVideos.Count == 0)
        {
            foreach (double f in new[] { 0.12, 0.35, 0.60, 0.85 })
            {
                ct.ThrowIfCancellationRequested();
                double outT = outputSec * f;
                double src = _trimStartMs / 1000.0 + MapPhase3OutputToSourceRelativeSeconds(outT);
                scenes.Add(new AiMusicScene(_videoPath, src, outT));
            }
            return (scenes, outputSec);
        }

        if (MergerComposite is { Clips.Count: > 0 } comp)
        {
            var active = comp.Clips.Where(c => c.OutputLengthSec > 0.05 && File.Exists(c.Path)).ToList();
            if (active.Count > 0)
            {
                double totalCompOut = active.Sum(c => c.OutputLengthSec);
                int frames = Math.Clamp(active.Count, 4, 8);
                var chosen = active.Count <= frames
                    ? Enumerable.Range(0, active.Count).ToList()
                    : Enumerable.Range(0, frames).Select(k => (int)Math.Round(k * (active.Count - 1) / (double)(frames - 1))).Distinct().ToList();

                for (int i = 0; i < active.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!chosen.Contains(i)) continue;
                    var cc = active[i];
                    int k = active.Count <= frames ? Math.Max(1, (int)Math.Round(frames * cc.OutputLengthSec / Math.Max(0.1, totalCompOut))) : 1;
                    double startSrcSec = cc.KeepInUs / 1_000_000.0;
                    for (int j = 0; j < k; j++)
                    {
                        double relOut = cc.OutputLengthSec * (j + 0.5) / k;
                        double relSrc = cc.Output.OutputToSourceRelative(relOut);
                        scenes.Add(new AiMusicScene(cc.Path, startSrcSec + relSrc, cc.OutputStartSec + relOut));
                    }
                }
                return (scenes, comp.TotalOutputSec > 0.1 ? comp.TotalOutputSec : outputSec);
            }
        }

        double speed = Math.Max(0.001, _phase3BaseSpeed);
        var clips = new System.Collections.Generic.List<(string Path, double Start, double Len)>();
        string ffprobe = ffmpegPath.Replace("ffmpeg.exe", "ffprobe.exe");
        for (int i = 0; i < _mergerVideos.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            double start = MergerWindowStart(i);
            double len = MergerWindowDuration(i) ?? 0;
            if (len <= 0)
            {
                try { len = await new FreeVideoStudio.Core.Media.MediaProber(ffprobe, _mergerVideos[i]).GetDurationAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { RuntimeLog.Swallowed(ex); len = 0; }
            }
            if (len > 0.05) clips.Add((_mergerVideos[i], start, len));
        }
        if (clips.Count == 0) return (scenes, outputSec);

        double total = clips.Sum(c => c.Len);
        int flatFrames = Math.Clamp(clips.Count, 4, 8);
        var pick = clips.Count <= flatFrames
            ? Enumerable.Range(0, clips.Count).ToList()
            : Enumerable.Range(0, flatFrames).Select(k => (int)Math.Round(k * (clips.Count - 1) / (double)(flatFrames - 1))).Distinct().ToList();

        double outCursor = 0;
        for (int i = 0; i < clips.Count; i++)
        {
            var c = clips[i];
            if (pick.Contains(i))
            {
                int k = clips.Count <= flatFrames ? Math.Max(1, (int)Math.Round(flatFrames * c.Len / total)) : 1;
                for (int j = 0; j < k; j++)
                {
                    double pos = c.Len * (j + 0.5) / k;
                    scenes.Add(new AiMusicScene(c.Path, c.Start + pos, outCursor + pos / speed));
                }
            }
            outCursor += c.Len / speed;
        }
        return (scenes, outputSec > 0.1 ? outputSec : outCursor);
    }
}
