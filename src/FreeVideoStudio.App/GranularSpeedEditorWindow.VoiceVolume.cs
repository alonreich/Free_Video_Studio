using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App;

public partial class GranularSpeedEditorWindow
{
    private StackPanel? _voiceVolumePanel;
    private Slider? _voiceVolumeSlider;
    private TextBlock? _voiceVolumeText;
    private bool _syncingVoiceVolume;
    internal const string VoiceVolumeUndoKey = "ai-voice-volume";

    private CaptionTrack? SpeakingTrack => _isAiCommentaryPreviewing ? _aiCommentaryCandidateTrack : _edit.CaptionTrack;

    internal static int VoiceVolumePercent(double volume) => (int)Math.Round(VoiceOverLevel.Clamp(volume) * 100.0);

    private void OnAiVoiceVolumeLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not StackPanel panel || _voiceVolumePanel != null) return;
        _voiceVolumePanel = panel;
        foreach (var child in panel.Children)
        {
            if (child is Slider s) _voiceVolumeSlider = s;
            else if (child is TextBlock t && t.Name == "AiVoiceVolumeText") _voiceVolumeText = t;
        }
        if (_voiceVolumeSlider != null)
            _voiceVolumeSlider.PropertyChanged += (_, args) =>
            {
                if (args.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty) OnVoiceVolumeChanged(_voiceVolumeSlider.Value);
            };
        RefreshVoiceVolumeControl();
    }

    private void RefreshVoiceVolumeControl()
    {
        if (_voiceVolumePanel == null) return;
        var track = SpeakingTrack;
        bool show = track is { Speaks: true, Lines.Count: > 0 };
        if (_voiceVolumePanel.IsVisible != show) _voiceVolumePanel.IsVisible = show;
        if (!show || _voiceVolumeSlider == null) return;
        int percent = VoiceVolumePercent(track!.VoiceVolume);
        if (Math.Abs(_voiceVolumeSlider.Value - percent) < 0.5) return;
        _syncingVoiceVolume = true;
        try { _voiceVolumeSlider.Value = percent; }
        finally { _syncingVoiceVolume = false; }
        if (_voiceVolumeText != null) _voiceVolumeText.Text = $"{percent}%";
    }

    private void OnVoiceVolumeChanged(double percent)
    {
        int p = (int)Math.Round(Math.Clamp(percent, 0, VoiceOverLevel.MaxGain * 100));
        if (_voiceVolumeText != null) _voiceVolumeText.Text = $"{p}%";
        if (_syncingVoiceVolume) return;
        double volume = p / 100.0;
        if (_isAiCommentaryPreviewing && _aiCommentaryCandidateTrack is { } candidate)
        {
            _aiCommentaryCandidateTrack = candidate with { VoiceVolume = volume };
            _captionReview?.SetVolumeFromHost(volume);
        }
        else if (_edit.CaptionTrack is { } track && Math.Abs(track.VoiceVolume - volume) > 0.001)
        {
            PushUndo("AI voice volume", VoiceVolumeUndoKey);
            _edit.CaptionTrack = track with { VoiceVolume = volume };
            ScheduleGranularRecoverySave();
        }
        RuntimeLog.Info("LocalVoice", $"{CaptionTrack.VoiceVolumeTag}: AI Voice volume set to {p}% (preview and export).");
        WantNarrationPreview();
    }
}
