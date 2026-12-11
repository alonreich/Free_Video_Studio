using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App.Controls;

public sealed record AiCommentaryDialogResult(
    CaptionTone Tone,
    CaptionStyle Style,
    CaptionPosition Position,
    string Language,
    CommentaryProfile Profile,
    string? CustomNotes,
    bool EntireTimeline,
    CommentaryPersonality? Personality = null,
    CommentaryPreset Preset = CommentaryPreset.HypeStreamer,
    CaptionLook Look = CaptionLook.Outline,
    CaptionSize Size = CaptionSize.Medium,
    CaptionVoice Voice = CaptionVoice.Off,
    CaptionVoice SpeakChoice = CaptionVoice.Off)
{
    public CommentaryPersonality EffectivePersonality =>
        (Personality ?? CommentaryPersonality.FromPreset(CommentaryPersonality.PresetForTone(Tone))).Normalized();
}

public partial class AiCommentaryDialogWindow : Window
{
    public AiCommentaryDialogResult? Result { get; private set; }

    private Core.Infrastructure.ApplicationPaths? _paths;
    private NAudio.Wave.WaveOut? _samplePlayer;
    private Core.Media.WavAudioReader? _sampleReader;
    private bool _busy;

    public AiCommentaryDialogWindow()
    {
        InitializeComponent();
        DialogFit.Apply(this, drag: true);
    }

    private void Attach(AiCommentaryOptionsViewModel vm, Core.Infrastructure.ApplicationPaths? paths)
    {
        _paths = paths;
        DataContext = vm;
        Closed += (_, _) => StopSample();
        vm.PlaySampleRequested += voice => PlaySampleAsync(vm, voice).Forget();
        vm.CancelRequested += () =>
        {
            Result = null;
            Close();
        };
        vm.GenerateRequested += () => GenerateAsync(vm).Forget();
        if (this.FindControl<AiChooserButton>("CommentaryAiChooserBtn") is { } chooser)
            chooser.AiChanged += () => vm.ProviderCapabilityNote = AiVisionProviders.DescribeCommentaryCapability(
                AiProviderSwitch.Store.Current.GetUsageConfig(AiUsage.Commentary).Vendor);
    }

    private async Task GenerateAsync(AiCommentaryOptionsViewModel vm)
    {
        if (_busy) return;
        if (vm.Voice != CaptionVoice.Off && _paths != null && !NarrationService.Ready(_paths))
        {
            _busy = true;
            try
            {
                if (!await LocalVoiceDownloadWindow.EnsurePackAsync(this, _paths))
                {
                    vm.Speak = false;
                    RuntimeLog.Info("LocalVoice", $"{AiCommentaryOptionsViewModel.SpeakTag}: the AI Voice was not downloaded; Speak it switched off, captions only.");
                    return;
                }
            }
            finally
            {
                _busy = false;
            }
        }
        StopSample();
        Result = vm.ToResult();
        Close();
    }

    private async Task PlaySampleAsync(AiCommentaryOptionsViewModel vm, CaptionVoice voice)
    {
        if (_busy || _paths == null) return;
        var status = this.FindControl<TextBlock>("VoiceSampleStatus");
        _busy = true;
        try
        {
            StopSample();
            if (!NarrationService.Ready(_paths) && !await LocalVoiceDownloadWindow.EnsurePackAsync(this, _paths)) return;
            if (status != null) status.Text = "Getting the voice ready…";
            var narrator = voice == CaptionVoice.Male ? Core.LocalAi.Voice.NarratorVoice.Male : Core.LocalAi.Voice.NarratorVoice.Female;
            string wav = await NarrationService.SampleAsync(_paths, narrator, System.Threading.CancellationToken.None);
            _sampleReader = new Core.Media.WavAudioReader(wav);
            _samplePlayer = new NAudio.Wave.WaveOut();
            _samplePlayer.Init(_sampleReader);
            _samplePlayer.Play();
            if (voice == CaptionVoice.Male) vm.IsMaleVoice = true; else vm.IsFemaleVoice = true;
            if (status != null) status.Text = string.Empty;
        }
        catch (Exception ex) when (ex is Core.LocalAi.OrtException or System.IO.IOException or UnauthorizedAccessException or NAudio.MmException or Core.LocalAi.Voice.VoiceLineException)
        {
            RuntimeLog.Warn("LocalVoice", $"{AiCommentaryOptionsViewModel.SpeakTag}: the voice sample could not play ({ex.Message}).");
            if (status != null) status.Text = "The sample could not play.";
        }
        finally
        {
            _busy = false;
        }
    }

    private void StopSample()
    {
        Infrastructure.PreviewAudioSync.DisposeOffUiThread(_samplePlayer, _sampleReader);
        _samplePlayer = null;
        _sampleReader = null;
    }

    public static async Task<AiCommentaryDialogResult?> ShowDialogAsync(
        Window owner,
        bool hasSelectedSegment,
        CaptionTone initialTone = CaptionTone.Hype,
        CommentaryProfile initialProfile = CommentaryProfiles.Fallback,
        Core.Infrastructure.ApplicationPaths? voicePaths = null)
    {
        var dlg = new AiCommentaryDialogWindow();
        bool voiceOffered = voicePaths != null && NarrationService.Offered(voicePaths);
        dlg.Attach(AiCommentaryOptionsViewModel.FromSettings(
            Infrastructure.SettingsManager.Instance, hasSelectedSegment, initialTone, initialProfile, voiceOffered), voicePaths);
        await dlg.ShowDialog(owner);
        return dlg.Result;
    }

    public static void Remember(AiCommentaryDialogResult r) => AiCommentaryOptionsViewModel.Remember(r);
}
