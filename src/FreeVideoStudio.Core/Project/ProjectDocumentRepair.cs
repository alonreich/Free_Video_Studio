using System;
using System.Collections.Generic;
using System.Linq;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.Core.Project;

public static class ProjectDocumentRepair
{
    public static ProjectDocument Normalize(ProjectDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var repairs = new List<string>();
        var source = document.Source;
        if (!double.IsFinite(source.Fps))
        {
            source = source with { Fps = 0 };
            repairs.Add("The saved video frame rate was invalid and has been reset.");
        }

        double baseSpeed = PlaybackSpeed.Clamp(document.BaseSpeed);
        if (!SameValue(baseSpeed, document.BaseSpeed))
            repairs.Add($"The project speed {Describe(document.BaseSpeed)} was outside {PlaybackSpeed.Min}x–{PlaybackSpeed.Max}x and is now {baseSpeed:0.##}x.");

        var segments = new List<SpeedSegment>(document.Segments.Count);
        int droppedSegments = 0, clampedSegments = 0, clearedZooms = 0;
        foreach (SpeedSegment segment in document.Segments)
        {
            if (!double.IsFinite(segment.StartMs) || !double.IsFinite(segment.EndMs) || segment.EndMs <= segment.StartMs
                || !PlaybackSpeed.TryNormalizeSegment(segment.Speed, out double speed))
            {
                droppedSegments++;
                continue;
            }
            SpeedSegment fixedSegment = segment;
            if (!SameValue(speed, segment.Speed))
            {
                clampedSegments++;
                fixedSegment = fixedSegment with { Speed = speed };
            }
            if (HasBrokenZoom(fixedSegment))
            {
                clearedZooms++;
                fixedSegment = fixedSegment with { ZoomX = null, ZoomY = null, ZoomW = null, ZoomH = null, ZoomStartMs = null, ZoomEndMs = null };
            }
            segments.Add(fixedSegment);
        }
        if (droppedSegments > 0) repairs.Add($"{droppedSegments} speed block(s) with impossible times or speeds were removed.");
        if (clampedSegments > 0) repairs.Add($"{clampedSegments} speed block(s) were set back inside {PlaybackSpeed.Min}x–{PlaybackSpeed.Max}x.");
        if (clearedZooms > 0) repairs.Add($"{clearedZooms} zoom box(es) with an impossible size were cleared.");

        var cuts = document.Cuts.Where(c => double.IsFinite(c.StartSec) && double.IsFinite(c.EndSec) && c.EndSec > c.StartSec).ToList();
        if (cuts.Count != document.Cuts.Count) repairs.Add($"{document.Cuts.Count - cuts.Count} cut(s) that ended before they started were removed.");

        ProjectMerge? merge = document.Merge;
        if (merge is not null)
        {
            double mergeSpeed = PlaybackSpeed.Clamp(merge.BaseSpeed);
            if (!SameValue(mergeSpeed, merge.BaseSpeed))
            {
                repairs.Add($"The merge speed {Describe(merge.BaseSpeed)} was outside {PlaybackSpeed.Min}x–{PlaybackSpeed.Max}x and is now {mergeSpeed:0.##}x.");
                merge = merge with { BaseSpeed = mergeSpeed };
            }
        }

        if (repairs.Count == 0) return document;
        return document with
        {
            Source = source,
            BaseSpeed = baseSpeed,
            Segments = segments,
            Cuts = cuts,
            Merge = merge,
            LoadRepairs = repairs,
        };
    }

    private static bool HasBrokenZoom(SpeedSegment segment)
    {
        bool anyRect = segment.ZoomX.HasValue || segment.ZoomY.HasValue || segment.ZoomW.HasValue || segment.ZoomH.HasValue;
        if (anyRect && (segment.ZoomW is not > 0 || segment.ZoomH is not > 0 || segment.ZoomX is null || segment.ZoomY is null)) return true;
        if (segment.ZoomStartMs is double zs && !double.IsFinite(zs)) return true;
        if (segment.ZoomEndMs is double ze && !double.IsFinite(ze)) return true;
        return false;
    }

    private static bool SameValue(double a, double b) => a.Equals(b) || Math.Abs(a - b) < 1e-9;

    private static string Describe(double value) => double.IsFinite(value) ? $"{value:0.###}x" : "(not a number)";
}
