using FreeVideoStudio.App.Controls;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.AvRegression.Tests;

[Collection(AvCollection.Name)]
public sealed class S48_MusicFadePreviewTests
{
    private static float[] ReadF32(string path)
    {
        byte[] b = File.ReadAllBytes(path);
        var f = new float[b.Length / 4];
        Buffer.BlockCopy(b, 0, f, 0, f.Length * 4);
        return f;
    }

    private static double Db(float[] s, double fromSec, double toSec, int sr = 48000)
    {
        int a = Math.Clamp((int)(fromSec * sr), 0, s.Length), z = Math.Clamp((int)(toSec * sr), a, s.Length);
        double sum = 0;
        for (int i = a; i < z; i++) sum += s[i] * (double)s[i];
        return 10 * Math.Log10(Math.Max(1e-18, sum / Math.Max(1, z - a)));
    }

    [Fact, Trait("Tier", "Quick")]
    public async Task S48_LiveMusicPreview_FadesInAndCrossfadesOut_ExactlyLikeTheExport()
    {
        string work = Repo.WorkDir("S48");
        string song = Path.Combine(work, "song.wav");
        await Ff.Ffmpeg("-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=8", "-af", "volume=0.3", "-ac", "1", song);

        var tracks = new List<MusicTrack> { new(song, 0, 8), new(song, 0, 8) };
        var (chain, _) = AudioFilterChain.Build(new System.Text.Json.Nodes.JsonObject(), 0, 16, 1.0, false, 0, null, 48000, tracks, 1, 16, "[0:a]");
        string firstSong = chain.Single(c => c.StartsWith("[1:a]", StringComparison.Ordinal) && c.EndsWith("[a_mus_0_pre]", StringComparison.Ordinal));
        string exportRaw = Path.Combine(work, "export.f32");
        await Ff.Ffmpeg("-i", song, "-filter_complex", "[0:a]" + firstSong.Substring("[1:a]".Length), "-map", "[a_mus_0_pre]", "-ac", "1", "-f", "f32le", exportRaw);
        float[] export = ReadF32(exportRaw);

        var plan = MusicBedPlan.Build(new List<MusicBedTrack> { new(song, 8, 0, 0), new(song, 8, 0, 0) }, 16, false, 0);
        string af = MusicBedPreviewPlayer.EnvelopeAf(plan, 0);
        Av.True("the live music preview builds a fade filter for the first song", af.Length > 0);
        float[] preview = await PreviewThroughMpvAsync(song, af, work);

        double exportFull = Db(export, 2.0, 3.5), previewFull = Db(preview, 2.0, 3.5);
        Av.True("EXPORT: the first song fades in from silence", Db(export, 0.0, 0.2) - exportFull < -15, $"{Db(export, 0.0, 0.2) - exportFull:0.0} dB");
        Av.True("PREVIEW: the first song fades in from silence (it used to start at full level)", Db(preview, 0.0, 0.2) - previewFull < -15,
            $"{Db(preview, 0.0, 0.2) - previewFull:0.0} dB");
        foreach (var (name, from, to) in new[] { ("fading in", 0.3, 0.6), ("fading in", 0.9, 1.2), ("crossfading out", 5.0, 5.5), ("crossfading out", 6.5, 7.0), ("crossfading out", 7.2, 7.6) })
        {
            double e = Db(export, from, to) - exportFull, pv = Db(preview, from, to) - previewFull;
            Av.True($"PREVIEW ≠ EXPORT: the song {name} at {from:0.0}–{to:0.0}s sounds the same in the preview", Math.Abs(e - pv) <= 1.0,
                $"export {e:+0.0;-0.0} dB, preview {pv:+0.0;-0.0} dB");
        }
    }

    private static async Task<float[]> PreviewThroughMpvAsync(string input, string af, string work)
    {
        string wav = Path.Combine(work, "preview.wav");
        await using (var p = PlayerRig.Create("music-fade", audioOnly: true, extra: new Dictionary<string, string>
        {
            ["ao"] = "pcm", ["ao-pcm-file"] = wav, ["ao-pcm-waveheader"] = "yes", ["volume"] = "100",
            ["audio-samplerate"] = "48000", ["audio-channels"] = "mono",
        }))
        {
            await p.Cmd(p.Ipc.SetPropertyAsync("af", af), "the preview music fade filter");
            await p.Cmd(p.Ipc.LoadFileAsync(input, 0), "load music");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool Done() => p.Ipc.IsEof || (p.Ipc.Duration > 0 && p.Ipc.CurrentTime >= p.Ipc.Duration - 0.02);
            while (!Done() && sw.ElapsedMilliseconds < 20000) await Task.Delay(50);
            Av.True("the preview music played to its end", Done(), $"stopped at {p.Ipc.CurrentTime:0.00}s");
            await Task.Delay(300);
        }
        string raw = Path.Combine(work, "preview.f32");
        await Ff.Ffmpeg("-i", wav, "-ac", "1", "-ar", "48000", "-f", "f32le", raw);
        return ReadF32(raw);
    }
}
