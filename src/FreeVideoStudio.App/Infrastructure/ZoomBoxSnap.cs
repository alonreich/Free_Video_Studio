using System;
using Avalonia;

namespace FreeVideoStudio.App.Infrastructure;

internal enum ZoomGuideState { Hidden, Near, Snapped }

internal readonly record struct ZoomSnapResult(Rect Box, ZoomGuideState Vertical, ZoomGuideState Horizontal);

internal enum ZoomSide { Left, Right, Top, Bottom }

internal static class ZoomBoxSnap
{
    public const string EdgeSnapTag = "ZOOMSNAP_02";

    internal const double SnapFraction = 0.02;
    internal const double GuideFraction = 0.08;
    internal const double MinSnapPx = 6;

    internal static double SnapDistance(double extent) => Math.Max(MinSnapPx, extent * SnapFraction);

    internal static double GuideDistance(double extent) => Math.Max(SnapDistance(extent) * 2, extent * GuideFraction);

    private static double Nearest(double line, double a, double b, double c)
    {
        double best = line - a;
        if (Math.Abs(line - b) < Math.Abs(best)) best = line - b;
        if (Math.Abs(line - c) < Math.Abs(best)) best = line - c;
        return best;
    }

    internal static (ZoomGuideState Vertical, ZoomGuideState Horizontal) Guides(Rect box, Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return (ZoomGuideState.Hidden, ZoomGuideState.Hidden);
        double cx = bounds.X + bounds.Width / 2.0, cy = bounds.Y + bounds.Height / 2.0;
        double dx = Math.Abs(Nearest(cx, box.Left, box.X + box.Width / 2.0, box.Right));
        double dy = Math.Abs(Nearest(cy, box.Top, box.Y + box.Height / 2.0, box.Bottom));
        ZoomGuideState State(double d, double extent) => d < 0.5 ? ZoomGuideState.Snapped : d <= GuideDistance(extent) ? ZoomGuideState.Near : ZoomGuideState.Hidden;
        return (State(dx, bounds.Width), State(dy, bounds.Height));
    }

    internal static ZoomSnapResult Snap(Rect box, Rect bounds, bool allowSnap)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return new ZoomSnapResult(box, ZoomGuideState.Hidden, ZoomGuideState.Hidden);
        double cx = bounds.X + bounds.Width / 2.0, cy = bounds.Y + bounds.Height / 2.0;
        double shiftX = Nearest(cx, box.Left, box.X + box.Width / 2.0, box.Right);
        double shiftY = Nearest(cy, box.Top, box.Y + box.Height / 2.0, box.Bottom);
        double nx = allowSnap && Math.Abs(shiftX) <= SnapDistance(bounds.Width) ? box.X + shiftX : box.X;
        double ny = allowSnap && Math.Abs(shiftY) <= SnapDistance(bounds.Height) ? box.Y + shiftY : box.Y;
        nx = Math.Clamp(nx, bounds.X, Math.Max(bounds.X, bounds.Right - box.Width));
        ny = Math.Clamp(ny, bounds.Y, Math.Max(bounds.Y, bounds.Bottom - box.Height));
        var snapped = new Rect(nx, ny, box.Width, box.Height);
        var (v, h) = Guides(snapped, bounds);
        return new ZoomSnapResult(snapped, v, h);
    }

    internal static ZoomSnapResult SnapResize(Rect box, Point anchor, double aspect, Rect bounds, bool allowSnap, double minW)
    {
        if (!allowSnap || bounds.Width <= 0 || bounds.Height <= 0 || aspect <= 0 || box.Width <= 0)
        {
            var (gv, gh) = Guides(box, bounds);
            return new ZoomSnapResult(box, gv, gh);
        }
        double cx = bounds.X + bounds.Width / 2.0, cy = bounds.Y + bounds.Height / 2.0;
        int dirX = box.X < anchor.X - 0.5 ? -1 : 1;
        int dirY = box.Y < anchor.Y - 0.5 ? -1 : 1;
        double bestW = box.Width, bestDelta = double.MaxValue;
        void Try(double w, double delta, double limit)
        {
            if (w < minW || w <= 0 || Math.Abs(delta) > limit || Math.Abs(delta) >= Math.Abs(bestDelta)) return;
            bestW = w;
            bestDelta = delta;
        }
        double ox = (cx - anchor.X) * dirX;
        if (ox > 0)
        {
            Try(ox, ox - box.Width, SnapDistance(bounds.Width));
            Try(2 * ox, 2 * ox - box.Width, SnapDistance(bounds.Width));
        }
        double oy = (cy - anchor.Y) * dirY;
        if (oy > 0)
        {
            Try(oy * aspect, oy - box.Height, SnapDistance(bounds.Height));
            Try(2 * oy * aspect, 2 * oy - box.Height, SnapDistance(bounds.Height));
        }
        var result = box;
        if (bestDelta != double.MaxValue)
        {
            double w = bestW, h = bestW / aspect;
            double x = dirX > 0 ? anchor.X : anchor.X - w;
            double y = dirY > 0 ? anchor.Y : anchor.Y - h;
            var candidate = new Rect(x, y, w, h);
            if (candidate.X >= bounds.X - 0.5 && candidate.Y >= bounds.Y - 0.5 && candidate.Right <= bounds.Right + 0.5 && candidate.Bottom <= bounds.Bottom + 0.5)
                result = candidate;
        }
        var (v, hz) = Guides(result, bounds);
        return new ZoomSnapResult(result, v, hz);
    }

    public const string GrabTag = "ZOOMGRAB_01";

    internal static Rect ResizeFromSide(Rect start, ZoomSide side, Point p, Rect bounds, double aspect, double minW)
    {
        if (aspect <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return start;
        if (side is ZoomSide.Left or ZoomSide.Right)
        {
            double anchorX = side == ZoomSide.Right ? start.X : start.Right;
            double cy = start.Y + start.Height / 2.0;
            double maxW = side == ZoomSide.Right ? bounds.Right - anchorX : anchorX - bounds.X;
            maxW = Math.Min(maxW, 2.0 * Math.Min(cy - bounds.Y, bounds.Bottom - cy) * aspect);
            if (maxW <= 0) return start;
            double w = side == ZoomSide.Right ? p.X - anchorX : anchorX - p.X;
            w = Math.Clamp(w, Math.Min(minW, maxW), maxW);
            double h = w / aspect;
            return new Rect(side == ZoomSide.Right ? anchorX : anchorX - w, cy - h / 2.0, w, h);
        }
        double anchorY = side == ZoomSide.Bottom ? start.Y : start.Bottom;
        double cx = start.X + start.Width / 2.0;
        double maxH = side == ZoomSide.Bottom ? bounds.Bottom - anchorY : anchorY - bounds.Y;
        maxH = Math.Min(maxH, 2.0 * Math.Min(cx - bounds.X, bounds.Right - cx) / aspect);
        if (maxH <= 0) return start;
        double hh = side == ZoomSide.Bottom ? p.Y - anchorY : anchorY - p.Y;
        hh = Math.Clamp(hh, Math.Min(minW / aspect, maxH), maxH);
        double ww = hh * aspect;
        return new Rect(cx - ww / 2.0, side == ZoomSide.Bottom ? anchorY : anchorY - hh, ww, hh);
    }

    internal static Rect Nudge(Rect box, Rect bounds, double dx, double dy)
    {
        double x = Math.Clamp(box.X + dx, bounds.X, Math.Max(bounds.X, bounds.Right - box.Width));
        double y = Math.Clamp(box.Y + dy, bounds.Y, Math.Max(bounds.Y, bounds.Bottom - box.Height));
        return new Rect(x, y, box.Width, box.Height);
    }

    internal static Rect ScaleAroundCentre(Rect box, Rect bounds, double factor, double aspect, double minW)
    {
        if (aspect <= 0 || factor <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return box;
        double maxW = Math.Min(bounds.Width, bounds.Height * aspect);
        double w = Math.Clamp(box.Width * factor, Math.Min(minW, maxW), maxW);
        double h = w / aspect;
        double cx = box.X + box.Width / 2.0, cy = box.Y + box.Height / 2.0;
        return Nudge(new Rect(cx - w / 2.0, cy - h / 2.0, w, h), bounds, 0, 0);
    }
}
