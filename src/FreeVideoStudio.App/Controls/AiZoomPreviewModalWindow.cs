using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App.Controls;

public enum AiZoomPreviewAction
{
    Discard,
    Keep,
    FixTracking
}

public sealed class AiZoomPreviewModalWindow : Window
{
    public const string ReviewTransportTag = "AIREVIEWPLAYER_01";

    public const string EscGuardTag = "AIREVIEWESC_01";

    public const string BoundsKey = "AiZoomPreviewBounds";

    internal const double SeekStepSec = AiZoomReviewPanel.SeekStepSec;

    private readonly AiZoomReviewPanel _panel;
    private bool _chosen;
    private bool _asking;

    public AiZoomPreviewAction Action { get; private set; } = AiZoomPreviewAction.Discard;
    public bool Result => Action == AiZoomPreviewAction.Keep;
    public double CurrentPlaybackTimeSec => _panel.CurrentPlaybackTimeSec;


    internal bool IsPlayingState => _panel.IsPlayingState;

    internal AiZoomReviewPanel Panel => _panel;

    public AiZoomPreviewModalWindow(Action onReplay, string? usageSummary = null, int blockCount = 1)
        : this(onReplay, usageSummary, blockCount, null, 0, 0, null)
    {
    }

    public AiZoomPreviewModalWindow(
        Action? onReplay,
        string? usageSummary,
        int blockCount,
        string? videoPath,
        double startSec,
        double durationSec,
        Func<double, string>? cropAtTime,
        bool? softZoom = null)
    {
        Title = "AI Zoom · Check the results";
        Width = 1100;
        Height = 760;
        MinWidth = 640;
        MinHeight = 520;
        SizeToContent = SizeToContent.Manual;
        CanResize = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeResources.Brush(this, "AppSurfaceBrush", Brushes.Black);
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = DialogChrome.TitleBarHeight;

        var root = new Grid { Margin = new Thickness(20, 10, 20, 14), RowDefinitions = new RowDefinitions("Auto,*") };
        var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Center };
        headerRow.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = ThemeResources.Brush(this, "AppSuccessBrush", Brushes.ForestGreen), VerticalAlignment = VerticalAlignment.Center });
        headerRow.Children.Add(new TextBlock
        {
            Text = blockCount > 1 ? $"{AiZoomReviewPanel.ReviewHeadline} ({blockCount} blocks)" : AiZoomReviewPanel.ReviewHeadline,
            FontWeight = FontWeight.Bold,
            [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize13"),
            Foreground = ThemeResources.Brush(this, "AppAccentBrush", Brushes.Cyan),
            VerticalAlignment = VerticalAlignment.Center,
        });
        root.Children.Add(headerRow);

        _panel = new AiZoomReviewPanel(onReplay, usageSummary, videoPath, startSec, durationSec, cropAtTime, softZoom);
        _panel.ActionChosen += a =>
        {
            Action = a;
            _chosen = true;
            Close();
        };
        Grid.SetRow(_panel, 1);
        root.Children.Add(_panel);

        Content = DialogChrome.Wrap(this, "AI Zoom · Check the results", root);
        DialogFit.Apply(this, scroll: false);

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
                return;
            }
            if (e.Source is TextBox) return;
            if (_panel.HandleKey(e)) e.Handled = true;
        };
        Closing += (_, e) =>
        {
            if (_chosen) return;
            e.Cancel = true;
            if (!_asking) ConfirmDiscardAsync().Forget();
        };
        Closed += async (_, _) => await _panel.StopAsync();
    }

    private async Task ConfirmDiscardAsync()
    {
        _asking = true;
        try
        {
            bool discard = await ConfirmDialogWindow.AskAsync(this,
                "Throw this AI zoom away? Your block stays as it was.",
                "Discard AI zoom?", AiZoomReviewPanel.DiscardText, "Keep reviewing", destructive: true);
            if (!discard) return;
            Action = AiZoomPreviewAction.Discard;
            _chosen = true;
            Close();
        }
        finally
        {
            _asking = false;
        }
    }

    public void CloseWithoutAsking()
    {
        _chosen = true;
        Close();
    }

    internal static string FormatClock(double sec) => AiZoomReviewPanel.FormatClock(sec);

    internal static (double W, double H) FitSixteenNine(double availW, double availH) => AiZoomReviewPanel.FitSixteenNine(availW, availH);

    public async Task ShowOverAsync(Window owner)
    {
        OwnerSizedDialog.Prepare(this, owner, BoundsKey);
        await ShowDialog(owner);
    }

    public void SetPlaybackEnded() => _panel.SetPlaybackEnded();

    public void TogglePlaybackState(bool isPlaying) => _panel.TogglePlaybackState(isPlaying);
}
