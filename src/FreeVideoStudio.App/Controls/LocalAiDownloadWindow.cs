using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.LocalAi;

namespace FreeVideoStudio.App.Controls;

public sealed class LocalAiDownloadWindow : Window
{
    internal const string FixTag = "LOCALAIASK_01";

    private readonly TextBlock _status;
    private readonly ProgressBar _bar;
    private readonly Button _download;
    private readonly Button _cancel;
    private CancellationTokenSource? _cts;

    public bool Installed { get; private set; }

    internal static string Question(bool damaged, string size)
    {
        string amount = size.Length > 0 ? $" ({size})" : string.Empty;
        return damaged
            ? $"The free PC AI on this computer is damaged. Download it again{amount}?"
            : $"Following the target on your PC needs the free PC AI. Download it once{amount}?";
    }

    public LocalAiDownloadWindow()
    {
        Title = "Free PC AI";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeResources.Brush(this, "AppSurfaceBrush", Brushes.Black);
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = DialogChrome.TitleBarHeight;

        bool damaged = LocalAiPackService.Status().State == LocalAiPackState.Damaged;
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        root.Children.Add(new TextBlock
        {
            Text = Question(damaged, AiSetup.PackSizeText()),
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemeResources.Brush(this, "AppTextPrimaryBrush", Brushes.White),
        });
        root.Children.Add(new TextBlock
        {
            Text = "It runs on your graphics card, is free, and your video never leaves this PC. You can remove it any time in Settings › AI.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeResources.Brush(this, "AppTextSecondaryBrush", Brushes.Gray),
        });
        _status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeResources.Brush(this, "AppTextSecondaryBrush", Brushes.Gray),
        };
        _bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 6, IsVisible = false };
        root.Children.Add(_status);
        root.Children.Add(_bar);

        _cancel = new Button { Content = "Not now", Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        _cancel.Classes.Add("Secondary");
        _download = new Button { Content = "Download", IsDefault = true, MinWidth = 120 };
        _download.Classes.Add("Primary");
        _cancel.Click += (_, _) =>
        {
            if (_cts != null) { _cts.Cancel(); return; }
            Close();
        };
        _download.Click += async (_, _) => await DownloadAsync();
        Closed += (_, _) => _cts?.Cancel();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_cancel);
        buttons.Children.Add(_download);
        root.Children.Add(buttons);

        Content = DialogChrome.Wrap(this, "Free PC AI", root);
        DialogFit.Apply(this);
    }

    private void Say(string text, string brushKey = "AppTextSecondaryBrush")
    {
        _status.Text = text;
        _status.Foreground = ThemeResources.Brush(this, brushKey, Brushes.Gray);
    }

    private async Task DownloadAsync()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        _download.IsEnabled = false;
        _cancel.Content = "Stop download";
        _bar.Value = 0;
        _bar.IsVisible = true;
        Say("Downloading the PC AI…");
        try
        {
            var status = await LocalAiPackService.InstallAsync(p => Dispatcher.UIThread.Post(() =>
            {
                if (p.Total > 0) _bar.Value = p.Done * 100.0 / p.Total;
                Say(p.Problem ?? (p.Total > 0
                    ? $"Downloading the PC AI… {(int)Math.Round(p.Done * 100.0 / p.Total)}%"
                    : $"Downloading {p.FileIndex} of {p.FileCount}…"));
            }), _cts.Token);
            if (status.IsReady)
            {
                Installed = true;
                RuntimeLog.Info("LocalAi", $"{FixTag}: the PC AI was downloaded when Smart Zoom asked for it.");
                Close();
                return;
            }
            Say("The download did not finish: " + status.Message + " Press Download to try again.", "AppDangerBrush");
        }
        catch (OperationCanceledException)
        {
            Say("Download stopped. Press Download to continue where it stopped.", "AppWarningBrush");
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.Net.Http.HttpRequestException or UnauthorizedAccessException)
        {
            RuntimeLog.Fail("LocalAi", "PC AI download failed: " + ex.Message);
            Say("The download failed. " + UserFacingError.Describe(ex) + " Press Download to try again.", "AppDangerBrush");
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _bar.IsVisible = false;
            _download.IsEnabled = true;
            _cancel.Content = "Not now";
        }
    }

    public static async Task<bool> EnsurePackAsync(Window owner)
    {
        if (AiSetup.PcTrackingReady) return true;
        if (!AiSetup.HasSuitableGpu)
        {
            await ErrorReporter.ShowAsync(owner, "Free PC AI", LocalAiGpu.NoGpuReason + " Pick Cloud AI Tracker instead.");
            return false;
        }
        if (!LocalAiPackManifest.IsPublished)
        {
            await ErrorReporter.ShowAsync(owner, "Free PC AI", "The free PC AI is not available for download yet. Pick Cloud AI Tracker instead.");
            return false;
        }
        var dlg = new LocalAiDownloadWindow();
        await dlg.ShowDialog(owner);
        return dlg.Installed && AiSetup.PcTrackingReady;
    }
}
