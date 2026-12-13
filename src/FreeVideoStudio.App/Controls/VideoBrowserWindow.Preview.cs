using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.VisualTree;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Infrastructure;
namespace FreeVideoStudio.App.Controls;
internal sealed partial class VideoBrowserWindow
{
    private readonly MpvVideoView _video = new() { Opacity = 0, IsBrowserPreview = true };
    private readonly Image _poster = new() { Name = "BrowserPoster", Stretch = Stretch.Uniform, IsHitTestVisible = false };
    private CancellationTokenSource? _selection;
    private readonly StackPanel _idle = new() { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    private readonly TextBlock _previewMessage = new() { TextWrapping = TextWrapping.Wrap };
    private readonly SemaphoreSlim _playerGate = new(1);
    private string? _requested;
    private int _generation;
    private Action<bool>? _onPause;
    private readonly StackPanel _transport = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
        IsVisible = false, Spacing = 32 };
    private Grid BuildPreview()
    {
        var panel = new Grid { Margin = new Thickness(6,0,0,0), RowDefinitions = new("Auto,Auto,Auto,Auto"), VerticalAlignment = VerticalAlignment.Top };
        var viewport = new Grid { ClipToBounds = true };
        var frame = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(5), Child = viewport, ClipToBounds = true };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("AppBorderBrush"));
        frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("AppVideoSurfaceBrush"));
        panel.SizeChanged += (_, _) => frame.Height = Math.Clamp(panel.Bounds.Width * 9 / 16, 100, Math.Max(100, _body.Bounds.Height - 260));
        _body.SizeChanged += (_, _) => frame.Height = Math.Clamp(panel.Bounds.Width * 9 / 16, 100, Math.Max(100, _body.Bounds.Height - 260));
        var empty = _idle;
        var mark = Glyph("M2 2H22V20H2Z M4 4V18H20V4Z M9 6L17 11 9 16Z");
        mark.Width = 44;
        mark.Height = 44;
        mark.Bind(ForegroundProperty, mark.GetResourceObservable("AppTextMutedBrush"));
        var hint = new TextBlock { Text = "Select a video to preview it here", HorizontalAlignment = HorizontalAlignment.Center };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("AppTextMutedBrush"));
        empty.Children.Add(mark);
        empty.Children.Add(hint);
        Place(viewport, empty, 0);
        Place(viewport, _video, 0);
        Place(viewport, _poster, 0);
        Place(viewport, BuildAudio(), 0);
        Place(panel, frame, 0);
        Place(panel, _previewMessage, 0, 1);
        _previewMessage.Margin = new Thickness(2,6,2,0);
        var controls = _transport;
        var back = ActionButton("", () => SeekAsync(-20));
        var toggle = ActionButton("", TogglePlayAsync);
        var forward = ActionButton("", () => SeekAsync(20));
        Transport(back, "Back 20 seconds", "M12 1L0 10 12 19Z M24 1L12 10 24 19Z");
        ToolTip.SetTip(back, "Back 20 seconds (Shift+Left)");
        Transport(forward, "Forward 20 seconds", "M0 1L12 10 0 19Z M12 1L24 10 12 19Z");
        ToolTip.SetTip(forward, "Forward 20 seconds (Shift+Right)");
        Transport(toggle, PlayName(true), "M3 1L21 12 3 23Z");
        void ShowPlay(bool paused)
        {
            ((PathIcon)toggle.Content!).Data = Geometry.Parse(paused ? "M3 1L21 12 3 23Z" : "M2 1H9V23H2Z M15 1H22V23H15Z");
            Avalonia.Automation.AutomationProperties.SetName(toggle, PlayName(paused));
            ToolTip.SetTip(toggle, PlayName(paused) + " (Space)");
        }
        ShowPlay(true);
        _onPause = paused => Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowPlay(paused));
        controls.Children.Add(back);
        controls.Children.Add(toggle);
        controls.Children.Add(forward);
        var slot = new Panel { Height = 44, Margin = new Thickness(0,10,0,0), Children = { controls } };
        Place(panel, slot, 0, 2);
        var choices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0,28,0,8) };
        _open.MinWidth = 150;
        _open.MinHeight = 40;
        _open.HorizontalContentAlignment = HorizontalAlignment.Center;
        var cancel = ActionButton("Cancel", () => { Close(); return Task.CompletedTask; });
        cancel.Classes.Add("Danger");
        cancel.MinWidth = 150;
        cancel.MinHeight = 40;
        cancel.HorizontalContentAlignment = HorizontalAlignment.Center;
        ToolTip.SetTip(cancel, "Close without choosing a video (Esc)");
        choices.Children.Add(_open);
        choices.Children.Add(cancel);
        Place(panel, choices, 0, 3);
        return panel;
    }
    private static void Transport(Button button, string name, string data)
    {
        IconButton(button, name, data);
        button.Classes.Add("Secondary");
        button.ClearValue(BackgroundProperty);
        button.ClearValue(Button.BorderThicknessProperty);
        button.Width = 64;
        button.Height = 40;
        ((PathIcon)button.Content!).Width = 20;
        ((PathIcon)button.Content!).Height = 18;
    }
    internal static string PlayName(bool paused) => paused ? "Play" : "Pause";
    private async Task TogglePlayAsync()
    {
        if (_video.IpcClient is { } player && _video.Opacity > 0)
            await player.SetPropertyAsync("pause", player.IsPaused ? "no" : "yes");
    }
    private async Task SeekAsync(int seconds)
    {
        if (_video.IpcClient is { } player && _video.Opacity > 0)
            await player.SendCommandAsync("seek", seconds, "relative");
    }
    private void ClearPoster()
    {
        var previous = _poster.Source as IDisposable;
        _poster.Source = null;
        previous?.Dispose();
    }
    private void CancelSelection()
    {
        _selection?.Cancel();
        _selection?.Dispose();
        _selection = null;
        ClearPoster();
    }
    private VideoBrowserEntry? _queued;
    private bool _posted;
    private void QueuePreview(VideoBrowserEntry? entry)
    {
        _queued = entry;
        if (entry == null)
        {
            BeginPreview(null);
            return;
        }
        if (_posted) return;
        _posted = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _posted = false;
            BeginPreview(_queued);
        });
    }
    private void BeginPreview(VideoBrowserEntry? entry)
    {
        if (_closing || _closed || _requested == entry?.Path) return;
        CancelSelection();
        _requested = entry?.Path;
        _transport.IsVisible = false;
        _video.Opacity = 0;
        _previewMessage.Text = entry == null ? "" : "Opening…";
        _idle.IsVisible = entry == null;
        int generation = ++_generation;
        _selection = new CancellationTokenSource();
        if (entry != null) ShowPosterAsync(entry, generation, _selection.Token).Forget();
        PreviewAsync(entry?.Path, generation, _selection.Token).Forget();
    }
    private async Task ShowPosterAsync(VideoBrowserEntry entry, int generation, CancellationToken token)
    {
        try
        {
            var bytes = await VideoBrowserPictures.GetAsync(entry, token);
            if (bytes == null || generation != _generation || token.IsCancellationRequested || _video.Opacity > 0) return;
            using var stream = new System.IO.MemoryStream(bytes);
            _poster.Source = new Avalonia.Media.Imaging.Bitmap(stream);
            _previewMessage.Text = "";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex) { RuntimeLog.SwallowedThrottled(ex); }
    }
    private async Task PreviewAsync(string? path, int generation, CancellationToken token)
    {
        await _playerGate.WaitAsync();
        try
        {
            if (generation != _generation) return;
            if (_video.IpcClient is { } old) await old.SendCommandAsync("stop");
        }
        finally { _playerGate.Release(); }
        if (path == null) return;
        try { await Task.Delay(135, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        await _playerGate.WaitAsync();
        try
        {
            if (generation != _generation) return;
            await _video.StartMpvProcessAsync(BinaryPathResolver.Resolve("mpv.exe", "backend", "binaries"));
            if (generation != _generation) return;
            var player = _video.IpcClient ?? throw new InvalidOperationException("Player unavailable.");
            player.PauseChanged -= _onPause;
            player.PauseChanged += _onPause;
            if (!await ApplyBrowserAudioAsync(player) || !(await player.LoadFileFromAsync(path, FreeVideoStudio.App.Infrastructure.PreviewStartPoints.MpvStart(VideoBrowserPictures.StartPoint))).Succeeded)
                throw new InvalidOperationException("The player could not open the clip.");
            if (generation != _generation) return;
            await player.SetPropertyAsync("pause", "no");
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            if (generation == _generation) _previewMessage.Text = PreviewFailedText(_mode);
            return;
        }
        finally { _playerGate.Release(); }
        for (int attempt = 0; attempt < 250 && generation == _generation; attempt++)
        {
            if (_video.IpcClient is { IsMediaReady: true, CurrentTime: > 0 } ready)
            {
                _transport.IsVisible = true;
                _video.Opacity = 1;
                _previewMessage.Text = "";
                CancelSelection();
                _onPause?.Invoke(ready.IsPaused);
                return;
            }
            await Task.Delay(20);
        }
        if (generation == _generation)
            _previewMessage.Text = PreviewFailedText(_mode);
    }
    internal static string PreviewFailedText(VideoBrowserMode mode) => $"No preview for this clip. You can still press {OpenLabel(mode)}.";
    internal const int MaxPreviewCloseAttempts = 2;
    private int _closeAttempts;
    private void HandleClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closed) return;
        e.Cancel = true;
        if (_closing) return;
        if (_paste != null)
        {
            StopPasteThenCloseAsync().Forget("The video browser could not stop copying.");
            return;
        }
        _closing = true;
        IsEnabled = false;
        _generation++;
        CancelSelection();
        _fade.Stop();
        _navigation?.Cancel();
        CloseAfterPreviewAsync().Forget("The video browser could not close cleanly.");
    }
    private bool _askingStop;
    private async Task StopPasteThenCloseAsync()
    {
        if (_askingStop) return;
        _askingStop = true;
        try
        {
            if (!await ConfirmDialogWindow.AskAsync(this, "A video is still being copied. Stop now? The unfinished copy is removed. Videos already copied stay.",
                "Stop copying?", "Stop and close", "Keep copying", true)) return;
            _paste?.Cancel();
            for (int i = 0; i < 600 && _busy; i++) await Task.Delay(50);
            Close();
        }
        finally { _askingStop = false; }
    }
    internal static bool MayCloseAfterFailedPreview(int attempts) => attempts >= MaxPreviewCloseAttempts;
    private async Task CloseAfterPreviewAsync()
    {
        bool gateHeld = false;
        try
        {
            await Task.Yield();
            await _playerGate.WaitAsync();
            gateHeld = true;
            _closeAttempts++;
            var result = await _video.ShutdownAsync();
            if (!result.Succeeded) throw new InvalidOperationException(result.Reason ?? "Preview shutdown failed.");
            _closed = true;
        }
        catch (Exception ex)
        {
            if (MayCloseAfterFailedPreview(_closeAttempts))
            {
                FreeVideoStudio.Core.Abstractions.Faults.Degraded("VIDEO_BROWSER",
                    "The video preview did not stop cleanly. Restart Free Video Studio before using previews again.", ex);
                _closed = true;
            }
            else
            {
                _result = []; _native = false;
                RuntimeLog.Swallowed(ex);
                _status.Text = "The preview is still closing. Try closing the window again.";
            }
        }
        finally
        {
            if (gateHeld) _playerGate.Release();
            _closing = false;
            IsEnabled = true;
        }
        if (!_closed) return;
        try { SaveLayout(); }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); }
        Close();
    }
    private static ListBoxItem? RowAt(object? source) => source is ListBoxItem row ? row : (source as Visual)?.FindAncestorOfType<ListBoxItem>();
    internal static VideoBrowserEntry[] MarqueeSelection(VideoBrowserEntry[] original, VideoBrowserEntry[] hits, bool toggle) =>
        toggle ? original.Except(hits).Concat(hits.Except(original)).ToArray() : original.Union(hits).ToArray();
    internal static void InstallMarquee(Grid center, ListBox files)
    {
        VideoBrowserEntry[] Selected() => files.SelectedItems?.OfType<VideoBrowserEntry>().ToArray() ?? [];
        var overlay = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        Place(center, overlay, 0, 2);
        var fill = new Border { Opacity = 0.18 };
        fill.Bind(BackgroundProperty, fill.GetResourceObservable("AppAccentBrush"));
        var box = new Border { BorderThickness = new Thickness(1), Child = fill, IsVisible = false };
        box.Bind(Border.BorderBrushProperty, box.GetResourceObservable("AppAccentBrush"));
        overlay.Children.Add(box);
        Point? origin = null;
        VideoBrowserEntry[] initial = [];
        bool toggle = false;
        files.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(files).Properties.IsLeftButtonPressed || (e.Source as Visual)?.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>() != null) return;
            origin = e.GetPosition(overlay);
            toggle = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            initial = toggle || e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? Selected() : [];
        }, RoutingStrategies.Tunnel);
        files.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (origin is not Point start || !e.GetCurrentPoint(files).Properties.IsLeftButtonPressed) return;
            Point end = e.GetPosition(overlay);
            if (!box.IsVisible && Math.Abs(end.X - start.X) + Math.Abs(end.Y - start.Y) < 8) return;
            var rect = new Rect(start, end).Normalize();
            e.Pointer.Capture(files); e.Handled = true;
            Canvas.SetLeft(box, rect.X); Canvas.SetTop(box, rect.Y); box.Width = rect.Width; box.Height = rect.Height; box.IsVisible = true;
            var hits = files.GetRealizedContainers().OfType<ListBoxItem>().Where(row => row.TranslatePoint(default, overlay) is Point p &&
                rect.Intersects(new Rect(p, row.Bounds.Size))).Select(row => row.DataContext).OfType<VideoBrowserEntry>();
            var wanted = MarqueeSelection(initial, hits.ToArray(), toggle);
            foreach (var old in Selected().Except(wanted)) files.SelectedItems?.Remove(old);
            foreach (var added in wanted.Except(Selected())) files.SelectedItems?.Add(added);
        }, RoutingStrategies.Tunnel, true);
        files.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer.Captured == files) return;
            origin = null;
            box.IsVisible = false;
            initial = [];
        };
        files.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            origin = null;
            initial = [];
            if (box.IsVisible) { box.IsVisible = false; e.Handled = true; e.Pointer.Capture(null); }
        }, RoutingStrategies.Tunnel, true);
    }
}
