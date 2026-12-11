using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App;

public partial class GranularSpeedEditorWindow
{
    internal const string StylePreviewTag = "ZOOMSTYLEPREVIEW_01";

    internal const string GlideWarnTag = "ZOOMGLIDEWARN_01";

    internal const int StylePreviewArriveMs = 500;

    private int _stylePreviewRun;

    internal static (int X, int Y, int W, int H) StylePreviewFrame(int sw, int sh, int zx, int zy, int zw, int zh, double progress, bool glide)
    {
        double p = Math.Clamp(progress, 0, 1);
        double k = glide ? p * p * (3 - 2 * p) : (p > 0 ? 1 : 0);
        static int EvenOf(double v) => Math.Max(0, (int)Math.Round(v / 2.0) * 2);
        int w = Math.Max(2, EvenOf(sw + (zw - sw) * k));
        int h = Math.Max(2, EvenOf(sh + (zh - sh) * k));
        int x = Math.Clamp(EvenOf(zx * k), 0, Math.Max(0, sw - w));
        int y = Math.Clamp(EvenOf(zy * k), 0, Math.Max(0, sh - h));
        return (x, y, w, h);
    }

    internal static string? GlideWarningFor(GranularSpeedBuilder.SlowZoomGlideAvailability a)
    {
        if (!a.HasZoom || !a.AnyUnavailable) return null;
        if (!a.IncomingAvailable && !a.OutgoingAvailable) return "Not enough video before or after this zoom: both sides will snap.";
        return !a.IncomingAvailable
            ? "Not enough video before this zoom: that side will snap."
            : "Not enough video after this zoom: that side will snap.";
    }

    private void WireZoomStyleHints()
    {
        foreach (var (card, glide) in new[] { (InstantZoomCheckCtl, false), (SlowZoomCheckCtl, true) })
        {
            if (card == null) continue;
            card.PointerEntered += (_, _) => PlayZoomStylePreviewAsync(glide).Forget();
            card.GotFocus += (_, _) => PlayZoomStylePreviewAsync(glide).Forget();
            card.IsCheckedChanged += (_, _) => Dispatcher.UIThread.Post(UpdateZoomGlideWarning);
        }
    }

    private void UpdateZoomGlideWarning()
    {
        var text = this.FindControl<TextBlock>("ZoomGlideWarningText");
        if (text == null) return;
        string? warning = null;
        try
        {
            if (_zoomModeActive && ZoomSlowSelected
                && _edit.SelectedSegmentIndex >= 0 && _edit.SelectedSegmentIndex < _edit.Segments.Count)
                warning = GlideWarningFor(_edit.GetSlowZoomGlideAvailability(_edit.SelectedSegmentIndex));
        }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); }
        text.Text = warning ?? "";
        text.IsVisible = warning != null;
        if (warning != null) RuntimeLog.Info("Granular", $"{GlideWarnTag}: {warning}");
    }

    private async Task PlayZoomStylePreviewAsync(bool glide)
    {
        var ipc = _videoHost?.IpcClient;
        var canvas = ZoomOverlayCanvasCtl;
        if (!_gpuLiveZoomPreview || ipc == null || canvas == null || !_zoomModeActive || !_hasZoomBox || !ipc.IsPaused) return;
        var vid = GetVideoDisplayRect(canvas);
        var (sw, sh) = CoordinateMath.GetResolutionInts(_edit.OriginalResolution);
        if (sw <= 0 || sh <= 0 || vid.Width <= 0 || vid.Height <= 0) return;
        double sx = sw / vid.Width, sy = sh / vid.Height;
        int zw = Math.Clamp((int)Math.Round(_zoomUiRect.Width * sx), 2, sw);
        int zh = Math.Clamp((int)Math.Round(_zoomUiRect.Height * sy), 2, sh);
        int zx = Math.Clamp((int)Math.Round((_zoomUiRect.X - vid.X) * sx), 0, sw - zw);
        int zy = Math.Clamp((int)Math.Round((_zoomUiRect.Y - vid.Y) * sy), 0, sh - zh);

        int run = ++_stylePreviewRun;
        RuntimeLog.Info("Granular", $"{StylePreviewTag}: preview {(glide ? "Glide" : "Snap")}.");
        try
        {
            canvas.Opacity = 0;
            await Task.Delay(150);
            const int steps = 15;
            for (int i = 1; i <= steps; i++)
            {
                if (run != _stylePreviewRun || !_zoomModeActive) return;
                var f = StylePreviewFrame(sw, sh, zx, zy, zw, zh, (double)i / steps, glide);
                await ipc.SetPropertyAsync("video-crop", $"{f.W}x{f.H}+{f.X}+{f.Y}");
                await Task.Delay(StylePreviewArriveMs / steps);
            }
            await Task.Delay(700);
        }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); }
        finally
        {
            if (run == _stylePreviewRun)
            {
                _lastLiveCrop = "";
                ipc.SetPropertyAsync("video-crop", "").Forget();
                canvas.Opacity = 1;
            }
        }
    }
}
