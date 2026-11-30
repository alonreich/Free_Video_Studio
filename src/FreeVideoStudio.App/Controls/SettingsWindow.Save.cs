using System;
using Avalonia.Controls;
using FreeVideoStudio.App.Infrastructure;

namespace FreeVideoStudio.App.Controls;

public partial class SettingsWindow : Window
{
    internal void SaveAndClose()
    {
        bool maskChanged = !string.Equals(Vm.P.ActiveMaskOverlay, _openMaskOverlay, StringComparison.Ordinal);
        if (maskChanged && MaskOverlayManager.WriteProfileLayout(Vm.P.ActiveMaskOverlay) is { } maskProblem)
        {
            SetFooterStatus("⚠ Nothing was saved. " + maskProblem + " Pick another mask profile on the Editing tab, or press SAVE again.", isError: true);
            return;
        }

        if (!Vm.Commit())
        {
            if (maskChanged) MaskOverlayManager.WriteProfileLayout(_openMaskOverlay);
            SetFooterStatus("⚠ Your settings could not be saved. Another Free Video Studio window may be saving at the same moment, " +
                            "or the settings file is read-only. Wait a second and press SAVE again.", isError: true);
            return;
        }

        ThemeManager.ApplyTheme(Vm.P.ThemeMode);
        ThemeManager.ApplyFontScale(Vm.P.FontScale);

        if (Vm.P.VideoEncoderOverride != _openEncoder)
            RuntimeLog.Info("Settings", $"Video encoder override changed: {_openEncoder} -> {Vm.P.VideoEncoderOverride}");

        if (!string.Equals(Vm.MemeDirectoryPath, _openMemeFolder, StringComparison.OrdinalIgnoreCase))
        {
            RuntimeLog.Info("Memes", "Meme directory changed in Settings.");
            MemeDirectory.NotifyChanged();
        }

        _isSafeToClose = true;
        Close(true);
    }
}
