using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public sealed record SpokenLine(float[] Samples, PhonemizedText Phonemes, double Seconds)
{
    public const int SampleRate = KokoroVoice.SampleRate;
}

public sealed class VoiceLineException : Exception
{
    public VoiceLineException(string message) : base(message) { }
}

public sealed class KokoroSynthesizer : IDisposable
{
    public const string NonFiniteTag = "VOICENAN_01";

    public const float RetrySpeedNudge = 0.99f;
    public static readonly (int StyleRowDelta, float SpeedNudge)[] Retries = [(1, 1f), (-1, 1f), (2, 1f), (0, RetrySpeedNudge)];

    public const float MinSpeed = 0.8f;
    public const float MaxSpeed = 1.25f;
    public const double GapBetweenPartsSec = 0.12;

    public const string DeliveryTag = "VOICEDELIVERY_01";
    public const double EllipsisPauseSec = 0.35;
    public const double DashPauseSec = 0.25;
    public const double LeadPadSec = 0.04;
    public const double TailPadSec = 0.12;
    public const double SilenceBelowPeakDb = 50;

    public static double PauseFor(char mark) => mark switch
    {
        '…' => EllipsisPauseSec,
        '—' => DashPauseSec,
        _ => 0,
    };

    private readonly OrtSession _session;
    private readonly Dictionary<NarratorVoice, KokoroVoice> _voices = new();
    private readonly EnglishG2P _g2p;

    public bool OnGpu { get; }

    public KokoroSynthesizer(OrtRuntime runtime, string folder, uint gpuDeviceId, IReadOnlyDictionary<string, string>? userDictionary = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var lexicon = PronunciationLexicon.LoadFiles(new[]
        {
            Path.Combine(folder, LocalVoicePackManifest.LexiconGoldFile),
            Path.Combine(folder, LocalVoicePackManifest.LexiconSilverFile),
        });
        foreach (NarratorVoice v in Enum.GetValues<NarratorVoice>())
            _voices[v] = KokoroVoice.Load(Path.Combine(folder, LocalVoicePackManifest.VoiceFile(v)));
        _g2p = new EnglishG2P(lexicon, userDictionary);
        _session = runtime.CreateSession(Path.Combine(folder, LocalVoicePackManifest.ModelFile), preferGpu: true, out bool onGpu, gpuDeviceId, requireGpu: true);
        OnGpu = onGpu;
    }

    public PhonemizedText Phonemize(string text, IReadOnlyList<Media.CaptionPronunciation>? hints = null, IReadOnlyList<string>? emphasis = null)
        => _g2p.Phonemize(text, hints, emphasis);

    public SpokenLine Speak(string text, NarratorVoice voice, float speed = 1f, IReadOnlyList<Media.CaptionPronunciation>? hints = null,
        IReadOnlyList<string>? emphasis = null, CancellationToken ct = default)
    {
        PhonemizedText phonemes = _g2p.Phonemize(text, hints, emphasis);
        float[] samples = SpeakPhonemes(phonemes.Phonemes, voice, speed, ct);
        return new SpokenLine(samples, phonemes, samples.Length / (double)SpokenLine.SampleRate);
    }

    public float[] SpeakPhonemes(string phonemes, NarratorVoice voice, float speed, CancellationToken ct = default)
    {
        if (!float.IsFinite(speed)) speed = 1f;
        speed = Math.Clamp(speed, MinSpeed, MaxSpeed);
        var segments = PauseSegments(phonemes);
        if (segments.Count == 0) return Array.Empty<float>();
        KokoroVoice v = _voices[voice];
        int rate = SpokenLine.SampleRate;
        var all = new List<float>();
        string[] outputs = [LocalVoicePackManifest.OutputWaveform];
        double gapAfter = 0;
        foreach (var (text, pauseAfter) in segments)
        {
            var parts = KokoroVocab.SplitForModel(text);
            for (int i = 0; i < parts.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                long[] ids = KokoroVocab.Encode(parts[i], out _);
                float[] wave = RunChecked(ids, v, speed, outputs, i, parts.Count);
                VoiceWhineFilter.Apply(wave);
                wave = TrimSilence(wave, LeadPadSec, TailPadSec, rate);
                if (all.Count > 0) all.AddRange(new float[(int)Math.Round(gapAfter * rate)]);
                foreach (float s in wave) all.Add(Math.Clamp(s, -1f, 1f));
                gapAfter = GapBetweenPartsSec;
            }
            if (pauseAfter > 0) gapAfter = pauseAfter / speed;
        }
        return all.ToArray();
    }

    public static IReadOnlyList<(string Phonemes, double PauseAfterSec)> PauseSegments(string phonemes)
    {
        var list = new List<(string, double)>();
        if (string.IsNullOrWhiteSpace(phonemes)) return list;
        int start = 0;
        for (int i = 0; i < phonemes.Length; i++)
        {
            double pause = PauseFor(phonemes[i]);
            if (pause <= 0) continue;
            int end = i;
            while (end + 1 < phonemes.Length && PauseFor(phonemes[end + 1]) > 0) end++;
            if (HasSpeech(phonemes, start, i) && HasSpeech(phonemes, end + 1, phonemes.Length))
            {
                list.Add((phonemes[start..(end + 1)].Trim(), pause));
                start = end + 1;
            }
            i = end;
        }
        string rest = phonemes[start..].Trim();
        if (HasSpeech(rest, 0, rest.Length)) list.Add((rest, 0));
        return list;
    }

    private static bool HasSpeech(string s, int from, int to)
    {
        for (int i = from; i < to; i++)
            if (char.IsLetter(s[i])) return true;
        return false;
    }

    public static float[] TrimSilence(float[] wave, double leadSec, double tailSec, int sampleRate = SpokenLine.SampleRate)
    {
        if (wave.Length == 0) return wave;
        int frame = Math.Max(1, sampleRate / 200);
        int frames = (wave.Length + frame - 1) / frame;
        var level = new double[frames];
        double peak = 0;
        for (int f = 0; f < frames; f++)
        {
            double sum = 0;
            int from = f * frame, to = Math.Min(wave.Length, from + frame);
            for (int k = from; k < to; k++) sum += wave[k] * (double)wave[k];
            level[f] = Math.Sqrt(sum / Math.Max(1, to - from));
            peak = Math.Max(peak, level[f]);
        }
        if (peak <= 0) return wave;
        double floor = Math.Max(peak * Math.Pow(10, -SilenceBelowPeakDb / 20), 1e-5);
        int first = Array.FindIndex(level, l => l > floor);
        int last = Array.FindLastIndex(level, l => l > floor);
        if (first < 0) return wave;
        int a = Math.Max(0, first * frame - (int)Math.Round(leadSec * sampleRate));
        int b = Math.Min(wave.Length, (last + 1) * frame + (int)Math.Round(tailSec * sampleRate));
        if (a == 0 && b == wave.Length) return wave;
        return wave[a..b];
    }

    private float[] RunChecked(long[] ids, KokoroVoice v, float speed, string[] outputs, int part, int parts)
    {
        float[] wave = RunPart(ids, v, speed, outputs);
        foreach (var (row, nudge) in Retries)
        {
            if (AllFinite(wave)) return wave;
            Infrastructure.CoreLogger.Info("LocalVoice", $"{NonFiniteTag}: part {part + 1} of {parts} gave non-finite audio; retrying with style row {row:+0;-0;0} at speed x{nudge}.");
            wave = RunPart(ids, v, Math.Clamp(speed * nudge, MinSpeed, MaxSpeed), outputs, row);
        }
        if (!AllFinite(wave))
            throw new VoiceLineException($"{NonFiniteTag}: the voice could not be made for this line. Rewrite it slightly and try again.");
        return wave;
    }

    private float[] RunPart(long[] ids, KokoroVoice voice, float speed, string[] outputs, int styleRowDelta = 0)
    {
        var inputs = new[]
        {
            OrtTensorInput.Int64(LocalVoicePackManifest.InputIds, ids, 1, ids.Length),
            OrtTensorInput.Float(LocalVoicePackManifest.InputStyle, voice.StyleFor(Math.Max(1, ids.Length - 2 + styleRowDelta)), 1, KokoroVoice.StyleWidth),
            OrtTensorInput.Float(LocalVoicePackManifest.InputSpeed, new[] { speed }, 1),
        };
        return _session.Run(inputs, outputs)[LocalVoicePackManifest.OutputWaveform].Data;
    }

    private static bool AllFinite(float[] wave)
    {
        if (wave.Length == 0) return false;
        foreach (float s in wave)
            if (!float.IsFinite(s)) return false;
        return true;
    }

    public static void WriteWav(string path, ReadOnlySpan<float> samples, int sampleRate = SpokenLine.SampleRate)
    {
        int dataBytes = checked(samples.Length * 2);
        string temp = path + ".part";
        using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var w = new BinaryWriter(fs))
        {
            w.Write("RIFF"u8);
            w.Write(36 + dataBytes);
            w.Write("WAVE"u8);
            w.Write("fmt "u8);
            w.Write(16);
            w.Write((short)1);
            w.Write((short)1);
            w.Write(sampleRate);
            w.Write(sampleRate * 2);
            w.Write((short)2);
            w.Write((short)16);
            w.Write("data"u8);
            w.Write(dataBytes);
            foreach (float s in samples)
                w.Write((short)Math.Round(Math.Clamp(float.IsFinite(s) ? s : 0f, -1f, 1f) * short.MaxValue));
        }
        File.Move(temp, path, overwrite: true);
    }

    public void Dispose() => _session.Dispose();
}
