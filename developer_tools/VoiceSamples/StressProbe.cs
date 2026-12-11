using System.Text;
using FreeVideoStudio.Core.LocalAi.Voice;

namespace FreeVideoStudio.Tools.VoiceSamples;

internal static class StressProbe
{
    public static void Run(KokoroSynthesizer tts, StringBuilder report)
    {
        var cases = new (string Name, string Plain, string BeforeVowel, string WordStart)[]
        {
            ("he", "ˈI dˈɪdᵊnt sˈA hi tˈʊk ðə lˈut.", "ˈI dˈɪdᵊnt sˈA hˈi tˈʊk ðə lˈut.", "ˈI dˈɪdᵊnt sˈA ˈhi tˈʊk ðə lˈut."),
            ("him", "ɪt wʌz nˈɑt hɪm ðˈæt ʃˈʊk.", "ɪt wʌz nˈɑt hˈɪm ðˈæt ʃˈʊk.", "ɪt wʌz nˈɑt ˈhɪm ðˈæt ʃˈʊk."),
            ("the", "ɡɹˈæb ðə lˈut nˈW.", "ɡɹˈæb ðˈi lˈut nˈW.", "ɡɹˈæb ˈði lˈut nˈW."),
        };
        foreach (NarratorVoice voice in Enum.GetValues<NarratorVoice>())
            foreach (var c in cases)
            {
                float[] plain = KokoroSynthesizer.TrimSilence(tts.SpeakPhonemes(c.Plain, voice, 1f), 0.04, 0.12);
                float[] bv = tts.SpeakPhonemes(c.BeforeVowel, voice, 1f);
                float[] ws = tts.SpeakPhonemes(c.WordStart, voice, 1f);
                report.AppendLine($"{voice} '{c.Name}' before-vowel: {Probe.Compare(plain, bv)}");
                report.AppendLine($"{voice} '{c.Name}' word-start:   {Probe.Compare(plain, ws)}");
            }
    }
}
