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

    public const float MinSpeed = 0.8f;
    public const float MaxSpeed = 1.25f;
    public const double GapBetweenPartsSec = 0.12;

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

    public PhonemizedText Phonemize(string text, IReadOnlyList<Media.CaptionPronunciation>? hints = null) => _g2p.Phonemize(text, hints);

    public SpokenLine Speak(string text, NarratorVoice voice, float speed = 1f, IReadOnlyList<Media.CaptionPronunciation>? hints = null, CancellationToken ct = default)
    {
        PhonemizedText phonemes = _g2p.Phonemize(text, hints);
        float[] samples = SpeakPhonemes(phonemes.Phonemes, voice, speed, ct);
        return new SpokenLine(samples, phonemes, samples.Length / (double)SpokenLine.SampleRate);
    }

    public float[] SpeakPhonemes(string phonemes, NarratorVoice voice, float speed, CancellationToken ct = default)
    {
        if (!float.IsFinite(speed)) speed = 1f;
        speed = Math.Clamp(speed, MinSpeed, MaxSpeed);
        var parts = KokoroVocab.SplitForModel(phonemes);
        if (parts.Count == 0) return Array.Empty<float>();
        KokoroVoice v = _voices[voice];
        int gap = (int)Math.Round(GapBetweenPartsSec * SpokenLine.SampleRate);
        var all = new List<float>();
        string[] outputs = [LocalVoicePackManifest.OutputWaveform];
        for (int i = 0; i < parts.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            long[] ids = KokoroVocab.Encode(parts[i], out _);
            float[] wave = RunPart(ids, v, speed, outputs);
            if (!AllFinite(wave))
            {
                Infrastructure.CoreLogger.Info("LocalVoice", $"{NonFiniteTag}: part {i + 1} of {parts.Count} gave non-finite audio; retrying once at speed x{RetrySpeedNudge}.");
                wave = RunPart(ids, v, Math.Clamp(speed * RetrySpeedNudge, MinSpeed, MaxSpeed), outputs);
                if (!AllFinite(wave))
                    throw new VoiceLineException($"{NonFiniteTag}: the voice could not be made for this line. Rewrite it slightly and try again.");
            }
            VoiceWhineFilter.Apply(wave);
            if (i > 0) all.AddRange(new float[gap]);
            foreach (float s in wave) all.Add(Math.Clamp(s, -1f, 1f));
        }
        return all.ToArray();
    }

    private float[] RunPart(long[] ids, KokoroVoice voice, float speed, string[] outputs)
    {
        var inputs = new[]
        {
            OrtTensorInput.Int64(LocalVoicePackManifest.InputIds, ids, 1, ids.Length),
            OrtTensorInput.Float(LocalVoicePackManifest.InputStyle, voice.StyleFor(ids.Length - 2), 1, KokoroVoice.StyleWidth),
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
