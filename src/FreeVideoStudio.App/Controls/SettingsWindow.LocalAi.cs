using System;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Threading;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.LocalAi;

namespace FreeVideoStudio.App.Controls;

public partial class SettingsWindow
{
    internal const string CardTag = "LOCALAI_01";

    private CancellationTokenSource? _localAiCts;
    private Action? _showLocalAiCard;
    private Action? _showAiModeRow;

    internal static string LocalAiStatusLine(LocalAiPackStatus s, AiMode mode, string size, LocalDetectorStatus? detector = null)
    {
        string detSuffix = detector?.State switch
        {
            LocalDetectorState.Installed => " Object detector: installed.",
            LocalDetectorState.Absent => " Object detector (yolov8n.onnx): not included (suggestions use motion & contrast).",
            LocalDetectorState.Damaged => $" Object detector ({LocalAiPackManifest.DetectorFile}) is damaged.",
            _ => "",
        };
        return s.State switch
        {
            LocalAiPackState.Ready => "Installed. AI ZOOM follows targets on your graphics card, free, and the video never leaves this PC." + detSuffix,
            LocalAiPackState.Damaged => s.Message + " Press Reinstall." + detSuffix,
            LocalAiPackState.NotPublished => "The free PC AI is not available for download yet.",
            _ => "Not installed. Press Download to follow targets free on your graphics card" + (size.Length > 0 ? $" ({size}, one time)." : "."),
        };
    }

    internal static string LocalAiRemoveQuestion(AiMode saved, bool hasKey) => saved switch
    {
        AiMode.LocalOnly or AiMode.Hybrid => "Remove the free PC AI from this computer?\n\nAI Zoom will ask to download it again the next time it needs it.",
        _ => "Remove the free PC AI from this computer? You can download it again later.",
    };

    private void BuildLocalAiUi(INameScope scope)
    {
        var expander = scope.Find("LocalAiExpander") as Control;
        var status = scope.Find("LocalAiStatusText") as TextBlock;
        var bar = scope.Find("LocalAiProgress") as ProgressBar;
        var install = scope.Find("LocalAiInstallBtn") as Button;
        var cancel = scope.Find("LocalAiCancelBtn") as Button;
        var remove = scope.Find("LocalAiRemoveBtn") as Button;
        if (status == null || install == null || remove == null) return;

        void Show()
        {
            var s = LocalAiPackService.Status();
            var det = LocalAiPack.CheckDetector(s.Folder, LocalAiPackManifest.IsPublished ? LocalAiPackManifest.Files : System.Array.Empty<LocalAiPackFile>(), s);
            bool busy = _localAiCts != null;
            if (expander != null)
                expander.IsVisible = AiSetup.HasSuitableGpu;
            SetStatusText(status, LocalAiStatusLine(s, AiSetup.Current(), AiSetup.PackSizeText(), det), s.State switch
            {
                LocalAiPackState.Damaged => StatusTone.Warning,
                LocalAiPackState.Ready => StatusTone.Success,
                _ => det.State == LocalDetectorState.Damaged ? StatusTone.Warning : StatusTone.Muted,
            });
            install.Content = s.State == LocalAiPackState.Damaged ? "Reinstall" : "Download";
            install.IsVisible = s.State is LocalAiPackState.Damaged or LocalAiPackState.NotInstalled;
            install.IsEnabled = !busy && LocalAiPackManifest.IsPublished;
            remove.IsVisible = s.State is LocalAiPackState.Ready or LocalAiPackState.Damaged;
            remove.IsEnabled = !busy;
            if (cancel != null) cancel.IsVisible = busy;
            if (bar != null) bar.IsVisible = busy;
        }
        _showLocalAiCard = Show;

        install.Click += async (_, _) =>
        {
            if (_localAiCts != null) return;
            _localAiCts = new CancellationTokenSource();
            Show();
            try
            {
                await LocalAiPackService.InstallAsync(p => Dispatcher.UIThread.Post(() =>
                {
                    if (bar != null && p.Total > 0) bar.Value = p.Done * 100.0 / p.Total;
                    SetStatusText(status, p.Problem ?? (p.Total > 0
                        ? $"Downloading… {(int)Math.Round(p.Done * 100.0 / p.Total)}%"
                        : $"Downloading {p.FileIndex} of {p.FileCount}…"), StatusTone.Muted);
                }), _localAiCts.Token);
                _localAiCts.Dispose();
                _localAiCts = null;
                Vm.MarkSavedInstantly();
                Show();
            }
            catch (OperationCanceledException)
            {
                _localAiCts?.Dispose();
                _localAiCts = null;
                Show();
                SetStatusText(status, "Download stopped. What was downloaded is kept, so Download continues from there.", StatusTone.Muted);
            }
            catch (Exception ex) when (ex is System.IO.IOException or System.Net.Http.HttpRequestException or UnauthorizedAccessException)
            {
                RuntimeLog.Fail("LocalAi", "Install failed: " + ex.Message);
                _localAiCts?.Dispose();
                _localAiCts = null;
                Show();
                SetStatusText(status, "The download failed. " + FreeVideoStudio.App.Infrastructure.UserFacingError.Describe(ex) + " What was downloaded is kept.", StatusTone.Danger);
            }
        };
        if (cancel != null) cancel.Click += (_, _) => _localAiCts?.Cancel();
        remove.Click += async (_, _) =>
        {
            var settings = Vm.Services.Store.Current;
            if (!await ConfirmDialogWindow.AskAsync(this,
                    LocalAiRemoveQuestion(settings.AiMode, AiSetup.HasStoredKey(settings)) + "\n\nThis happens right away, even if you press CANCEL afterwards.",
                    "Remove PC AI", "Remove", "Keep", destructive: true)) return;
            bool gone = await LocalAiPackService.RemoveAsync();
            if (gone)
            {
                AiSetup.ApplyPackRemoved();
                Vm.MarkSavedInstantly();
            }
            Show();
            _showAiModeRow?.Invoke();
            if (!gone) SetStatusText(status, "Some files are in use. Restart Free Video Studio and press Remove again.", StatusTone.Warning);
        };
        Closed += (_, _) => _localAiCts?.Cancel();
        Show();
        BuildLocalVoiceUi(scope);
    }

    internal static string LocalVoiceStatusLine(LocalAiPackStatus s) => s.State switch
    {
        LocalAiPackState.Ready => "Installed. Speak it in AI COMMENTARY uses it.",
        LocalAiPackState.Damaged => "Damaged. AI COMMENTARY offers to download it again when Speak it is on.",
        _ => "Not installed. AI COMMENTARY offers it when you switch Speak it on.",
    };

    private void BuildLocalVoiceUi(INameScope scope)
    {
        var expander = scope.Find("LocalVoiceExpander") as Control;
        var status = scope.Find("LocalVoiceStatusText") as TextBlock;
        var remove = scope.Find("LocalVoiceRemoveBtn") as Button;
        if (expander == null || status == null || remove == null) return;
        var paths = Vm.Services.Paths;

        void Show()
        {
            var s = LocalVoicePackService.Status(paths);
            bool present = s.State is LocalAiPackState.Ready or LocalAiPackState.Damaged;
            expander.IsVisible = present;
            SetStatusText(status, LocalVoiceStatusLine(s), s.State == LocalAiPackState.Damaged ? StatusTone.Warning : StatusTone.Success);
            remove.IsVisible = present;
        }

        remove.Click += async (_, _) =>
        {
            if (!await ConfirmDialogWindow.AskAsync(this,
                    "Remove the AI Voice from this computer? Your captions keep working. AI COMMENTARY asks to download the voice again when Speak it is on.\n\nThis happens right away, even if you press CANCEL afterwards.",
                    "Remove AI Voice", "Remove", "Keep", destructive: true)) return;
            bool gone = await LocalVoicePackService.RemoveAsync(paths);
            Show();
            if (!gone) SetStatusText(status, "Some files are in use. Restart Free Video Studio and press Remove again.", StatusTone.Warning);
        };
        Show();
    }
}
