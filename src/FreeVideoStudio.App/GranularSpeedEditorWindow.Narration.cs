using System.Linq;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App;

public partial class GranularSpeedEditorWindow
{
    private Services.NarrationPreview? _narrationPreview;

    internal static CaptionTrack? ClipRelativeCaptions(CaptionTrack? track, double trimStartSec)
    {
        if (track?.Lines is not { Count: > 0 } lines || trimStartSec == 0) return track;
        return track with
        {
            Lines = lines.Select(l => l with
            {
                SourceStartSec = l.SourceStartSec - trimStartSec,
                SourceEndSec = l.SourceEndSec - trimStartSec,
                Words = l.Words?.Select(w => w with { StartSec = w.StartSec - trimStartSec, EndSec = w.EndSec - trimStartSec }).ToList(),
            }).ToList(),
        };
    }

    private CaptionTrack? ClipRelativeCaptions(CaptionTrack? track) => ClipRelativeCaptions(track, _edit.TrimStartMs / 1000.0);

    private void WantNarrationPreview()
    {
        var track = SpeakingTrack;
        RefreshVoiceVolumeControl();
        if (_narrationPreview == null && !Core.LocalAi.Voice.NarrationBuilder.WantsVoice(track)) return;
        if (_narrationPreview == null)
        {
            _narrationPreview = new Services.NarrationPreview(_granularRecoveryPaths);
            _narrationPreview.Built += ready => _captionReview?.VoiceStatus(ready);
        }
        CurrentPreviewTimeMapper();
        var timeline = _voiceTimeline;
        _narrationPreview.Want(track, timeline, () => timeline == null ? null
            : (ClipRelativeCaptions(track)!, timeline, _edit.TrimStartMs / 1000.0));
    }
}
