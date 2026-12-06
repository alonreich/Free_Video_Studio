using System;

namespace FreeVideoStudio.App.Infrastructure;

public sealed class SnapCue
{
    private readonly Action _play;
    private bool _snapped;

    public SnapCue(Action? play = null) => _play = play ?? UiSoundEffect.PlaySnap;

    public void Update(bool snapped)
    {
        if (snapped && !_snapped) _play();
        _snapped = snapped;
    }
}
