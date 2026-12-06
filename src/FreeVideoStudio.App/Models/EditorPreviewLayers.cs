namespace FreeVideoStudio.App.Models;

public sealed record EditorPreviewLayers(
    MusicWizardResult? Music,
    VoiceOverWindow.VoiceOverResult? VoiceOver,
    bool ShowTeammates = false,
    bool ShowSpectating = true)
{
    public static readonly EditorPreviewLayers None = new(null, null);

    public System.Collections.Generic.IReadOnlyCollection<string>? HiddenHudKeys { get; init; }

    public FreeVideoStudio.Core.Media.HudVisibility HudVisibility => HiddenHudKeys != null
        ? new FreeVideoStudio.Core.Media.HudVisibility(HiddenHudKeys)
        : FreeVideoStudio.Core.Media.HudVisibility.FromLegacy(ShowTeammates, ShowSpectating);

    public bool HasMusic => Music != null && !string.IsNullOrEmpty(Music.MusicFilePath);

    public double GameBalance => HasMusic && double.IsFinite(Music!.VideoVolume) ? System.Math.Clamp(Music.VideoVolume, 0.0, 1.0) : 1.0;

    public bool HasVoiceOver => VoiceOver != null &&
        ((VoiceOver.VoiceOverTakes?.Count ?? 0) > 0 || !string.IsNullOrWhiteSpace(VoiceOver.VoiceOverWavPath));
}
