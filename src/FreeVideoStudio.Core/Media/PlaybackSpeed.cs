using System;

namespace FreeVideoStudio.Core.Media;

public static class PlaybackSpeed
{
    public const double Min = 0.1;
    public const double Max = 4.0;
    public const double Normal = 1.0;
    public const double Freeze = 0.0;
    public const double FreezeTolerance = 0.001;

    public static bool IsFreeze(double speed) => Math.Abs(speed) < FreezeTolerance;

    public static double Clamp(double speed) => double.IsFinite(speed) ? Math.Clamp(speed, Min, Max) : Normal;

    public static double UsableOrNormal(double speed) => double.IsFinite(speed) && speed >= Min - 1e-9 ? speed : Normal;

    public static bool TryNormalizeSegment(double speed, out double normalized)
    {
        if (!double.IsFinite(speed) || speed < -FreezeTolerance)
        {
            normalized = Normal;
            return false;
        }
        normalized = IsFreeze(speed) ? Freeze : Math.Clamp(speed, Min, Max);
        return true;
    }
}
