using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Services;

public static class CommentarySound
{
    public const string Tag = "AISOUNDGAP_01";
    public const int Rate = 8000;
    public const double FrameSec = 0.05;
    public const double AboveFloorDb = 10.0;
    public const double SilenceDb = -60.0;
    public const double FloorPercentile = 0.10;
    public const double BridgeSec = 0.35;
    public const double MinSpanSec = 0.08;

    private static readonly AsyncLocal<Func<string, double, double, CancellationToken, Task<SoundEvidence>>?> Probe = new();

    internal static Func<string, double, double, CancellationToken, Task<SoundEvidence>>? ProbeForTests { get => Probe.Value; set => Probe.Value = value; }

    public static IReadOnlyList<TimeSpanSec> Detect(ReadOnlySpan<float> samples, int rate)
    {
        int frame = Math.Max(1, (int)Math.Round(FrameSec * rate));
        int frames = samples.Length / frame;
        if (frames == 0) return Array.Empty<TimeSpanSec>();
        var db = new double[frames];
        for (int f = 0; f < frames; f++)
        {
            double sum = 0;
            for (int i = f * frame; i < (f + 1) * frame; i++) sum += samples[i] * (double)samples[i];
            db[f] = 10 * Math.Log10(sum / frame + 1e-12);
        }
        var sorted = db.OrderBy(x => x).ToArray();
        double floor = sorted[(int)Math.Floor(FloorPercentile * (sorted.Length - 1))];
        double threshold = Math.Max(floor + AboveFloorDb, SilenceDb);
        var spans = new List<TimeSpanSec>();
        for (int f = 0; f < frames; f++)
        {
            if (db[f] < threshold) continue;
            int g = f;
            while (g + 1 < frames && db[g + 1] >= threshold) g++;
            spans.Add(new TimeSpanSec(f * FrameSec, (g + 1) * FrameSec));
            f = g;
        }
        return MergeSpans(spans, BridgeSec).Where(s => s.Length >= MinSpanSec - 1e-9).ToList();
    }

    internal static IReadOnlyList<TimeSpanSec> SpeechSpans(ReadOnlySpan<float> samples, IReadOnlyList<TimeSpanSec> active)
    {
        int frame = (int)(Rate * FrameSec);
        var voiced = new List<TimeSpanSec>();
        foreach (var span in active)
        {
            int begin = (int)Math.Round(span.Start * Rate);
            int end = Math.Min(samples.Length, (int)Math.Round(span.End * Rate));
            for (int i = begin; i + frame <= end; i += frame)
            {
                var block = samples.Slice(i, frame);
                if (!HasPitch(block)) continue;
                voiced.Add(new TimeSpanSec(Math.Max(span.Start, i / (double)Rate - 0.15),
                    Math.Min(span.End, (i + frame) / (double)Rate + 0.2)));
            }
        }
        return MergeSpans(voiced, BridgeSec);
    }

    private static bool HasPitch(ReadOnlySpan<float> block)
    {
        for (int lag = Rate / 400; lag <= Rate / 75; lag++)
        {
            double xy = 0, xx = 0, yy = 0;
            for (int i = lag; i < block.Length; i++)
            {
                double x = block[i], y = block[i - lag];
                xy += x * y;
                xx += x * x;
                yy += y * y;
            }
            if (xx + yy > block.Length * 1e-6 && 2 * xy > 0.55 * (xx + yy)) return true;
        }
        return false;
    }

    public static IReadOnlyList<TimeSpanSec> MergeSpans(IEnumerable<TimeSpanSec> spans, double bridgeSec)
    {
        var merged = new List<TimeSpanSec>();
        foreach (var s in spans.Where(s => s.End > s.Start).OrderBy(s => s.Start))
        {
            if (merged.Count > 0 && s.Start - merged[^1].End <= bridgeSec)
                merged[^1] = new TimeSpanSec(merged[^1].Start, Math.Max(merged[^1].End, s.End));
            else merged.Add(s);
        }
        return merged;
    }

    public static SoundEvidence Shift(SoundEvidence e, double bySec)
    {
        TimeSpanSec ShiftOne(TimeSpanSec s) => new(s.Start + bySec, s.End + bySec);
        return e with { Protected = e.Protected.Select(ShiftOne).ToList(), LikelySpeech = e.LikelySpeech?.Select(ShiftOne).ToList() };
    }

    public static string? DescribeForPrompt(SoundEvidence e, double partStartAbs, double partEndAbs)
    {
        var ci = CultureInfo.InvariantCulture;
        switch (e.Source)
        {
            case SoundEvidenceSource.NoSoundTrack:
                return "This clip has no sound track.";
            case SoundEvidenceSource.Unknown:
                return "Nobody could check this clip's sound, so you cannot know where people talk. Keep lines short and right after the moment they describe.";
            case SoundEvidenceSource.Measured:
                var here = e.Protected.Where(s => s.End > partStartAbs && s.Start < partEndAbs)
                    .Select(s => Math.Max(0, s.Start - partStartAbs).ToString("0.0", ci) + "–" + (Math.Min(partEndAbs, s.End) - partStartAbs).ToString("0.0", ci) + " s").ToList();
                return here.Count == 0
                    ? "The sound check on this computer (you cannot hear it) found no distinct sound above the background. Quiet speech can be masked by steady noise."
                    : "A sound check on this computer (you cannot hear it) found talking or sounds that may matter at: " + string.Join(", ", here)
                      + ". It cannot tell speech from noise, so treat these as likely talking and keep every line out of them.";
            default:
                return null;
        }
    }

    public static SoundEvidenceSource Classify(int exitCode, string? stderr, bool outputExists, long bytes)
    {
        if (exitCode != 0)
            return (stderr ?? string.Empty).Contains("does not contain any stream", StringComparison.OrdinalIgnoreCase)
                ? SoundEvidenceSource.NoSoundTrack
                : SoundEvidenceSource.Unknown;
        if (!outputExists) return SoundEvidenceSource.Unknown;
        return bytes < 2 ? SoundEvidenceSource.NoSoundTrack : SoundEvidenceSource.Measured;
    }

    public const string UnknownSoundNote = "The sound could not be checked this time, so some captions may cover talking.";

    public static async Task<SoundEvidence> MeasureAsync(string videoPath, double startSec, double durationSec, CancellationToken ct)
    {
        if (ProbeForTests != null) return await ProbeForTests(videoPath, startSec, durationSec, ct).ConfigureAwait(false);
        if (CommentaryService.FrameSamplerForTests != null) return new SoundEvidence(Array.Empty<TimeSpanSec>(), SoundEvidenceSource.NoSoundTrack);
        string dir = ApplicationPaths.CreateDefault().TempDirectory;
        Directory.CreateDirectory(dir);
        string raw = Path.Combine(dir, $"ai_sound_{Guid.NewGuid():N}.raw");
        var ci = CultureInfo.InvariantCulture;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = BinaryPathResolver.Resolve("ffmpeg.exe", "backend", "binaries"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string a in new[] { "-v", "error", "-y", "-ss", Math.Max(0, startSec).ToString("0.000", ci), "-t", Math.Max(0.1, durationSec).ToString("0.000", ci),
                         "-i", videoPath, "-map", "0:a:0?", "-vn", "-ac", "1", "-ar", Rate.ToString(ci), "-af", "highpass=f=200,lowpass=f=4000", "-f", "s16le", raw })
                psi.ArgumentList.Add(a);
            var (exit, _, err) = await AsyncProcessRunner.RunAsync(psi, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            bool exists = File.Exists(raw);
            byte[] b = exit == 0 && exists ? await File.ReadAllBytesAsync(raw, ct).ConfigureAwait(false) : Array.Empty<byte>();
            var source = Classify(exit, err, exists, b.Length);
            if (source != SoundEvidenceSource.Measured) return new SoundEvidence(Array.Empty<TimeSpanSec>(), source);
            var s = new float[b.Length / 2];
            for (int i = 0; i < s.Length; i++) s[i] = BitConverter.ToInt16(b, i * 2) / 32768f;
            var active = Detect(s, Rate);
            return new SoundEvidence(active, SoundEvidenceSource.Measured) { LikelySpeech = SpeechSpans(s, active) };
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            RuntimeLog.Swallowed(ex);
            return SoundEvidence.Unknown;
        }
        finally
        {
            try { if (File.Exists(raw)) File.Delete(raw); }
            catch (Exception ex) { RuntimeLog.Swallowed(ex); }
        }
    }
}
