using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App.Controls;

public partial class SettingsWindow
{
    private SettingsSection? _forcedSection;

    private static readonly string[] KeyBoxNames = { "AiNewKeyTextBox" };

    public static async Task<bool> ShowBackupAsync(Window owner, bool import, Services.SettingsWindowServices? services = null)
    {
        var win = new SettingsWindow(services ?? Services.SettingsWindowServices.CreateDefault()) { _forcedSection = SettingsSection.General };
        win.SelectTab("General");
        win.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (import) { win.ImportSettingsAsync().Forget(); return; }
            win.BackupThenCloseAsync(owner).Forget();
        }, DispatcherPriority.Background);
        return await win.ShowDialog<bool>(owner);
    }

    internal const string BackupCloseTag = "SETBACKUPCLOSE_01";

    private async Task BackupThenCloseAsync(Window owner)
    {
        string message = await BackupSettingsAsync();
        Close(false);
        if (message.Length > 0) FloatingNotice.Info(owner, message);
    }

    public static async Task<bool> ShowSectionAsync(Window owner, SettingsSection section, Services.SettingsWindowServices? services = null)
    {
        string header = section switch
        {
            SettingsSection.General => "General",
            SettingsSection.Editing => "Editing",
            SettingsSection.Files => "Files & Folders",
            SettingsSection.Sound => "Sound & Music",
            SettingsSection.Shortcuts => "Shortcuts",
            SettingsSection.Ai => "AI",
            SettingsSection.About => "About",
            _ => "General",
        };
        var settingsWin = new SettingsWindow(services ?? Services.SettingsWindowServices.CreateDefault()) { _forcedSection = section };
        settingsWin.SelectTab(header);
        return await settingsWin.ShowDialog<bool>(owner);
    }

    private void BuildWindowBehavior()
    {
        DetectEncoders();
        BuildHelp();

        if (Tabs is { } tabs)
        {
            tabs.SelectionChanged += (_, e) =>
            {
                if (!ReferenceEquals(e.Source, tabs)) return;
                UpdateRestoreTabButton();
                HideRevealedKeys();
                CancelKeyCapture();
            };
        }
        UpdateRestoreTabButton();

        Deactivated += (_, _) => { HideRevealedKeys(); CancelKeyCapture(); };

        SetFooterStatus("Tip: press F1 on any setting to read its help.");
    }

    private void UpdateRestoreTabButton()
    {
        if (this.FindNameScope()?.Find("RestoreTabBtn") is Button b) b.IsEnabled = CurrentSection != SettingsSection.About;
    }

    private void HideRevealedKeys()
    {
        var scope = this.FindNameScope();
        if (scope == null) return;
        foreach (string name in KeyBoxNames)
            if (scope.Find(name) is TextBox box && box.RevealPassword) box.RevealPassword = false;
    }

    private void DetectEncoders() => Vm.DetectEncodersAsync().Forget();

    private DispatcherTimer? _clickPreviewTimer;

    private void ScheduleClickPreview()
    {
        if (!IsVisible) return;
        _clickPreviewTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(180), DispatcherPriority.Background, (_, _) =>
        {
            _clickPreviewTimer?.Stop();
            UiSoundEffect.PlayPreview((int)Vm.UiSoundVolume, Vm.SelectedUiSoundStyle);
        });
        _clickPreviewTimer.Stop();
        _clickPreviewTimer.Start();
    }

    private Control? _waitingButton;

    private void OnKeyBindButtonClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not KeyBindRowViewModel row) return;
        if (_waitingRow != null) _waitingRow.IsWaiting = false;
        _waitingRow = row;
        _waitingButton = sender as Control;
        row.IsWaiting = true;
        Vm.KeyBindStatus = "";
        e.Handled = true;
    }

    internal void CancelKeyCapture()
    {
        if (_waitingRow == null) return;
        _waitingRow.IsWaiting = false;
        _waitingRow = null;
        _waitingButton = null;
    }

    private void OnCapturePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_waitingRow == null) return;
        for (var v = e.Source as Avalonia.Visual; v != null; v = Avalonia.VisualTree.VisualExtensions.GetVisualParent(v))
            if (ReferenceEquals(v, _waitingButton)) return;
        CancelKeyCapture();
    }

    private void OnCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        var row = _waitingRow;
        if (row == null) return;
        e.Handled = true;
        if (KeyBindRowViewModel.IsModifierOnly(e.Key)) return;
        CancelKeyCapture();
        if (e.Key == Key.Escape || e.Key == Key.Tab) { Vm.KeyBindStatus = ""; return; }
        Vm.KeyBindStatus = Vm.TryAssignKey(row, e.Key, e.KeyModifiers) ?? "";
    }

    internal const string ExpanderStateKey = "SettingsExpanders";

    private static readonly string[] RememberedExpanders = { "GeneralAdvancedExpander", "AiAdvancedExpander", "LocalAiExpander" };

    private void RestoreLastTab()
    {
        try
        {
            var state = _services.State.ReadSnapshot();
            if (state.TryGetPropertyValue(LastTabStateKey, out var node) && node != null && Tabs is { } tc)
            {
                int i = node.GetValue<int>();
                if (i >= 0 && i < tc.ItemCount) tc.SelectedIndex = i;
            }
            if (state.TryGetPropertyValue(ExpanderStateKey, out var ex) && ex is JsonObject open)
            {
                foreach (string name in RememberedExpanders)
                    if (open.TryGetPropertyValue(name, out var v) && v is JsonValue jv && jv.TryGetValue(out bool isOpen)
                        && this.FindNameScope()?.Find(name) is Expander expander)
                        expander.IsExpanded = isOpen;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or System.Text.Json.JsonException) { RuntimeLog.Swallowed(ex); }
    }

    private void RememberLastTab()
    {
        try
        {
            var expanders = new JsonObject();
            foreach (string name in RememberedExpanders)
                if (this.FindNameScope()?.Find(name) is Expander expander) expanders[name] = expander.IsExpanded;
            var update = new JsonObject { [ExpanderStateKey] = expanders };
            if (Tabs is { } tc && tc.SelectedIndex >= 0 && _forcedSection != CurrentSection) update[LastTabStateKey] = tc.SelectedIndex;
            _services.State.Enqueue(update);
        }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); }
    }
}
