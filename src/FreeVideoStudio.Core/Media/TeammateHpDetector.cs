using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.Core.Media;

public enum TeammatePresence
{
    Unsure,
    Found,
    Solo,
}

public readonly record struct ScanBox(int X, int Y, int Width, int Height);

public static class TeammateHpDetector
{
    public const string Tag = "TEAMAUTO_01";

    public const int FrameCount = 8;
    public const int AnalysisWidth = 640;
    public const int AnalysisHeight = 360;
    public const int MinFrames = 5;

    public const double StableStd = 10.0;
    public const double EdgeStrength = 24.0;
    public const double StaticSceneRatio = 0.70;
    public const double FoundRatio = 0.06;
    public const double SoloRatio = 0.015;
    public const double FoundMarginOverReference = 0.03;

    public static TeammatePresence Classify(IReadOnlyList<byte[]> frames, int width, int height, ScanBox team, ScanBox reference)
    {
        if (frames == null || frames.Count < MinFrames || width <= 2 || height <= 2) return TeammatePresence.Unsure;
        foreach (byte[] f in frames)
            if (f == null || f.Length < width * height) return TeammatePresence.Unsure;

        ScanBox t = Clamp(team, width, height);
        ScanBox r = Clamp(reference, width, height);
        if (t.Width < 4 || t.Height < 4 || r.Width < 4 || r.Height < 4) return TeammatePresence.Unsure;

        var (teamStable, teamStableEdge) = Measure(frames, width, t);
        var (refStable, refStableEdge) = Measure(frames, width, r);

        if (refStable >= StaticSceneRatio) return TeammatePresence.Unsure;
        if (teamStableEdge >= FoundRatio && teamStableEdge >= refStableEdge + FoundMarginOverReference) return TeammatePresence.Found;
        if (teamStableEdge <= SoloRatio && teamStable < StaticSceneRatio) return TeammatePresence.Solo;
        return TeammatePresence.Unsure;
    }

    public static ScanBox ToAnalysis(ScanBox source, int sourceWidth, int sourceHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0) return default;
        double sx = AnalysisWidth / (double)sourceWidth, sy = AnalysisHeight / (double)sourceHeight;
        int x = (int)Math.Floor(source.X * sx), y = (int)Math.Floor(source.Y * sy);
        int x2 = (int)Math.Ceiling((source.X + source.Width) * sx), y2 = (int)Math.Ceiling((source.Y + source.Height) * sy);
        return Clamp(new ScanBox(x, y, x2 - x, y2 - y), AnalysisWidth, AnalysisHeight);
    }

    public static ScanBox ReferenceBox => new(AnalysisWidth * 3 / 10, AnalysisHeight * 3 / 10, AnalysisWidth * 4 / 10, AnalysisHeight * 4 / 10);

    public static IReadOnlyList<double> SampleTimes(double durationSec)
    {
        var list = new List<double>(FrameCount);
        if (durationSec <= 0) return list;
        for (int i = 0; i < FrameCount; i++)
            list.Add(durationSec * (0.08 + 0.84 * i / (FrameCount - 1)));
        return list;
    }

    public static async Task<TeammatePresence> DetectAsync(
        string ffmpegPath, string videoPath, double durationSec, ScanBox teamSourceBox, int sourceWidth, int sourceHeight, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath) || !File.Exists(videoPath)) return TeammatePresence.Unsure;
        ScanBox team = ToAnalysis(teamSourceBox, sourceWidth, sourceHeight);
        if (team.Width < 4 || team.Height < 4) return TeammatePresence.Unsure;

        var frames = new List<byte[]>(FrameCount);
        foreach (double t in SampleTimes(durationSec))
        {
            ct.ThrowIfCancellationRequested();
            byte[]? frame = await GrabGrayFrameAsync(ffmpegPath, videoPath, t, ct).ConfigureAwait(false);
            if (frame != null) frames.Add(frame);
        }
        var result = Classify(frames, AnalysisWidth, AnalysisHeight, team, ReferenceBox);
        CoreLogger.Info("HUD", $"{Tag}: {frames.Count} frame(s) checked in the teammates box -> {result}.");
        return result;
    }

    private static async Task<byte[]?> GrabGrayFrameAsync(string ffmpegPath, string videoPath, double atSec, CancellationToken ct)
    {
        var ci = CultureInfo.InvariantCulture;
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string a in new[]
        {
            "-hide_banner", "-loglevel", "error", "-ss", atSec.ToString("0.###", ci), "-i", videoPath,
            "-frames:v", "1", "-an", "-sn", "-dn",
            "-vf", $"scale={AnalysisWidth.ToString(ci)}:{AnalysisHeight.ToString(ci)}:flags=area",
            "-f", "rawvideo", "-pix_fmt", "gray", "-",
        }) psi.ArgumentList.Add(a);

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process == null) return null;
            try { ChildProcessTracker.AddProcess(process); } catch (Exception ex) { CoreLogger.Swallowed(ex); }
            _ = process.StandardError.ReadToEndAsync(ct);
            int size = AnalysisWidth * AnalysisHeight;
            var buffer = new byte[size];
            int have = 0;
            Stream pipe = process.StandardOutput.BaseStream;
            while (have < size)
            {
                int read = await pipe.ReadAsync(buffer.AsMemory(have, size - have), ct).ConfigureAwait(false);
                if (read <= 0) break;
                have += read;
            }
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return have == size ? buffer : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            CoreLogger.Swallowed(ex);
            return null;
        }
        finally
        {
            if (process != null)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception ex) { CoreLogger.Swallowed(ex); }
                process.Dispose();
            }
        }
    }

    private static (double stable, double stableEdge) Measure(IReadOnlyList<byte[]> frames, int width, ScanBox box)
    {
        int n = frames.Count;
        int count = 0, stable = 0, stableEdge = 0;
        var mean = new double[box.Width * box.Height];
        var steady = new bool[box.Width * box.Height];
        for (int y = 0; y < box.Height; y++)
            for (int x = 0; x < box.Width; x++)
            {
                int p = (box.Y + y) * width + box.X + x;
                double sum = 0, sq = 0;
                for (int f = 0; f < n; f++) { double v = frames[f][p]; sum += v; sq += v * v; }
                double m = sum / n;
                mean[y * box.Width + x] = m;
                steady[y * box.Width + x] = Math.Sqrt(Math.Max(0, sq / n - m * m)) < StableStd;
            }
        for (int y = 1; y < box.Height - 1; y++)
            for (int x = 1; x < box.Width - 1; x++)
            {
                int i = y * box.Width + x;
                count++;
                if (!steady[i]) continue;
                stable++;
                double gx = Math.Abs(mean[i + 1] - mean[i - 1]);
                double gy = Math.Abs(mean[i + box.Width] - mean[i - box.Width]);
                if (gx + gy >= EdgeStrength) stableEdge++;
            }
        return count == 0 ? (0, 0) : (stable / (double)count, stableEdge / (double)count);
    }

    private static ScanBox Clamp(ScanBox b, int width, int height)
    {
        int x = Math.Clamp(b.X, 0, width), y = Math.Clamp(b.Y, 0, height);
        int x2 = Math.Clamp(b.X + b.Width, x, width), y2 = Math.Clamp(b.Y + b.Height, y, height);
        return new ScanBox(x, y, x2 - x, y2 - y);
    }
}
