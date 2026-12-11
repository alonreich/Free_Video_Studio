using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class MergeVoiceTests
{
    private static VoiceOverTake Narration(string path, double startSec, double seconds = 1.0) =>
        new(path, startSec, 0, seconds, GameDip: VoiceDuck.NarrationGameDip, Spans: [new SpeechSpan(0, seconds)]);

    [Fact]
    public void VoiceIsDelayedToItsOutputTime_AndOnlyTheGameDips()
    {
        var (filters, voice, game) = MergerWorker.MergeNarrationFilters(Narration("v.wav", 2.5), 7, "[a_concat_sync]");
        string all = string.Join(";", filters);
        Assert.StartsWith("[7:a]", filters[0]);
        Assert.Contains("adelay=2500|2500[vo_narration]", filters[0]);
        Assert.Equal("[vo_narration]", voice);
        Assert.Equal("[a_narration_dip]", game);
        Assert.Contains("[a_concat_sync]", all);
    }

    [Fact]
    public void ATakeThatStartsBeforeZero_IsTrimmedNotShifted()
    {
        var (filters, _, _) = MergerWorker.MergeNarrationFilters(Narration("v.wav", -0.4), 3, "[a0]");
        Assert.Contains("atrim=start=0.400", filters[0]);
        Assert.Contains("adelay=0|0", filters[0]);
    }

    [Fact]
    public void CaptionsAreMappedToOutputTime_ForTheVoice()
    {
        var track = new CaptionTrack(Voice: CaptionVoice.Female, Lines: [new CaptionLine(1, 4, 6, "Let's go.")]);
        var mapped = MergerWorker.MapCaptionTrackForExport(track, null, 2.0, out _);
        Assert.Equal(2.0, mapped.Lines![0].SourceStartSec, 3);
        Assert.Equal(3.0, mapped.Lines[0].SourceEndSec, 3);
        Assert.Equal(CaptionVoice.Female, mapped.Voice);
    }

    [MediaFact]
    public void FfmpegAcceptsTheMix_VoiceLandsOnTime_AndTheGameDips()
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "MergeVoice_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string voice = Path.Combine(dir, "voice.wav");
        Run("-f", "lavfi", "-i", "sine=frequency=1200:sample_rate=24000:duration=1", "-ac", "1", voice);
        var take = Narration(voice, 2.0);
        var (filters, voiceLabel, gameLabel) = MergerWorker.MergeNarrationFilters(take, 1, "[game]");
        string graph = "[0:a]aformat=sample_fmts=fltp:channel_layouts=stereo:sample_rates=48000[game];" + string.Join(";", filters) +
                       $";{gameLabel}{voiceLabel}amix=inputs=2:duration=first:dropout_transition=0:normalize=0[out]";
        string raw = Path.Combine(dir, "out.f32");
        Run("-f", "lavfi", "-i", "sine=frequency=300:sample_rate=48000:duration=5", "-i", voice,
            "-filter_complex", graph, "-map", "[out]", "-ac", "1", "-f", "f32le", raw);
        byte[] bytes = File.ReadAllBytes(raw);
        var s = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, s, 0, bytes.Length);
        double Rms(double from, double to) => Math.Sqrt(s.Skip((int)(from * 48000)).Take((int)((to - from) * 48000)).Average(x => (double)x * x));
        double before = Rms(0.5, 1.0), during = Rms(2.3, 2.7), after = Rms(4.0, 4.5);
        Assert.True(during > before * 1.2, $"voice not heard at 2 s: before {before:0.000}, during {during:0.000}");
        Assert.InRange(after / before, 0.9, 1.1);
        Assert.Equal(5.0, s.Length / 48000.0, 1);
    }

    internal static double LastNarrationSampleInDialogueMix(string work, string dialogue, VoiceOverTake take)
    {
        var (filters, voice, game) = MergerWorker.MergeNarrationFilters(take, 1, "[game]");
        string graph = "[0:a]adelay=3350,pan=stereo|FL=c0|FR=0*c0,apad=whole_dur=6[game];" + string.Join(";", filters)
            + $";{game}{voice}amix=inputs=2:duration=first:dropout_transition=0:normalize=0,pan=mono|c0=FR[out]";
        string raw = Path.Combine(work, Path.GetFileNameWithoutExtension(take.Path) + "-export-right.f32");
        Run("-i", dialogue, "-i", take.Path, "-filter_complex", graph, "-map", "[out]", "-ar", "48000", "-t", "6", "-f", "f32le", raw);
        var bytes = File.ReadAllBytes(raw);
        var pcm = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, pcm, 0, bytes.Length);
        return (Array.FindLastIndex(pcm, x => Math.Abs(x) >= 0.001) + 1) / 48000.0;
    }
    private static void Run(params string[] args)
    {
        var psi = new ProcessStartInfo(MediaFactAttribute.Ffmpeg!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string a in new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, err.GetAwaiter().GetResult());
    }
}
