using System;
using System.Collections.Generic;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App;

public partial class VideoMergerWindow
{
    private readonly Controls.MusicBedPreviewPlayer _mergerMusic = new() { KeepMusicDuringMeme = true };
    private object? _mergerMusicPlanKey;
    private IReadOnlyList<MusicBedSegment> _mergerMusicPlan = Array.Empty<MusicBedSegment>();

    private IReadOnlyList<MusicBedSegment> GetMergerMusicPlan(double speed)
    {
        var r = _musicResult;
        if (r == null || string.IsNullOrEmpty(r.MusicFilePath)) return Array.Empty<MusicBedSegment>();

        double startDelay = _plan?.OutputSecAt(r.TimelineStartSeconds) ?? r.TimelineStartSeconds / speed;
        double bed = (_plan?.OutputSecAt(r.TimelineEndSeconds) ?? r.TimelineEndSeconds / speed) - startDelay;
        if (bed <= 0) bed = 1.0;

        var key = (r, startDelay, bed, r.OffsetSeconds, r.LoopMusic, r.MusicFilePath, r.MusicFilePaths.Count, r.MusicDurationSeconds,
                   string.Join(",", r.MusicStartsSeconds) + "|" + string.Join(",", r.MusicEndsSeconds));
        if (Equals(key, _mergerMusicPlanKey)) return _mergerMusicPlan;

        _mergerMusicPlan = MusicBedPlan.Build(r.ToBedTracks(), bed, r.LoopMusic, startDelay);
        _mergerMusicPlanKey = key;
        return _mergerMusicPlan;
    }

    private void UpdateMergerMusicPreview(double outputSec, bool videoPlaying)
    {
        _mergerMusic.Result = _musicResult;
        bool play = videoPlaying && !_previewMuted && !_musicIsStale && _musicResult != null && _clipLoadGraceTicks == 0;
        var plan = GetMergerMusicPlan(PlaybackSpeed.UsableOrNormal(_baseSpeed));
        _mergerMusic.UpdateOnOutputClock(plan, new Controls.MusicPreviewFrame(0, 0, ms => ms / 1000.0, outputSec, play,
            _videoHost?.IpcClient?.IsSeeking == true, true, false, null, false, _plan?.FreezeOutputWindows()));
    }

    private void UpdateMergerMusicDuringMeme()
    {
        _mergerMusic.Result = _musicResult;
        var plan = GetMergerMusicPlan(PlaybackSpeed.UsableOrNormal(_baseSpeed));
        _mergerMusic.UpdateOnOutputClock(plan, new Controls.MusicPreviewFrame(0, 0, ms => ms / 1000.0, 0, true, false, true, true, null,
            _memePreview?.CurrentPhase == Infrastructure.MemePreviewDirector.Phase.PlayingMeme, null,
            Infrastructure.MemeMusicPreview.ActiveMemeStopsMusic(_plan?.MemePlacements, _memePreview?.ActiveMemeId)));
    }

    private void StopMergerMusicPreview() => _mergerMusic.Stop();

    private void ShutdownMergerMusicPreview() => _mergerMusic.Dispose();
}
