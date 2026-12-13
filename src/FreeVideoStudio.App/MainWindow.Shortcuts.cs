using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App;

public partial class MainWindow
{
    private void GlobalKeyUpHandler(object? sender, KeyEventArgs e)
    {
        if (Controls.PhaseOverlayControl.FightInputActive) return;

        if (KeyboardFocusPolicy.HotkeysSuspended(TopLevel.GetTopLevel(this)))
            return;

        var kb = SettingsManager.Instance.KeyBinds;
        var playPause = new Avalonia.Input.KeyGesture(kb.PlayPause);
        var markStart = new Avalonia.Input.KeyGesture(kb.MarkStart);
        var markEnd = new Avalonia.Input.KeyGesture(kb.MarkEnd);

        if (playPause.Matches(e) || markStart.Matches(e) || markEnd.Matches(e) || e.Key is Key.Space or Key.Left or Key.Right)
        {
            e.Handled = true;
        }
    }

    private IInputElement? _shortcutSheetReturnFocus;

    private void ToggleShortcutSheet(string source)
    {
        var sheet = ShortcutSheetOverlayCtl;
        if (sheet == null) return;
        if (sheet.IsVisible) CloseShortcutSheet(source);
        else OpenShortcutSheet(source);
    }

    private void OpenShortcutSheet(string source)
    {
        var sheet = ShortcutSheetOverlayCtl;
        if (sheet == null || sheet.IsVisible) return;
        BuildShortcutSheetRows();
        _shortcutSheetReturnFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        sheet.IsVisible = true;
        var close = ShortcutSheetCloseButtonCtl;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (close != null && close.Focus(NavigationMethod.Tab)) return;
            Focus();
        });
        RuntimeLog.Info("UI", $"Keyboard shortcut sheet opened ({source}).");
    }

    private void CloseShortcutSheet(string source)
    {
        var sheet = ShortcutSheetOverlayCtl;
        if (sheet == null || !sheet.IsVisible) return;
        sheet.IsVisible = false;
        var back = _shortcutSheetReturnFocus;
        _shortcutSheetReturnFocus = null;
        if (back is InputElement element && element.IsEffectivelyVisible && element.IsEffectivelyEnabled) element.Focus();
        else Focus();
        RuntimeLog.Info("UI", $"Keyboard shortcut sheet closed ({source}).");
    }

    private void HandleShortcutSheetKey(KeyEventArgs e)
    {
        var close = ShortcutSheetCloseButtonCtl;
        switch (e.Key)
        {
            case Key.Escape:
                CloseShortcutSheet("Esc");
                e.Handled = true;
                return;
            case Key.Tab:
                return;
            case Key.Enter:
            case Key.Space:
                if (close != null && close.IsFocused) return;
                e.Handled = true;
                return;
            case Key.Up:
            case Key.Down:
            case Key.PageUp:
            case Key.PageDown:
            case Key.Home:
            case Key.End:
                return;
            default:
                e.Handled = true;
                return;
        }
    }

    internal const string OpenExportKeysTag = "OPENKEYS_01";

    private bool TryHandleOpenOrExportShortcut(KeyEventArgs e)
    {
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.O && !shift)
        {
            e.Handled = true;
            RuntimeLog.Info("UI", $"{OpenExportKeysTag}: Ctrl+O opens a video.");
            OnUploadVideoClicked(this, new RoutedEventArgs());
            return true;
        }
        if (e.Key == Key.E && !shift)
        {
            e.Handled = true;
            StartExportFromCommand("Ctrl+E");
            return true;
        }
        return false;
    }

    internal const string ExportMenuTag = "EXPORTMENU_01";

    private bool StartExportFromCommand(string source)
    {
        if (ProcessButtonCtl is not { IsEffectivelyEnabled: true, IsVisible: true } export) return false;
        RuntimeLog.Info("UI", $"{OpenExportKeysTag}: {source} starts the export.");
        export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return true;
    }

    private void OnMenuExportVideoClick(object? sender, RoutedEventArgs e) => StartExportFromCommand($"{ExportMenuTag} File › Export Video");

    private void GlobalKeyDownHandler(object? sender, KeyEventArgs e)
    {
        if (Controls.PhaseOverlayControl.FightInputActive) return;

        if (KeyboardFocusPolicy.HotkeysSuspended(TopLevel.GetTopLevel(this)))
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && TryHandleOpenOrExportShortcut(e)) return;

        if (_projectSession != null && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            switch (e.Key)
            {
                case Key.S:
                    e.Handled = true;
                    bool saveAs = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                    RunAfterVoiceTimingAsync(() => saveAs ? _projectSession.SaveAsAsync() : _projectSession.SaveAsync()).Forget();
                    return;

                case Key.O when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                    e.Handled = true;
                    RunAfterVoiceTimingAsync(() => _projectSession.OpenAsync()).Forget();
                    return;

                case Key.Z when !e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                    e.Handled = true;
                    RunAfterVoiceTimingAsync(() => { _projectSession.Undo(); return Task.CompletedTask; }).Forget();
                    return;

                case Key.Y:
                case Key.Z when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                    e.Handled = true;
                    RunAfterVoiceTimingAsync(() => { _projectSession.Redo(); return Task.CompletedTask; }).Forget();
                    return;
            }
        }

        bool questionPressed = e.Key == Key.OemQuestion;
        var sheet = ShortcutSheetOverlayCtl;
        if (sheet != null)
        {
            if (questionPressed)
            {
                ToggleShortcutSheet("keyboard");
                e.Handled = true;
                return;
            }
            if (sheet.IsVisible)
            {
                HandleShortcutSheetKey(e);
                return;
            }
        }

        if (_isThumbnailMarkerSelected && _thumbnailSet && e.Key is Key.Left or Key.Right)
        {
            bool precise = e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.KeyModifiers.HasFlag(KeyModifiers.Control);
            int frames = precise ? 1 : 10;
            MoveThumbnailMarkerByFrames(e.Key == Key.Left ? -frames : frames);
            e.Handled = true;
            return;
        }

        var kb = SettingsManager.Instance.KeyBinds;

        var playPause = new Avalonia.Input.KeyGesture(kb.PlayPause);
        var markStart = new Avalonia.Input.KeyGesture(kb.MarkStart);
        var markEnd = new Avalonia.Input.KeyGesture(kb.MarkEnd);
        var seekFwd = new Avalonia.Input.KeyGesture(kb.SeekForward);
        var seekBack = new Avalonia.Input.KeyGesture(kb.SeekBackward);
        var fineSeekFwdCtrl = new Avalonia.Input.KeyGesture(kb.FineSeekForward, Avalonia.Input.KeyModifiers.Control);
        var fineSeekFwdShift = new Avalonia.Input.KeyGesture(kb.FineSeekForward, Avalonia.Input.KeyModifiers.Shift);
        var fineSeekBackCtrl = new Avalonia.Input.KeyGesture(kb.FineSeekBackward, Avalonia.Input.KeyModifiers.Control);
        var fineSeekBackShift = new Avalonia.Input.KeyGesture(kb.FineSeekBackward, Avalonia.Input.KeyModifiers.Shift);
        var volUp = new Avalonia.Input.KeyGesture(kb.VolumeUp);
        var volDown = new Avalonia.Input.KeyGesture(kb.VolumeDown);
        var aggVolUpCtrl = new Avalonia.Input.KeyGesture(kb.AggressiveVolumeUp, Avalonia.Input.KeyModifiers.Control);
        var aggVolDownCtrl = new Avalonia.Input.KeyGesture(kb.AggressiveVolumeDown, Avalonia.Input.KeyModifiers.Control);

        if (playPause.Matches(e))
        {
            if (TryExecutePlayPause()) e.Handled = true;
        }
        else if (_isMusicBlockFocused && _musicWizardResult != null && (e.Key == Key.Left || e.Key == Key.Right))
        {
            double duration = ActiveVideoHost?.IpcClient?.Duration ?? 0;
            if (duration > 0)
            {
                double dur = _musicWizardResult.TimelineEndSeconds - _musicWizardResult.TimelineStartSeconds;
                double offset = e.KeyModifiers.HasFlag(KeyModifiers.Control) ? 0.05 : ((_trimEndMs - _trimStartMs) / 1000.0) * 0.01;

                double newStart = _musicWizardResult.TimelineStartSeconds + (e.Key == Key.Left ? -offset : offset);
                double newEnd = newStart + dur;

                if (newStart < 0) {
                    newStart = 0;
                    newEnd = dur;
                }
                if (newEnd > duration) {
                    newEnd = duration;
                    newStart = duration - dur;
                }

                _musicWizardResult.TimelineStartSeconds = newStart;
                _musicWizardResult.TimelineEndSeconds = newEnd;
                UpdateTimelineMarkers();
                SaveRecoveryState(label: "move music", gestureKey: "music-nudge");
                e.Handled = true;
            }
        }
        else if (fineSeekFwdCtrl.Matches(e) || fineSeekFwdShift.Matches(e))
        {
            ActiveVideoHost?.IpcClient?.SendCommandAsync("frame-step").Forget();
            e.Handled = true;
        }
        else if (fineSeekBackCtrl.Matches(e) || fineSeekBackShift.Matches(e))
        {
            ActiveVideoHost?.IpcClient?.SendCommandAsync("frame-back-step").Forget();
            e.Handled = true;
        }
        else if (seekFwd.Matches(e))
        {
            ActiveVideoHost?.IpcClient?.SendCommandAsync("seek", Infrastructure.PreviewKeySeek.StepSeconds, "relative+exact").Forget();
            e.Handled = true;
        }
        else if (seekBack.Matches(e))
        {
            ActiveVideoHost?.IpcClient?.SendCommandAsync("seek", -Infrastructure.PreviewKeySeek.StepSeconds, "relative+exact").Forget();
            e.Handled = true;
        }
        else if (aggVolUpCtrl.Matches(e))
        {
            AdjustPreviewMasterVolume(10);
            e.Handled = true;
        }
        else if (aggVolDownCtrl.Matches(e))
        {
            AdjustPreviewMasterVolume(-10);
            e.Handled = true;
        }
        else if (volUp.Matches(e))
        {
            AdjustPreviewMasterVolume(2);
            e.Handled = true;
        }
        else if (volDown.Matches(e))
        {
            AdjustPreviewMasterVolume(-2);
            e.Handled = true;
        }
        else if (markStart.Matches(e))
        {
            if (_markStartCommand?.CanExecute(null) == true)
            {
                _markStartCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (markEnd.Matches(e))
        {
            if (_markEndCommand?.CanExecute(null) == true)
            {
                _markEndCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    private FreeVideoStudio.App.ViewModels.RelayCommand? _playPauseCommand;
    private FreeVideoStudio.App.ViewModels.RelayCommand? _markStartCommand;
    private FreeVideoStudio.App.ViewModels.RelayCommand? _markEndCommand;

    private DateTime _lastTransportToggleUtc = DateTime.MinValue;

    private const int TransportToggleCoalesceMs = 60;

    private bool TryExecutePlayPause()
    {
        if (Controls.PhaseOverlayControl.FightInputActive) return false;

        var now = DateTime.UtcNow;
        if ((now - _lastTransportToggleUtc).TotalMilliseconds < TransportToggleCoalesceMs)
        {
            RuntimeLog.Fail("UI",
                $"Play/Pause was activated twice within {TransportToggleCoalesceMs}ms — the second " +
                "activation was ignored. A transport control has more than one activation path " +
                "wired to it (Command AND Click?); find it and remove one. See DOUBLEFIRE_01.");
            return true;
        }
        _lastTransportToggleUtc = now;

        var btn = PlayPauseButtonCtl;
        if (btn == null || !btn.IsEnabled) return false;

        if (_isMusicBlockFocused)
        {
            _isMusicBlockFocused = false;
            UpdateTimelineMarkers();
        }

        if (ActiveVideoHost?.IpcClient != null)
        {
            RuntimeLog.Info("UI", "User toggled Play/Pause state.");
            TogglePlayPauseTransport();
            return true;
        }
        return false;
    }

    private void ExecuteMarkStart()
    {
        EnsureTrimPointsSet();
        RuntimeLog.Info("UI", $"User clicked MARK START at {TimeSpan.FromMilliseconds(_trimStartMs):hh\\:mm\\:ss\\.ff}.");
        double time = GetCurrentMpvTime();
        if ((_trimEndSet || _trimEndMs > 0) && time * 1000.0 >= _trimEndMs)
        {
            ShowTacticalFeedback("START must be before END.", Controls.NoticeKind.Warning);
            RuntimeLog.Info("UI", $"MARK START blocked: {TimeSpan.FromSeconds(time):hh\\:mm\\:ss\\.ff} is not before END {TimeSpan.FromMilliseconds(_trimEndMs):hh\\:mm\\:ss\\.ff}.");
            return;
        }
        SetTrimStart(time * 1000);
        _trimStartSet = true;
        var markStartButton = MarkStartButtonCtl;
        if (markStartButton != null) markStartButton.Content = $"START: {FormatTime(TimeSpan.FromSeconds(time))}";

        if (ActiveVideoHost?.IpcClient != null)
        {
            ActiveVideoHost.IpcClient.SetPropertyAsync("pause", "no").Forget();
            double durStart = ActiveVideoHost.IpcClient.Duration;
            var sliderStart = TimelineSliderCtl;
            if (sliderStart != null && durStart > 0)
            {
                _isTimerUpdatingSlider = true;
                sliderStart.Value = Math.Clamp((time / durStart) * 100.0, 0.0, 100.0);
                _isTimerUpdatingSlider = false;
                ShowPlayheadBadge(time, sliderStart.Value);
            }
        }

        UiSoundEffect.PlayMark();
        ShowTacticalFeedback($"Start set at {TimeSpan.FromSeconds(time):m\\:ss\\.ff}");
        ShowTimelineGlow(_trimStartMs, Avalonia.Media.Brushes.SeaGreen);
        UpdateTimelineMarkers();
        UpdateEstimatedQuality();
        SaveRecoveryState(label: "mark start");

        TriggerParticleBurst(new Avalonia.Point(Bounds.Width / 2, Bounds.Height * 0.7),
            Controls.ParticleBurstCanvas.BurstPreset.MarkerDrop);
    }

    private void ExecuteMarkEnd()
    {
        EnsureTrimPointsSet();
        RuntimeLog.Info("UI", $"User clicked MARK END at {TimeSpan.FromMilliseconds(_trimEndMs):hh\\:mm\\:ss\\.ff}.");
        double time = GetCurrentMpvTime();
        if (time * 1000.0 <= _trimStartMs)
        {
            ShowTacticalFeedback("END must be after START.", Controls.NoticeKind.Warning);
            RuntimeLog.Info("UI", $"MARK END blocked: {TimeSpan.FromSeconds(time):hh\\:mm\\:ss\\.ff} is not after START {TimeSpan.FromMilliseconds(_trimStartMs):hh\\:mm\\:ss\\.ff}.");
            return;
        }
        _trimEndMs = time * 1000;
        _trimEndSet = true;
        _userExplicitMarkEnd = true;
        RebaseMemesAfterTrimChange();
        _prewarmArmed = true;
        SchedulePrewarm();
        var markEndButton = MarkEndButtonCtl;
        if (markEndButton != null) markEndButton.Content = $"END: {FormatTime(TimeSpan.FromSeconds(time))}";

        if (ActiveVideoHost?.IpcClient != null)
        {
            ActiveVideoHost.IpcClient.SetPropertyAsync("pause", "yes").Forget();
            double durEnd = ActiveVideoHost.IpcClient.Duration;
            var sliderEnd = TimelineSliderCtl;
            if (sliderEnd != null && durEnd > 0)
            {
                _isTimerUpdatingSlider = true;
                sliderEnd.Value = Math.Clamp((time / durEnd) * 100.0, 0.0, 100.0);
                _isTimerUpdatingSlider = false;
                ShowPlayheadBadge(time, sliderEnd.Value);
            }
        }

        UiSoundEffect.PlayMark();
        ShowTacticalFeedback($"End set at {TimeSpan.FromSeconds(time):m\\:ss\\.ff}");
        ShowTimelineGlow(_trimEndMs, Avalonia.Media.Brushes.SeaGreen);
        UpdateTimelineMarkers();
        UpdateEstimatedQuality();
        SaveRecoveryState(label: "mark end");

        TriggerParticleBurst(new Avalonia.Point(Bounds.Width / 2, Bounds.Height * 0.7),
            Controls.ParticleBurstCanvas.BurstPreset.MarkerDrop);
    }

    internal const string ShortcutTipTag = "SHORTCUTTIP_01";

    internal static readonly System.Collections.Generic.Dictionary<string, string> TransportTips = new()
    {
        ["PlayPauseButton"] = "Play or pause the video.",
        ["MarkStartButton"] = "Cut out everything before this point. The final video will start exactly here.",
        ["MarkEndButton"] = "Cut out everything after this point. The final video will end exactly here.",
    };

    internal static string WithShortcut(string tip, Avalonia.Input.Key key)
        => $"{tip} Shortcut: {Services.KeyboardShortcutService.PrettyKey(key)}";

    private void RefreshTransportKeyBindings()
    {
        var kb = SettingsManager.Instance.KeyBinds;

        _playPauseCommand ??= new FreeVideoStudio.App.ViewModels.RelayCommand(() => TryExecutePlayPause());
        _markStartCommand ??= new FreeVideoStudio.App.ViewModels.RelayCommand(ExecuteMarkStart);
        _markEndCommand ??= new FreeVideoStudio.App.ViewModels.RelayCommand(ExecuteMarkEnd);

        void Attach(string name, Avalonia.Input.Key key, System.Windows.Input.ICommand command)
        {
            var btn = this.FindControl<Button>(name);
            if (btn == null) return;
            btn.Command = command;
            if (TransportTips.TryGetValue(name, out var tip)) ToolTip.SetTip(btn, WithShortcut(tip, key));
            btn.KeyBindings.Clear();
            btn.KeyBindings.Add(new Avalonia.Input.KeyBinding
            {
                Gesture = new Avalonia.Input.KeyGesture(key),
                Command = command
            });
        }

        Attach("PlayPauseButton", kb.PlayPause, _playPauseCommand);
        Attach("MarkStartButton", kb.MarkStart, _markStartCommand);
        Attach("MarkEndButton", kb.MarkEnd, _markEndCommand);
    }

    internal void ExecuteMarkStartForTesting() => ExecuteMarkStart();
    internal void ExecuteMarkEndForTesting() => ExecuteMarkEnd();
    internal void TogglePlayPauseTransportForTesting() => TogglePlayPauseTransport();
    internal void PlaybackTimerTickForTesting() => PlaybackTimerTickCore();
    internal bool UserExplicitMarkEndForTesting => _userExplicitMarkEnd;
    internal void SetUserExplicitMarkEndForTesting(bool value) => _userExplicitMarkEnd = value;
    internal bool IsMarkerGestureActiveForTesting => IsMarkerGestureActive;
    internal void SetDraggingStartMarkerForTesting(bool value) => _draggingStartMarker = value;
    internal void SetDraggingEndMarkerForTesting(bool value) => _draggingEndMarker = value;
    internal double TrimStartMsForTesting => _trimStartMs;
    internal double TrimEndMsForTesting => _trimEndMs;
    internal bool TrimStartSetForTesting => _trimStartSet;
    internal bool TrimEndSetForTesting => _trimEndSet;
    internal Slider? TimelineSliderCtlForTesting => TimelineSliderCtl;
    internal void SetActiveVideoHostForTesting(MpvVideoView host) => _videoHost = host;
    internal void SimulateStartMarkerCaptureLostForTesting(double canvasWidth, double duration)
    {
        if (_draggingStartMarker)
        {
            _draggingStartMarker = false;
            SetTrimStart(_trimStartMs);
            _trimStartSet = true;
            UpdateDraggingVisuals(canvasWidth, duration);
        }
    }
    internal void SimulateEndMarkerCaptureLostForTesting(double canvasWidth, double duration)
    {
        if (_draggingEndMarker)
        {
            _draggingEndMarker = false;
            _trimEndSet = true;
            _userExplicitMarkEnd = true;
            RebaseMemesAfterTrimChange();
            UpdateDraggingVisuals(canvasWidth, duration);
        }
    }
    internal void SetTrimPointsForTesting(double startMs, double endMs)
    {
        _trimStartMs = startMs;
        _trimStartSet = true;
        _trimEndMs = endMs;
        _trimEndSet = true;
    }
}
