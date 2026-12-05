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
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.LocalAi.Voice;

namespace FreeVideoStudio.App.Controls;

public sealed class LocalVoiceDownloadWindow : Window
{
    internal const string FixTag = "VOICEASK_01";

    private readonly ApplicationPaths _paths;
    private readonly TextBlock _status;
    private readonly ProgressBar _bar;
    private readonly Button _download;
    private readonly Button _cancel;
    private CancellationTokenSource? _cts;

    public bool Installed { get; private set; }

    internal static string SizeText(long bytes)
        => bytes <= 0 ? string.Empty : $"about {(bytes / 1048576.0).ToString("0", System.Globalization.CultureInfo.InvariantCulture)} MB";

    internal static string Question(bool damaged, string size)
    {
        string amount = size.Length > 0 ? $" ({size})" : string.Empty;
        return damaged
            ? $"The AI Voice on this computer is damaged. Download it again{amount}?"
            : $"Speaking the captions needs the free AI Voice. Download it once{amount}?";
    }

    public LocalVoiceDownloadWindow(ApplicationPaths paths)
    {
        _paths = paths;
        Title = "AI Voice";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeResources.Brush(this, "AppSurfaceBrush", Brushes.Black);
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = DialogChrome.TitleBarHeight;

        bool damaged = LocalVoicePackService.Status(paths).State == LocalAiPackState.Damaged;
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        root.Children.Add(new TextBlock
        {
            Text = Question(damaged, SizeText(LocalVoicePackService.DownloadBytes())),
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemeResources.Brush(this, "AppTextPrimaryBrush", Brushes.White),
        });
        root.Children.Add(new TextBlock
        {
            Text = "It speaks on your graphics card, is free, and your captions never leave this PC for the voice. Your captions still look the same.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeResources.Brush(this, "AppTextSecondaryBrush", Brushes.Gray),
        });
        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeResources.Brush(this, "AppTextSecondaryBrush", Brushes.Gray) };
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

        Content = DialogChrome.Wrap(this, "AI Voice", root);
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
        Say("Downloading the AI Voice…");
        try
        {
            var status = await LocalVoicePackService.InstallAsync(_paths, p => Dispatcher.UIThread.Post(() =>
            {
                if (p.Total > 0) _bar.Value = p.Done * 100.0 / p.Total;
                Say(p.Problem ?? (p.Total > 0
                    ? $"Downloading the AI Voice… {(int)Math.Round(p.Done * 100.0 / p.Total)}%"
                    : $"Downloading {p.FileIndex} of {p.FileCount}…"));
            }), _cts.Token);
            if (status.IsReady)
            {
                Installed = true;
                RuntimeLog.Info("LocalVoice", $"{FixTag}: the AI Voice was downloaded when Speak it was switched on.");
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
            RuntimeLog.Fail("LocalVoice", "AI Voice download failed: " + ex.Message);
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

    public static async Task<bool> EnsurePackAsync(Window owner, ApplicationPaths paths)
    {
        if (NarrationService.Ready(paths)) return true;
        if (!LocalAiGpu.Current.IsSuitable)
        {
            await ErrorReporter.ShowAsync(owner, "AI Voice", "This PC has no dedicated graphics card with 4 GB of video memory, so the AI Voice cannot run here. Your captions still work without it.");
            return false;
        }
        if (!LocalVoicePackManifest.IsPublished)
        {
            await ErrorReporter.ShowAsync(owner, "AI Voice", "The AI Voice is not available for download yet. Your captions still work without it.");
            return false;
        }
        var dlg = new LocalVoiceDownloadWindow(paths);
        await dlg.ShowDialog(owner);
        return dlg.Installed && NarrationService.Ready(paths);
    }
}
