using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public delegate float[] SpeakLine(string text, IReadOnlyList<CaptionPronunciation>? hints, IReadOnlyList<string>? emphasis, float speed, CancellationToken ct);

public sealed record NarrationLineResult(int LineId, double OutputStartSec, double Seconds, float Speed, bool Trimmed, bool NeedsShorterText, string? Problem, double NaturalSec = 0);

public sealed record NarrationBuild(VoiceOverTake? Take, IReadOnlyList<NarrationLineResult> Lines, int Synthesized)
{
    public int Spoken => Lines.Count(l => l.Problem == null);
}

public static class NarrationBuilder
{
    public const string CacheTag = "NARRATIONCACHE_01";
    public const int MaxCacheFiles = 600;

    public static NarratorVoice? VoiceOf(CaptionTrack? track) => track?.Voice switch
    {
        CaptionVoice.Female => NarratorVoice.Female,
        CaptionVoice.Male => NarratorVoice.Male,
        _ => null
    };

    public const string EnglishOnlyTag = "VOICEENGLISH_01";

    public static bool LanguageCanSpeak(string? language)
    {
        string l = string.IsNullOrWhiteSpace(language) ? "en" : language.Trim().ToLowerInvariant();
        return l is "en" or "english" || l.StartsWith("en-", StringComparison.Ordinal);
    }

    public static bool WantsVoice(CaptionTrack? track)
        => track is { Lines.Count: > 0 } && VoiceOf(track) != null && LanguageCanSpeak(track.Language);

    public static string LineKey(string text, IReadOnlyList<CaptionPronunciation>? hints, IReadOnlyList<string>? emphasis, NarratorVoice voice, float speed)
    {
        var sb = new StringBuilder();
        sb.Append(LocalVoicePackManifest.PackVersion).Append('|').Append(VoiceWhineFilter.Tag).Append('|')
          .Append(KokoroSynthesizer.DeliveryTag).Append('|').Append(EnglishG2P.RulesTag).Append('|').Append(voice).Append('|')
          .Append(PinOf(LocalVoicePackManifest.ModelFile)).Append('|').Append(PinOf(LocalVoicePackManifest.VoiceFile(voice))).Append('|')
          .Append(speed.ToString("0.00", CultureInfo.InvariantCulture)).Append('|').Append(text);
        if (hints != null)
            foreach (var h in hints) sb.Append('|').Append(h.Word).Append('=').Append(h.Ipa);
        if (emphasis != null)
            foreach (var e in emphasis) sb.Append("|!").Append(CaptionTimeline.EmphasisKey(e));
        return Hash(sb.ToString());
    }

    public static NarrationBuild? Build(CaptionTrack track, OutputTimeline timeline, string cacheDirectory, SpeakLine? speak, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(timeline);
        if (!WantsVoice(track)) return new NarrationBuild(null, Array.Empty<NarrationLineResult>(), 0);
        NarratorVoice voice = VoiceOf(track)!.Value;
        int rate = KokoroVoice.SampleRate;
        var slots = NarrationPlanner.Slots(track, timeline);
        var placed = new List<(double, float[])>(slots.Count);
        var results = new List<NarrationLineResult>(slots.Count);
        int synthesized = 0;
        var bedKey = new StringBuilder(voice.ToString());

        float[]? Get(NarrationSlot slot, float speed)
        {
            string path = Path.Combine(cacheDirectory, LineKey(slot.Text, slot.Hints, slot.Emphasis, voice, speed) + ".wav");
            if (TryReadWav(path, out var cached)) return cached;
            if (speak == null) return null;
            ct.ThrowIfCancellationRequested();
            float[] fresh = speak(slot.Text, slot.Hints, slot.Emphasis, speed, ct);
            synthesized++;
            Directory.CreateDirectory(cacheDirectory);
            KokoroSynthesizer.WriteWav(path, fresh, rate);
            return fresh;
        }

        foreach (var slot in slots)
        {
            ct.ThrowIfCancellationRequested();
            float[]? natural;
            try
            {
                natural = Get(slot, 1f);
            }
            catch (VoiceLineException ex)
            {
                Infrastructure.CoreLogger.Warn("LocalVoice", $"Caption line {slot.LineId} stays silent: {ex.Message}");
                results.Add(new NarrationLineResult(slot.LineId, slot.OutputStartSec, 0, 1f, false, false, ex.Message));
                continue;
            }
            if (natural == null) return null;
            var fit = NarrationFit.Decide(natural.Length / (double)rate, slot.BudgetSec);
            float[]? samples = natural;
            if (fit.Speed > 1f && !(slot.LimitVoiceToLine && fit.NeedsShorterText))
            {
                try
                {
                    samples = Get(slot, fit.Speed);
                }
                catch (VoiceLineException ex)
                {
                    Infrastructure.CoreLogger.Warn("LocalVoice", $"Caption line {slot.LineId} stays silent at speed {fit.Speed:0.00}: {ex.Message}");
                    results.Add(new NarrationLineResult(slot.LineId, slot.OutputStartSec, 0, fit.Speed, false, true, ex.Message, natural.Length / (double)rate));
                    continue;
                }
                if (samples == null) return null;
            }
            if (slot.LimitVoiceToLine && samples.Length > Math.Floor(slot.BudgetSec * rate))
            {
                results.Add(new NarrationLineResult(slot.LineId, slot.OutputStartSec, 0, 1f, false, true,
                    "the full line needs shorter wording to fit its checked window", natural.Length / (double)rate));
                continue;
            }
            samples = NarrationFit.TrimToBudget(samples, slot.BudgetSec, rate, out bool trimmed);
            placed.Add((slot.OutputStartSec, samples));
            results.Add(new NarrationLineResult(slot.LineId, slot.OutputStartSec, samples.Length / (double)rate, fit.Speed, trimmed, fit.NeedsShorterText, null, natural.Length / (double)rate));
            bedKey.Append('|').Append(LineKey(slot.Text, slot.Hints, slot.Emphasis, voice, fit.Speed))
                  .Append('@').Append(slot.OutputStartSec.ToString("F4", CultureInfo.InvariantCulture))
                  .Append('#').Append(samples.Length);
        }

        if (placed.Count == 0) return new NarrationBuild(null, results, synthesized);
        var bed = NarrationBed.Compose(placed);
        string bedPath = Path.Combine(cacheDirectory, "bed_" + Hash(bedKey.ToString()) + ".wav");
        if (!File.Exists(bedPath))
        {
            Directory.CreateDirectory(cacheDirectory);
            KokoroSynthesizer.WriteWav(bedPath, bed.Samples, rate);
        }
        var firstSlot = slots.First(s => results.Any(r => r.LineId == s.LineId && r.Problem == null));
        return new NarrationBuild(bed.ToTake(bedPath, firstSlot.SourceStartSec, timeline) with { Gain = VoiceOverLevel.Clamp(track.VoiceVolume), GameDip = track.DuckUnderVoice ? VoiceDuck.NarrationGameDip : 0, Carve = track.CarveUnderVoice }, results, synthesized);
    }

    public static bool TryReadWav(string path, out float[] samples)
    {
        samples = Array.Empty<float>();
        try
        {
            if (!File.Exists(path)) return false;
            byte[] b = File.ReadAllBytes(path);
            if (b.Length < 44 || !b.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !b.AsSpan(8, 4).SequenceEqual("WAVE"u8)) return false;
            if (BitConverter.ToInt16(b, 20) != 1 || BitConverter.ToInt16(b, 22) != 1 || BitConverter.ToInt16(b, 34) != 16) return false;
            if (BitConverter.ToInt32(b, 24) != KokoroVoice.SampleRate || !b.AsSpan(36, 4).SequenceEqual("data"u8)) return false;
            int bytes = BitConverter.ToInt32(b, 40);
            if (bytes < 0 || bytes % 2 != 0 || 44 + bytes > b.Length) return false;
            var s = new float[bytes / 2];
            for (int i = 0; i < s.Length; i++) s[i] = BitConverter.ToInt16(b, 44 + i * 2) / (float)short.MaxValue;
            samples = s;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Infrastructure.CoreLogger.Swallowed(ex);
            return false;
        }
    }

    public static int Prune(string cacheDirectory, int keep = MaxCacheFiles)
    {
        if (!Directory.Exists(cacheDirectory)) return 0;
        int removed = 0;
        foreach (var f in new DirectoryInfo(cacheDirectory).GetFiles("*.wav").OrderByDescending(f => f.LastWriteTimeUtc).Skip(keep))
        {
            try
            {
                f.Delete();
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Infrastructure.CoreLogger.Swallowed(ex);
            }
        }
        return removed;
    }

    private static string PinOf(string name)
    {
        foreach (var f in LocalVoicePackManifest.Files)
            if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) return f.Sha256;
        return name;
    }

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)), 0, 16).ToLowerInvariant();
}
