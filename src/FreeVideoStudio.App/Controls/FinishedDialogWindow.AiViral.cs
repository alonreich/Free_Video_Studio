using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App.Controls;

public partial class FinishedDialogWindow
{
    private ViralPostViewModel? _viral;
    private bool _viralActivatedForSocial;
    private string? _viralContinueSite;

    internal const string ViralContinueTag = "VIRALCONTINUE_01";

    private T? FindViral<T>(string name) where T : class => this.FindNameScope()?.Find(name) as T;

    private bool TryActivateViralPostForSocial(string platformName)
    {
        if (_viralActivatedForSocial || string.IsNullOrWhiteSpace(_outputPath)) return false;
        if (!Infrastructure.SettingsManager.Instance.AiViralPostHelperEnabled || Infrastructure.SettingsManager.Instance.AiMode == AiMode.LocalOnly)
            return false;
        _viralActivatedForSocial = true;
        RuntimeLog.Info("ViralPost", $"User clicked {platformName} — activating Viral Post Helper before opening {platformName}.");
        StartViralPostGeneration(_outputPath, platformName);
        bool shown = FindViral<Border>("ViralPostCard")?.IsVisible == true;
        if (shown) OfferContinue(platformName);
        return shown;
    }

    internal void OfferContinue(string platformName)
    {
        _viralContinueSite = platformName;
        string upper = platformName.ToUpperInvariant();
        if (FindViral<Button>("ViralContinueBtn") is { } go)
        {
            go.Content = $"CONTINUE TO {upper} ➜";
            ToolTip.SetTip(go, $"Open {platformName}'s upload page and show your video in its folder. You don't have to wait for the AI.");
        }
        if (FindViral<TextBlock>("ViralContinueHint") is { } hint)
            hint.Text = $"Copy what you like, then press CONTINUE TO {upper}. You can go on at any time, even while the AI is still writing.";
        if (FindViral<Grid>("ViralContinueRow") is { } row) row.IsVisible = true;
        if (FindViral<Button>("ViralTurnOffBtn") is { } off)
            ToolTip.SetTip(off, $"Turn off Viral Post Helper and go on to {platformName} (turn it back on anytime in Settings › AI).");
    }

    private void OnViralContinueClicked(object? sender, RoutedEventArgs e)
    {
        if (_viralContinueSite is not { } site) return;
        _viral?.Cancel();
        ShareTo(site);
    }

    private void OnViralTurnOffClicked(object? sender, RoutedEventArgs e)
    {
        _viral?.Cancel();
        Infrastructure.SettingsManager.UpdateOrReport(s => s.AiViralPostHelperEnabled = false, "Turning off the post helper");
        if (FindViral<Border>("ViralPostCard") is { } card) card.IsVisible = false;
        FloatingNotice.Info(this, "Viral Post Helper turned off. You can turn it back on anytime in Settings › AI.");
        if (_viralContinueSite is { } site) ShareTo(site);
    }

    private void StartViralPostGeneration(string videoPath, string? platform = null)
    {
        var card = FindViral<Border>("ViralPostCard");
        if (card == null) return;

        if (_viral == null)
        {
            _viral = new ViralPostViewModel(SettingsManagerStore.Instance);
            _viral.Changed += view => Dispatcher.UIThread.Post(() => RenderViral(view));
            Closed += (_, _) => _viral.Dispose();
        }

        if (!_viral.IsEnabled)
        {
            card.IsVisible = false;
            return;
        }

        card.IsVisible = true;
        _viral.StartAsync(videoPath, platform).Forget();
    }

    private void RenderViral(ViralPostView view)
    {
        if (view.Post != null)
        {
            if (FindViral<TextBox>("ViralTitleTextBox") is { } title) title.Text = view.Post.Title;
            if (FindViral<TextBox>("ViralDescriptionTextBox") is { } desc) desc.Text = view.Post.FormattedDescription;
            ResetCopyButtons();
        }
        if (FindViral<TextBlock>("ViralPostStatusBadge") is { } b) b.Text = view.Badge;
        if (FindViral<AiProgressPanel>("ViralProgressPanel") is { } progress)
        {
            AiProgressTracker? want = view.ShowCancel ? view.Progress : null;
            if (!ReferenceEquals(progress.Tracker, want)) progress.Track(want);
        }
        if (FindViral<TextBlock>("ViralPostMessageText") is { } m)
        {
            m.Text = view.Message ?? string.Empty;
            m.IsVisible = !string.IsNullOrWhiteSpace(view.Message);
        }
        if (FindViral<Grid>("ViralTitleRow") is { } tr) tr.IsVisible = view.ShowText;
        if (FindViral<Grid>("ViralCaptionRow") is { } cr) cr.IsVisible = view.ShowText;
        if (FindViral<Grid>("ViralCopyAllRow") is { } car) car.IsVisible = view.ShowText;
        if (FindViral<Button>("ViralCancelBtn") is { } cb) cb.IsVisible = view.ShowCancel;
        if (FindViral<Button>("ViralRegenerateBtn") is { } rb)
        {
            rb.IsVisible = view.ShowRegenerate;
            rb.Content = view.RegenerateLabel;
        }
        if (FindViral<Button>("ViralSetupAiBtn") is { } sb) sb.IsVisible = view.ShowSetup;
    }

    private void OnViralCancelClicked(object? sender, RoutedEventArgs e) => _viral?.Cancel();

    private void OnViralRegenerateClicked(object? sender, RoutedEventArgs e)
    {
        if (_viral != null) _viral.RegenerateAsync().Forget();
    }

    private void OnViralSetupAiClicked(object? sender, RoutedEventArgs e) => SetupAiAndRetryAsync().Forget();

    private async Task SetupAiAndRetryAsync()
    {
        try
        {
            if (_viral != null && await AiAccountFix.FixAsync(this, _viral.Vendor, AiUsage.ViralPost))
                await _viral.RetryAsync();
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
        }
    }

    private void OnCopyViralTitleClicked(object? sender, RoutedEventArgs e)
        => CopyViralTextAsync(FindViral<TextBox>("ViralTitleTextBox")?.Text ?? _viral?.View.Post?.Title, "CopyViralTitleBtn", "📋 COPY TITLE").Forget();

    private void OnCopyViralDescriptionClicked(object? sender, RoutedEventArgs e)
        => CopyViralTextAsync(FindViral<TextBox>("ViralDescriptionTextBox")?.Text ?? _viral?.View.Post?.FormattedDescription, "CopyViralDescBtn", "📋 COPY CAPTION").Forget();

    private void OnCopyViralAllClicked(object? sender, RoutedEventArgs e)
    {
        string? title = FindViral<TextBox>("ViralTitleTextBox")?.Text ?? _viral?.View.Post?.Title;
        string? desc = FindViral<TextBox>("ViralDescriptionTextBox")?.Text ?? _viral?.View.Post?.FormattedDescription;
        string text = string.IsNullOrWhiteSpace(title) ? (desc ?? "") : string.IsNullOrWhiteSpace(desc) ? title : $"{title}\n\n{desc}";
        CopyViralTextAsync(text, "CopyViralAllBtn", "📋 COPY ALL (YT / TIKTOK)").Forget();
    }

    internal async Task CopyViralTextAsync(string? text, string buttonName, string idleLabel)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        bool copied = await TryCopyAsync(text);
        if (!copied)
            ShowShareProblem("Couldn't copy to the clipboard. Select the text in the box, then press Ctrl+C.");
        if (FindViral<Button>(buttonName) is not { } btn) return;
        btn.Content = copied ? "✅ COPIED!" : "⚠ NOT COPIED";
        DispatcherTimer.RunOnce(() => btn.Content = idleLabel, TimeSpan.FromSeconds(2));
    }

    private void ResetCopyButtons()
    {
        if (FindViral<Button>("CopyViralTitleBtn") is { } a) a.Content = "📋 COPY TITLE";
        if (FindViral<Button>("CopyViralDescBtn") is { } b) b.Content = "📋 COPY CAPTION";
        if (FindViral<Button>("CopyViralAllBtn") is { } c) c.Content = "📋 COPY ALL (YT / TIKTOK)";
    }
}
