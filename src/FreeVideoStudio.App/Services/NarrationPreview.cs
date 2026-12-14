using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Services;

internal sealed class NarrationPreview : IDisposable
{
    public const string Tag = "NARRATIONPREVIEW_01";
    public const int SettleMs = 700;

    private readonly ApplicationPaths _paths;
    private readonly Controls.VoiceOverPreviewPlayer _player = new();
    private object? _track;
    private object? _timeline;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public NarrationPreview(ApplicationPaths paths) => _paths = paths;

    public bool HasVoice => _player.Result != null;

    public event Action<bool>? Built;

    internal static bool SpeechChanged(CaptionTrack? before, CaptionTrack? after)
    {
        if (before == null || after == null) return !ReferenceEquals(before, after);
        return !before.Equals(after with { VoiceVolume = before.VoiceVolume, DuckUnderVoice = before.DuckUnderVoice, CarveUnderVoice = before.CarveUnderVoice });
    }

    public void Want(CaptionTrack? track, object? timelineKey, Func<(CaptionTrack Track, OutputTimeline Timeline, double StartShiftSec)?> prepare)
    {
        if (_disposed || (ReferenceEquals(track, _track) && Equals(timelineKey, _timeline))) return;
        bool stale = SpeechChanged(_track as CaptionTrack, track) || !Equals(timelineKey, _timeline);
        _track = track;
        _timeline = timelineKey;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        if (!NarrationBuilder.WantsVoice(track) || !NarrationService.Ready(_paths) || prepare() is not { } job)
        {
            _player.Result = null;
            return;
        }
        if (stale && _player.Result != null)
        {
            _player.Result = null;
            RuntimeLog.Info("LocalVoice", $"{Tag}: old voice muted until the new one is ready.");
        }
        var cts = _cts = new CancellationTokenSource();
        BuildAsync(job.Track, job.Timeline, job.StartShiftSec, cts.Token).Forget();
    }

    public void Update(bool paused, bool ended, double timeSec, Func<double, double> mapper, bool frozen = false)
    {
        if (HasVoice) _player.UpdatePlayback(paused, ended, timeSec, mapper, frozen);
    }

    private async Task BuildAsync(CaptionTrack track, OutputTimeline timeline, double shiftSec, CancellationToken ct)
    {
        try
        {
            await Task.Delay(SettleMs, ct).ConfigureAwait(false);
            var take = await NarrationService.TakeForAsync(_paths, track, timeline, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_disposed || ct.IsCancellationRequested) return;
                _player.Result = take == null ? null : new VoiceOverWindow.VoiceOverResult
                {
                    VoiceOverTakes = { take with { StartSec = take.StartSec + shiftSec } },
                };
                RuntimeLog.Info("LocalVoice", take == null
                    ? $"{Tag}: no AI voice for this preview."
                    : $"{Tag}: AI voice ready for the preview ({take.Spans?.Count ?? 0} line(s)).");
                if (take != null) Built?.Invoke(true);
            });
        }
        catch (OperationCanceledException ex)
        {
            RuntimeLog.Swallowed(ex);
        }
        catch (Exception ex)
        {
            RuntimeLog.Warn("LocalVoice", $"{Tag}: the preview voice could not be made: {ex.Message}");
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!_disposed && !ct.IsCancellationRequested) Built?.Invoke(false);
            });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _player.Dispose();
    }
}
