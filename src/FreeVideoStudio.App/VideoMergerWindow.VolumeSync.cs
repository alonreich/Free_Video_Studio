using System;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App;

public partial class VideoMergerWindow
{
    private void ApplyPreviewPlayersVolume()
    {
        _videoHost?.IpcClient?.ApplyPreviewGainAsync(_musicResult?.VideoVolume ?? 1.0).Forget();
        _freezeSound.SetGameBalance(MergerGameBalance());
        _mergerMusic.ApplyGain();
    }
}
