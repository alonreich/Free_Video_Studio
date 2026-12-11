using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App;

public partial class MainWindow
{
    private CancellationTokenSource? _teammateScanCts;
    private TeammateScanCache? _teammateCache;

    private TeammateScanCache TeammateCache => _teammateCache ??= new TeammateScanCache(_paths.HudScanCacheDirectory);

    internal static ScanBox? TeamSourceBox(JsonObject? config, string originalResolution)
    {
        if (config?["crops_1080p"] is not JsonObject crops) return null;
        JsonArray? rect = null;
        foreach (var kv in crops)
            if (string.Equals(kv.Key, MainViewModel.HudTeamKey, StringComparison.OrdinalIgnoreCase)) rect = kv.Value as JsonArray;
        if (rect == null || rect.Count < 4) return null;
        int w = ReadInt(rect[0]), h = ReadInt(rect[1]), x = ReadInt(rect[2]), y = ReadInt(rect[3]);
        if (w <= 1 || h <= 1) return null;
        var (sw, sh) = CoordinateMath.GetResolutionInts(originalResolution);
        if (sw <= 0 || sh <= 0) return null;
        var src = CoordinateMath.InverseTransformFromContentAreaInt((x, y, w, h), originalResolution, HudConfig.CropDriftType(MainViewModel.HudTeamKey, config));
        return new ScanBox(src.x, src.y, src.w, src.h);
    }

    private static int ReadInt(JsonNode? node)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue(out int i)) return i;
            if (v.TryGetValue(out double d)) return (int)Math.Round(d);
        }
        return 0;
    }

    private async Task RunTeammateAutoScanAsync(string videoPath)
    {
        _teammateScanCts?.Cancel();
        _teammateScanCts?.Dispose();
        var cts = new CancellationTokenSource();
        _teammateScanCts = cts;
        try
        {
            var settings = FreeVideoStudio.App.Services.SettingsManagerStore.Instance.Current;
            string? profile = settings.ActiveMaskOverlay;
            if (!settings.Defaults.TeammatesAuto || MaskOverlayManager.IsNoMask(profile)) return;
            if (_viewModel.FindHudToggle(MainViewModel.HudTeamKey) == null) return;

            double durationSec = _loadedVideoDurationMs / 1000.0;
            TeammateScanCache cache = TeammateCache;
            var outcome = await Task.Run(async () =>
            {
                var load = MaskOverlayManager.LoadProfile(profile);
                if (!load.Success) return (TeammatePresence?)null;
                string ffprobe = BinaryPathResolver.Resolve("ffprobe.exe", "backend", "binaries");
                string resolution = await new MediaProber(ffprobe, videoPath).GetResolutionStringAsync().ConfigureAwait(false);
                if (TeamSourceBox(load.Config, resolution) is not { } box) return null;
                var (sw, sh) = CoordinateMath.GetResolutionInts(resolution);
                string? key = TeammateScanCache.KeyFor(videoPath, box);
                if (key != null && cache.TryGet(key) is { } cached)
                {
                    RuntimeLog.Info("UI", $"{TeammateHpDetector.Tag}: reused the saved check for this video ({cached}).");
                    return cached;
                }
                string ffmpeg = BinaryPathResolver.Resolve("ffmpeg.exe", "backend", "binaries");
                var result = await TeammateHpDetector.DetectAsync(ffmpeg, videoPath, durationSec, box, sw, sh, cts.Token).ConfigureAwait(false);
                if (key != null) cache.Store(key, result);
                return result;
            }, cts.Token).ConfigureAwait(false);

            if (outcome is not { } presence) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (cts.IsCancellationRequested || !string.Equals(_loadedVideoPath, videoPath, StringComparison.OrdinalIgnoreCase)) return;
                _viewModel.ApplyTeammateAutoResult(presence);
            });
        }
        catch (OperationCanceledException)
        {
            RuntimeLog.Debug("UI", $"{TeammateHpDetector.Tag}: check stopped (another video was opened).");
        }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            RuntimeLog.Swallowed(ex);
        }
    }
}
