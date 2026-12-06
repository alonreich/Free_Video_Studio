using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.AvRegression.Tests;

[Collection(AvCollection.Name)]
public sealed class S49_SoundLikeVlcTests
{
    private const double ToleranceDb = 0.5;

    private static float[] ReadF32(string path)
    {
        byte[] b = File.ReadAllBytes(path);
        var f = new float[b.Length / 4];
        Buffer.BlockCopy(b, 0, f, 0, f.Length * 4);
        return f;
    }

    private static double Db(float[] s, int skip)
    {
        double sum = 0;
        int n = 0;
        for (int i = Math.Min(skip, s.Length); i < s.Length; i++) { sum += s[i] * (double)s[i]; n++; }
        return 10 * Math.Log10(Math.Max(1e-18, sum / Math.Max(1, n)));
    }

    private static async Task<double> StereoDbAsync(string work, string tag, params string[] input)
    {
        string raw = Path.Combine(work, tag + ".f32");
        await Ff.Ffmpeg(input.Concat(new[] { "-ac", "2", "-ar", "48000", "-f", "f32le", raw }).ToArray());
        return Db(ReadF32(raw), 48000);
    }

    private static async Task<double> PreviewDbAsync(string input, string work, string tag)
    {
        string wav = Path.Combine(work, tag + "-preview.wav");
        await using (var p = PlayerRig.Create("vlc-" + tag, audioOnly: true, extra: new Dictionary<string, string>
        {
            ["ao"] = "pcm", ["ao-pcm-file"] = wav, ["ao-pcm-waveheader"] = "yes", ["volume"] = "100",
            ["audio-samplerate"] = "48000", ["audio-channels"] = "stereo",
        }))
        {
            await p.Cmd(p.Ipc.LoadFileAsync(input, 0), "load " + tag);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool Done() => p.Ipc.IsEof || (p.Ipc.Duration > 0 && p.Ipc.CurrentTime >= p.Ipc.Duration - 0.02);
            while (!Done() && sw.ElapsedMilliseconds < 20000) await Task.Delay(50);
            Av.True($"the {tag} preview played to its end", Done(), $"stopped at {p.Ipc.CurrentTime:0.00}s");
            await Task.Delay(300);
        }
        return await StereoDbAsync(work, tag + "-preview", "-i", wav);
    }

    [Fact, Trait("Tier", "Quick")]
    public async Task S49_MonoSound_PlaysAndExportsAtItsOwnLevel_LikeVlc()
    {
        string work = Repo.WorkDir("S49-mono");
        string mono = Path.Combine(work, "mono.wav");
        await Ff.Ffmpeg("-f", "lavfi", "-i", "sine=frequency=1000:sample_rate=48000:duration=4", "-af", "volume=0.25", "-ac", "1", mono);

        double vlc = await StereoDbAsync(work, "vlc", "-i", mono, "-af", "pan=stereo|c0=c0|c1=c0");
        double preview = await PreviewDbAsync(mono, work, "mono");
        string label = AudioLayout.Input("[0:a]", 1, "[a_src_layout]", out string? layout);
        Av.True("the export graph converts a mono source before mixing", layout != null && label == "[a_src_layout]", layout ?? "no layout filter");
        double export = await StereoDbAsync(work, "export", "-i", mono, "-filter_complex", $"{layout};{label}anull[out]", "-map", "[out]");

        Av.True("PREVIEW: a mono video plays on both speakers at its own level, like VLC (it used to be 3 dB quieter)",
            Math.Abs(preview - vlc) <= ToleranceDb, $"preview {preview:0.00} dB, VLC-style {vlc:0.00} dB");
        Av.True("EXPORT: a mono video is exported at the level VLC plays it", Math.Abs(export - vlc) <= ToleranceDb,
            $"export {export:0.00} dB, VLC-style {vlc:0.00} dB");

        string stereo = Path.Combine(work, "dual.wav");
        await Ff.Ffmpeg("-i", mono, "-af", "pan=stereo|c0=c0|c1=c0", stereo);
        var monoReading = await AudioLoudnessProbe.MeasureAsync(Repo.Ffmpeg, mono);
        var stereoReading = await AudioLoudnessProbe.MeasureAsync(Repo.Ffmpeg, stereo);
        Av.True("the loudness meter reads a mono video as loud as it plays (memes and freezes are matched to it)",
            monoReading != null && stereoReading != null && Math.Abs(monoReading.IntegratedLufs - stereoReading.IntegratedLufs) <= 0.2,
            $"mono {monoReading?.IntegratedLufs:0.00} LUFS, same sound on both speakers {stereoReading?.IntegratedLufs:0.00} LUFS");
    }

    [Fact, Trait("Tier", "Quick")]
    public async Task S49_SurroundSound_ExportsTheSameMixdownThePreviewAndVlcPlay()
    {
        string work = Repo.WorkDir("S49-surround");
        string surround = Path.Combine(work, "surround.wav");
        await Ff.Ffmpeg("-f", "lavfi", "-i", "sine=frequency=500:sample_rate=48000:duration=4",
            "-f", "lavfi", "-i", "sine=frequency=700:sample_rate=48000:duration=4",
            "-f", "lavfi", "-i", "sine=frequency=900:sample_rate=48000:duration=4",
            "-filter_complex", "[0:a]volume=0.2[fl];[1:a]volume=0.2[fr];[2:a]volume=0.3[fc];[0:a]volume=0[lfe];[1:a]volume=0.1[bl];[2:a]volume=0.1[br];" +
                               "[fl][fr][fc][lfe][bl][br]join=inputs=6:channel_layout=5.1[out]", "-map", "[out]", surround);

        double preview = await PreviewDbAsync(surround, work, "surround");
        double export = await StereoDbAsync(work, "export", "-i", surround, "-filter_complex", $"[0:a]{AudioLayout.ToStereo(6)}[out]", "-map", "[out]");
        Av.True("a 5.1 video exports with the same stereo mix-down the preview plays", Math.Abs(preview - export) <= ToleranceDb,
            $"preview {preview:0.00} dB, export {export:0.00} dB");
    }

    [Fact, Trait("Tier", "Quick")]
    public async Task S49_ChosenSoundTrack_IsTheOnePlayedMeasuredAndExported()
    {
        string work = Repo.WorkDir("S49-tracks");
        string file = Path.Combine(work, "two-tracks.mka");
        await Ff.Ffmpeg("-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=4",
            "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000:duration=4",
            "-filter_complex", "[0:a]volume=0.02,aformat=channel_layouts=stereo[q];[1:a]volume=0.4,aformat=channel_layouts=stereo[l]",
            "-map", "[q]", "-map", "[l]", "-c:a", "pcm_s16le", file);

        var streams = await new MediaProber(Repo.Ffprobe, file).GetAudioStreamsAsync();
        Av.True("both sound tracks are found", streams.Count == 2, $"{streams.Count} track(s)");

        double quiet = await StereoDbAsync(work, "quiet", "-i", file, "-map", "0:a:0");
        double loud = await StereoDbAsync(work, "loud", "-i", file, "-map", "0:a:1");
        try
        {
            AudioTrackChoice.Set(file, 1);
            double preview = await PreviewDbAsync(file, work, "track2");
            Av.True("PREVIEW: the player plays the chosen second track", Math.Abs(preview - loud) <= ToleranceDb,
                $"preview {preview:0.00} dB, track 2 {loud:0.00} dB, track 1 {quiet:0.00} dB");

            string label = AudioTrackChoice.FilterInput(0, AudioTrackChoice.Resolve(file, streams), streams.Count);
            double export = await StereoDbAsync(work, "export", "-i", file, "-filter_complex", $"{label}anull[out]", "-map", "[out]");
            Av.True("EXPORT: the export uses the chosen second track", Math.Abs(export - loud) <= ToleranceDb,
                $"export {export:0.00} dB via {label}, track 2 {loud:0.00} dB");

            var chosenReading = await AudioLoudnessProbe.MeasureAsync(Repo.Ffmpeg, file);
            var firstReading = await AudioLoudnessProbe.MeasureAsync(Repo.Ffmpeg, file, audioTrack: 0);
            Av.True("the loudness meter measures the chosen track, not the first one",
                chosenReading != null && firstReading != null && chosenReading.IntegratedLufs - firstReading.IntegratedLufs > 20,
                $"chosen {chosenReading?.IntegratedLufs:0.00} LUFS, first {firstReading?.IntegratedLufs:0.00} LUFS");
        }
        finally
        {
            AudioTrackChoice.Set(file, null);
        }
    }
}
