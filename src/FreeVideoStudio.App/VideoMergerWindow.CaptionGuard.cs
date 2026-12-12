using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App;

public partial class VideoMergerWindow
{
    internal const string CaptionWipeTag = "MERGECAPWIPE_01";

    internal const string CaptionWipeMessage =
        "The clip order changed, so the AI captions and AI Voice were wiped: they no longer fit the story. " +
        "Ctrl+Z puts them back, or run AI Commentary again for a fresh start.";

    private bool _captionGuardPosted;

    private bool HasMergeCaptions => (CurrentEdl.Captions ?? _captionTrack)?.Lines is { Count: > 0 };

    private void GuardCaptionsAfterQueueChange()
    {
        if (_restoringSession || _applyingHistory || _captionGuardPosted || !HasMergeCaptions) return;
        _captionGuardPosted = true;
        Dispatcher.UIThread.Post(WipeCaptionsAfterQueueChange, DispatcherPriority.Background);
    }

    private void WipeCaptionsAfterQueueChange()
    {
        try
        {
            CaptureEdlNow(flush: false);
            if (!HasMergeCaptions) return;
            _captionTrack = null;
            _nextHistoryLabel = "wipe captions";
            CaptureEdlNow(flush: false);
            RuntimeLog.Info("MERGER", $"{CaptionWipeTag}: the clip list changed; captions and AI Voice were wiped without asking (Ctrl+Z restores them).");
            Controls.FloatingNotice.Show(this, CaptionWipeMessage, Controls.NoticeKind.Info);
        }
        catch (Exception ex)
        {
            RuntimeLog.Fail("MERGER", $"{CaptionWipeTag}: wiping the captions after a clip list change failed: {ex.Message}");
        }
        finally
        {
            _captionGuardPosted = false;
        }
    }
}
