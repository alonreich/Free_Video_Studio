using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App;

public partial class VideoMergerWindow
{
    private Services.NarrationPreview? _mergerNarration;

    private void UpdateMergerNarrationPreview(double outputSec, bool playing)
    {
        var track = CurrentEdl.Captions ?? _captionTrack;
        if (_mergerNarration == null && !Core.LocalAi.Voice.NarrationBuilder.WantsVoice(track)) return;
        _mergerNarration ??= new Services.NarrationPreview(_paths);
        bool edl = EdlDescribesQueue();
        object? timelineKey = edl ? CurrentEdl : (object)PlaybackSpeed.UsableOrNormal(_baseSpeed);
        _mergerNarration.Want(track, timelineKey, () =>
        {
            var composite = edl ? CompositeTimeline.Build(CurrentEdl) : null;
            double speed = PlaybackSpeed.UsableOrNormal(_baseSpeed);
            var mapped = Core.Media.MergerWorker.MapCaptionTrackForExport(track!, composite, speed, out _);
            double total = EdlOutputSec() ?? MusicTimelineTotalSec() / speed;
            return (mapped, OutputTimeline.Create(System.Math.Max(0.001, total) * 1000.0, null), 0.0);
        });
        _mergerNarration.Update(!playing || _previewMuted, false, outputSec, static t => t);
    }
}
