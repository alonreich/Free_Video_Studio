using System;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Infrastructure;

internal readonly record struct SessionPush(float? Level, bool? Muted)
{
    public bool Any => Level.HasValue || Muted.HasValue;
}

internal readonly record struct MixerChange(int? AppPosition, bool? AppMuted, float? RestoreLevel)
{
    public bool Any => AppPosition.HasValue || AppMuted.HasValue || RestoreLevel.HasValue;
}

internal sealed class SessionVolumeMirror
{
    public const float Epsilon = 0.004f;

    private float _level = -1f;
    private int _muted = -1;
    private int _position = -1;

    public float MirroredLevel => _level;

    public int MirroredPosition => _position;

    public static float LevelFor(int position) => (float)MpvIpcClient.PerceptualGain(position);

    public static int PositionFor(float level) => (int)Math.Round(MpvIpcClient.PositionForGain(level));

    public SessionPush Acquired(float sessionLevel, bool sessionMuted, int appPosition, bool appMuted)
    {
        int position = Math.Clamp(appPosition, 0, 100);
        float want = LevelFor(position);
        _position = position;
        _level = want;
        _muted = appMuted ? 1 : 0;
        return new SessionPush(
            Math.Abs(sessionLevel - want) > Epsilon ? want : null,
            sessionMuted != appMuted ? appMuted : null);
    }

    public SessionPush AppWants(int position, int muted)
    {
        float? level = null;
        bool? mute = null;
        if (position >= 0 && Math.Clamp(position, 0, 100) != _position)
        {
            _position = Math.Clamp(position, 0, 100);
            _level = LevelFor(_position);
            level = _level;
        }
        if (muted >= 0 && muted != _muted)
        {
            _muted = muted;
            mute = muted != 0;
        }
        return new SessionPush(level, mute);
    }

    public MixerChange Read(float sessionLevel, bool sessionMuted, bool voiceCaptureActive)
    {
        if (_level < 0 || _muted < 0) return default;
        int? position = null;
        bool? muted = null;
        float? restore = null;
        if (Math.Abs(sessionLevel - _level) > Epsilon)
        {
            if (voiceCaptureActive && sessionLevel < _level)
                restore = _level;
            else
            {
                _level = sessionLevel;
                int p = PositionFor(sessionLevel);
                if (p != _position) position = p;
                _position = p;
            }
        }
        int m = sessionMuted ? 1 : 0;
        if (m != _muted)
        {
            _muted = m;
            muted = sessionMuted;
        }
        return new MixerChange(position, muted, restore);
    }
}
