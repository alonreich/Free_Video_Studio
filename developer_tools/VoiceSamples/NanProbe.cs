using System.Text;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.LocalAi.Voice;

namespace FreeVideoStudio.Tools.VoiceSamples;

internal static class NanProbe
{
    public static void Run(OrtRuntime rt, string pack, uint device, KokoroSynthesizer tts, StringBuilder report)
    {
        using var session = rt.CreateSession(Path.Combine(pack, LocalVoicePackManifest.ModelFile), true, out _, device, requireGpu: true);
        foreach (var (voice, text, hint) in new[]
        {
            (NarratorVoice.Female, "Victory Royale! The Chug Splash saved us.", new FreeVideoStudio.Core.Media.CaptionPronunciation("Royale", "ɹɔɪˈæl")),
            (NarratorVoice.Male, "Okay okay okay, go go go, push him now before he heals up again!", new FreeVideoStudio.Core.Media.CaptionPronunciation("x", "x")),
        })
        {
            var v = KokoroVoice.Load(Path.Combine(pack, LocalVoicePackManifest.VoiceFile(voice)));
            string ph = tts.Phonemize(text, [hint]).Phonemes;
            long[] ids = KokoroVocab.Encode(ph, out _);
            var line = new StringBuilder($"{voice} '{ph}' ({ids.Length - 2} tokens): ");
            for (int run = 0; run < 3; run++)
                foreach (int delta in new[] { 0, 1, -1, 2, -2 })
                foreach (float speed in new[] { 1f, 0.99f, 1.01f })
                {
                    var o = session.Run(new[]
                    {
                        OrtTensorInput.Int64(LocalVoicePackManifest.InputIds, ids, 1, ids.Length),
                        OrtTensorInput.Float(LocalVoicePackManifest.InputStyle, v.StyleFor(ids.Length - 2 + delta), 1, KokoroVoice.StyleWidth),
                        OrtTensorInput.Float(LocalVoicePackManifest.InputSpeed, new[] { speed }, 1),
                    }, new[] { LocalVoicePackManifest.OutputWaveform })[LocalVoicePackManifest.OutputWaveform].Data;
                    int bad = o.Count(x => !float.IsFinite(x));
                    line.Append($"r{run} row{delta:+0;-0;0} x{speed:0.00}={(bad == 0 ? "ok" : bad + "nan")} ");
                }
            report.AppendLine(line.ToString());
        }
    }
}
