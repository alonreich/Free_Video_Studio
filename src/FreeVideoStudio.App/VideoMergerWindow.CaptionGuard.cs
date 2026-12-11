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
        "Your AI captions and AI Voice were written for the clips in their old order, as one story.\n\n" +
        "Changing the order, or adding or removing a video, breaks that story: lines would land on the wrong moments.\n\n" +
        "Keep the change and wipe the captions and voice (you can run AI Commentary again for a fresh start), or undo the change and keep them?";

    private bool _captionGuardPosted;

    private bool HasMergeCaptions => (CurrentEdl.Captions ?? _captionTrack)?.Lines is { Count: > 0 };

    private void GuardCaptionsAfterQueueChange()
    {
        if (_restoringSession || _applyingHistory || _captionGuardPosted || !HasMergeCaptions) return;
        _captionGuardPosted = true;
        Dispatcher.UIThread.Post(() => AskCaptionWipeAsync().Forget("Could not ask about the captions."), DispatcherPriority.Background);
    }

    private async Task AskCaptionWipeAsync()
    {
        try
        {
            CaptureEdlNow(flush: false);
            if (!HasMergeCaptions) return;
            bool wipe = await Controls.ConfirmDialogWindow.AskAsync(this, CaptionWipeMessage, "Captions Will Be Wiped",
                "Wipe captions and voice", "Undo the change", destructive: true);
            if (wipe)
            {
                _captionTrack = null;
                _nextHistoryLabel = "wipe captions";
                CaptureEdlNow(flush: false);
                RuntimeLog.Info("MERGER", $"{CaptionWipeTag}: the clip list changed; captions and AI Voice were wiped for a fresh start.");
                Controls.FloatingNotice.Show(this, "Captions and AI Voice wiped. Run AI Commentary again in the Speed Editor for a fresh story.", Controls.NoticeKind.Info);
            }
            else
            {
                RuntimeLog.Info("MERGER", $"{CaptionWipeTag}: the clip list change was undone to keep the captions.");
                await StepHistoryAsync(undo: true);
            }
        }
        finally
        {
            _captionGuardPosted = false;
        }
    }
}
