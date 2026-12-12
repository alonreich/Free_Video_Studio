using Avalonia.Controls;

namespace FreeVideoStudio.App;

public partial class MainWindow
{
    internal const string EditDirectTag = "EDITDIRECT_01";

    private void InstallQuickRemoveMenus()
    {
        AttachRemoveMenu(GranularButtonCtl, "Remove speed changes", () => _isGranularSpeedActive, RemoveSpeedChanges);
        AttachRemoveMenu(VoiceOverButtonCtl, "Remove voice over", () => _voiceOverResult != null, RemoveVoiceOver);
        AttachRemoveMenu(AddMusicButtonCtl, "Remove music", () => _isMusicActive, () => RemoveBackgroundMusic("ADD MUSIC button right-click menu"));
    }

    private static void AttachRemoveMenu(Button? button, string label, System.Func<bool> active, System.Action remove)
    {
        if (button == null) return;
        var item = new MenuItem { Header = label };
        Avalonia.Automation.AutomationProperties.SetName(item, label);
        item.Click += (_, _) => { if (active()) remove(); };
        var menu = new ContextMenu { Items = { item } };
        menu.Opening += (_, e) =>
        {
            item.IsEnabled = active();
            if (!item.IsEnabled) e.Cancel = true;
        };
        button.ContextMenu = menu;
    }

    private void RemoveSpeedChanges()
    {
        _speedSegments.Clear();
        _freezeTimeMs = -1;
        SetGranularButtonActive(false);
        ForcePreviewSpeed();
        InvalidateVoiceOverRecordingForTimingChange();
        UpdateEstimatedQuality();
        ShowTacticalFeedback("Speed changes removed. Ctrl+Z brings them back.", Controls.NoticeKind.Success);
        UpdateTimelineMarkers();
        SaveRecoveryState(label: "remove speed segments");
        RuntimeLog.Info("UI", $"{EditDirectTag}: speed changes removed from the button's right-click menu.");
    }

    private void RemoveVoiceOver()
    {
        ApplyVoiceOverState(null);
        ShowTacticalFeedback("Voice over removed. Ctrl+Z brings it back.", Controls.NoticeKind.Success);
        RuntimeLog.Info("UI", $"{EditDirectTag}: voice over removed from the button's right-click menu.");
    }
}
