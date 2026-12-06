using System;
using System.Collections.Generic;
using System.Linq;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App;

public partial class VideoMergerWindow
{
    private const int EdlLoadGraceTicks = 8;

    private string? _edlUrl;
    private MergedTimeline? _edlTimeline;
    private double _edlLoadTarget;

    private MergeEdl? _planEdl;
    private MergerPreviewPlan? _plan;
    private double _appliedSpeed = double.NaN;
    private int _consumedHold = -1;
    private int _planMismatchTicks;
    private int _holdStep = -1;
    private long _holdUntilTicks;
    private long _holdStartTicks;
    private double _prevTickPos = -1;
    private Infrastructure.MemePreviewDirector? _memePreview;

    private void ClearPreviewSurface()
    {
        var ipc = _videoHost?.IpcClient;
        ForgetLoadedEdl();
        _playClip = -1;
        _playPath = null;
        _lastMergedPos = 0;
        _mergedEndReached = false;
        _pendingMiddleSeekPath = null;
        _autoAdvanceArmed = false;
        StopMergerMusicPreview();
        if (ipc != null)
        {
            ipc.SetPropertyAsync("pause", "yes").Forget();
            ipc.SendCommandAsync("stop").Forget();
        }
        if (_videoHost != null) _videoHost.IsVisible = false;
        RuntimeLog.Info("MERGER", "Queue empty: preview stopped and the video surface hidden.");
    }

    private void ForgetLoadedEdl()
    {
        _edlUrl = null;
        _edlTimeline = null;
        EndHold(resume: false);
    }

    private bool EnsureEdlLoaded(double? target, bool? play)
    {
        var ipc = _videoHost?.IpcClient;
        if (ipc == null || _timeline.Clips.Count == 0) return false;
        var (url, audioStream) = MergeEditorSource.PreviewUrl(_timeline.Composite, ClipHasAudio, PreviewSilencePath());
        if (url == _edlUrl) return false;

        bool hadEdl = _edlUrl != null;
        double at = target ?? CurrentMomentOnNewLayout(ipc);
        bool wasPlaying = hadEdl ? !ipc.IsPaused && !_mergedEndReached : !ipc.IsPaused && (VideoListCtl?.SelectedIndex ?? -1) >= 0;
        bool playNow = play ?? wasPlaying;
        at = Math.Clamp(at, 0, _timeline.TotalSec);

        _edlUrl = url;
        _edlTimeline = _timeline;
        _edlLoadTarget = at;
        _clipLoadGraceTicks = EdlLoadGraceTicks;
        _lastMergedPos = at;
        _mergedEndReached = false;
        _appliedSpeed = double.NaN;
        RearmPreviewEffects(at);
        _pendingMiddleSeekPath = null;
        _autoAdvanceArmed = false;

        LoadEdlAsync(ipc, url, at, playNow, audioStream).Forget();
        UpdatePreviewAvailable();
        RuntimeLog.Info("MERGER", $"Preview: merge loaded as one EDL ({_timeline.Clips.Count} clip(s), {_timeline.TotalSec:F3}s) at {at:F3}s, {(playNow ? "playing" : "paused")}.");
        return true;
    }

    private async System.Threading.Tasks.Task LoadEdlAsync(MpvIpcClient ipc, string url, double at, bool play, bool audioStream)
    {
        try
        {
            await ipc.SetPropertyAsync("gapless-audio", "yes");
            await ipc.SetPropertyAsync("hr-seek", "yes");
            await ipc.SetPropertyAsync("mute", _previewMuted ? "yes" : "no");
            await ipc.LoadFileAsync(url, at);
            if (audioStream) await SelectAudioStreamAsync(ipc, url);
            await ipc.SetPropertyAsync("pause", play ? "no" : "yes");
        }
        catch (Exception ex)
        {
            RuntimeLog.WarnThrottled("MERGER", $"Preview could not load the merge: {ex.Message}");
            RuntimeLog.Swallowed(ex);
        }
    }

    private static bool ClipHasAudio(string path) => !MergeClipAnalyzer.TryGetCompleted(path, out var info) || info.HasAudio;

    private static System.Threading.Tasks.Task<string?>? _silenceTask;

    private string? PreviewSilencePath()
    {
        if (_timeline.Clips.All(c => ClipHasAudio(c.Path))) return null;
        _silenceTask ??= MergeEditorSource.EnsureSilenceFileAsync(
            FreeVideoStudio.Core.Infrastructure.BinaryPathResolver.Resolve("ffmpeg.exe", "backend", "binaries"),
            System.IO.Path.Combine(FreeVideoStudio.Core.Infrastructure.ApplicationPaths.CreateDefault().TempDirectory, "preview-silence"));
        return _silenceTask.IsCompletedSuccessfully ? _silenceTask.Result : null;
    }

    private async System.Threading.Tasks.Task SelectAudioStreamAsync(MpvIpcClient ipc, string url)
    {
        for (int i = 0; i < 40 && url == _edlUrl; i++)
        {
            if (MergeEditorSource.SilentStreamAudioTrack(await ipc.ReadPropertyAsync("track-list")) is int aid)
            {
                if (aid > 1) await ipc.SetPropertyAsync("aid", aid.ToString(System.Globalization.CultureInfo.InvariantCulture));
                return;
            }
            await System.Threading.Tasks.Task.Delay(50);
        }
        RuntimeLog.WarnThrottled("MERGER", "Preview: the audio-only stream for soundless clips did not appear; playing the first stream's audio.");
    }

    private double CurrentMomentOnNewLayout(MpvIpcClient ipc)
    {
        if (_edlTimeline is { } old && old.Clips.Count > 0)
        {
            var (oi, src) = old.Locate(_lastMergedPos);
            if (oi < 0) return 0;
            string path = old.Clips[oi].Path;
            int ni = oi < _timeline.Clips.Count && SameVideoPath(_timeline.Clips[oi].Path, path)
                ? oi
                : _timeline.Clips.ToList().FindIndex(c => SameVideoPath(c.Path, path));
            return ni < 0 ? Math.Min(_lastMergedPos, _timeline.TotalSec) : _timeline.ToMerged(ni, src);
        }
        int sel = VideoListCtl?.SelectedIndex ?? -1;
        return sel >= 0 && sel < _timeline.Clips.Count ? _timeline.ToMerged(sel, ipc.CurrentTime) : 0;
    }

    private double EdlPositionSec(MpvIpcClient ipc)
    {
        double t = ipc.CurrentTime;
        if (_clipLoadGraceTicks > 0)
        {
            _clipLoadGraceTicks--;
            if (Math.Abs(t - _edlLoadTarget) > 0.75) return _edlLoadTarget;
            _clipLoadGraceTicks = 0;
        }
        return Math.Clamp(t, 0, _timeline.TotalSec);
    }

    private void EnsurePreviewPlan()
    {
        var edl = _lastEdl;
        if (ReferenceEquals(edl, _planEdl) && _plan != null) return;
        _planEdl = edl;
        _plan = null;
        if (edl == null || edl.Clips.Count != _timeline.Clips.Count
            || !edl.Clips.Select(c => c.Path).SequenceEqual(_timeline.Clips.Select(c => c.Path), StringComparer.OrdinalIgnoreCase))
            return;
        var composite = CompositeTimeline.Build(edl);
        if (composite.TotalMergedFrames != _timeline.Composite.TotalMergedFrames)
        {
            _planEdl = null;
            if (++_planMismatchTicks == 20)
                RuntimeLog.Warn("MERGER", $"Preview effects are off: the edit list ({composite.TotalMergedFrames} frames) and the analysed timeline ({_timeline.Composite.TotalMergedFrames} frames) still differ.");
            return;
        }
        _planMismatchTicks = 0;
        _plan = MergerPreviewPlan.Build(composite);
        _appliedSpeed = double.NaN;
        MeasureMergerFreezeLoudness(edl);
    }

    private void RearmPreviewEffects(double mergedSec)
    {
        EndHold(resume: false);
        _consumedHold = _plan?.LastStepIndexBefore(mergedSec) ?? -1;
        _prevTickPos = mergedSec;
        _memePreview?.NotifySeek();
    }

    private bool TickPreviewEffects(MpvIpcClient ipc, ref double merged)
    {
        var plan = _plan;
        if (plan == null) { _prevTickPos = merged; return false; }

        if (_holdStep >= 0)
        {
            var hold = plan.Steps.ElementAtOrDefault(_holdStep);
            if (hold == null) { EndHold(resume: false); }
            else if (!ipc.IsPaused)
            {
                EndHold(resume: false);
                ipc.SetPropertyAsync("pause", "yes").Forget();
                merged = hold.MergedStartSec;
                _prevTickPos = merged;
                return false;
            }
            else if (Environment.TickCount64 < _holdUntilTicks)
            {
                merged = hold.MergedStartSec;
                return true;
            }
            else
            {
                merged = hold.MergedStartSec;
                EndHold(resume: true);
                _prevTickPos = merged;
                return false;
            }
        }

        if (ipc.IsPaused || _clipLoadGraceTicks > 0 || _mergedEndReached)
        {
            _prevTickPos = merged;
            return false;
        }

        if (plan.CutResumeAt(merged) is double resume)
        {
            _ = SeekInternal(resume);
            merged = resume;
        }

        double from = Math.Min(_prevTickPos, merged);
        int h = plan.NextHold(from, merged, _consumedHold, includeMemes: false);
        if (h >= 0)
        {
            var step = plan.Steps[h];
            _consumedHold = h;
            _holdStep = h;
            _holdStartTicks = Environment.TickCount64;
            _holdUntilTicks = _holdStartTicks + (long)Math.Round(step.HoldSec * 1000.0);
            ipc.SetPropertyAsync("pause", "yes").Forget();
            _ = SeekInternal(step.MergedStartSec);
            merged = step.MergedStartSec;
            if (step.Kind == PreviewStepKind.Freeze)
                _freezeSound.PlayHold(step.HoldSec, MergerFreezeLoudnessPath(step.ClipIndex), MergerGameBalance(),
                    plan.ClipBodyOutputEndSec(step.ClipIndex) - (step.OutputStartSec + step.HoldSec));
            RuntimeLog.Debug("MERGER", $"Preview hold: {step.Kind} at {step.MergedStartSec:F3}s for {step.HoldSec:F2}s.");
            return true;
        }
        _prevTickPos = merged;

        double target = plan.SpeedAt(merged, _baseSpeed);
        if (!(Math.Abs(target - _appliedSpeed) < 0.0005))
        {
            _appliedSpeed = target;
            ipc.SetPropertyAsync("speed", target.ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture)).Forget();
        }
        return false;
    }

    private bool TickMergerMemes()
    {
        IReadOnlyList<MemePlacement> memes = _plan?.MemePlacements ?? Array.Empty<MemePlacement>();
        if (memes.Count > 0 && _memePreview == null)
        {
            _memePreview = new Infrastructure.MemePreviewDirector(
                () => _videoHost?.IpcClient,
                () => _edlUrl,
                () => 0.0,
                (visible, message) => Infrastructure.MemeSwapOverlay.Set(this, visible, message),
                "MERGER");
            _memePreview.MemeEnded += () => _appliedSpeed = double.NaN;
        }
        if (_memePreview == null) { UpdateMergerCornerMemes(cutawayActive: false); return false; }

        _memePreview.Suspended = _edlUrl == null || _clipLoadGraceTicks > 0 || _holdStep >= 0 || _draggingThumbMarker || _draggingClipChip;
        _memePreview.SetMemes(memes);
        _memePreview.Tick();
        UpdateMergerCornerMemes(_memePreview.IsActive);
        if (_memePreview.IsActive) UpdateMergerMusicDuringMeme();
        return _memePreview.IsActive;
    }

    private void EndHold(bool resume)
    {
        if (_holdStep < 0) return;
        _holdStep = -1;
        if (!resume) _freezeSound.Stop();
        if (resume) _videoHost?.IpcClient?.SetPropertyAsync("pause", "no").Forget();
    }

    private readonly Services.FreezeSoundPreview _freezeSound = new();

    private string? MergerFreezeLoudnessPath(int clipIndex) =>
        clipIndex >= 0 && clipIndex < _timeline.Clips.Count ? _timeline.Clips[clipIndex].Path : null;

    private void MeasureMergerFreezeLoudness(MergeEdl edl)
    {
        string ffmpeg = FreeVideoStudio.Core.Infrastructure.BinaryPathResolver.Resolve("ffmpeg.exe", "backend", "binaries");
        foreach (var clip in edl.Clips)
            if (clip.Effects.Freezes.Count > 0) VideoLoudnessCache.EnsureAsync(ffmpeg, clip.Path).Forget();
    }

    private double MergerGameBalance() => _previewMuted ? 0.0 : _musicResult?.VideoVolume ?? 1.0;

    private double PreviewOutputSec(double merged)
    {
        var plan = _plan;
        if (plan == null) return merged / (PlaybackSpeed.UsableOrNormal(_baseSpeed));
        double t = plan.OutputSecAt(merged);
        if (_holdStep >= 0 && plan.Steps.ElementAtOrDefault(_holdStep) is { } hold)
            t = hold.OutputStartSec + Math.Min(hold.HoldSec, (Environment.TickCount64 - _holdStartTicks) / 1000.0);
        return t;
    }
}
