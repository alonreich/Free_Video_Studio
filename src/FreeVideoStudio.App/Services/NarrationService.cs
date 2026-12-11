using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Services;

internal static class NarrationService
{
    public const string Tag = "NARRATION_01";

    public static string? Signature(CaptionTrack? track)
    {
        if (!NarrationBuilder.WantsVoice(track)) return null;
        var sb = new StringBuilder(track!.Voice.ToString());
        foreach (var l in track.Lines!)
        {
            sb.Append('|').Append(l.Id).Append(':').Append(l.SourceStartSec.ToString("F3", CultureInfo.InvariantCulture))
              .Append('-').Append(l.SourceEndSec.ToString("F3", CultureInfo.InvariantCulture)).Append(':').Append(l.Text);
            if (l.LimitVoiceToLine) sb.Append("/bounded");
            if (l.Pronunciations != null)
                foreach (var p in l.Pronunciations) sb.Append('/').Append(p.Word).Append('=').Append(p.Ipa);
            if (l.Emphasis != null)
                foreach (var e in l.Emphasis) sb.Append("/!").Append(e);
        }
        return sb.ToString();
    }

    public const string SampleLine = "Let's go! Two of them on the ridge, I'm rotating left.";

    public static bool Ready(ApplicationPaths paths) => LocalAiGpu.Current.IsSuitable && LocalVoicePackService.Status(paths).IsReady;

    public static bool Offered(ApplicationPaths paths) => LocalVoicePackService.CanOffer(paths);

    public static async Task<string> SampleAsync(ApplicationPaths paths, NarratorVoice voice, CancellationToken ct)
    {
        string path = System.IO.Path.Combine(paths.VoiceCacheDirectory, "sample_" + NarrationBuilder.LineKey(SampleLine, null, null, voice, 1f) + ".wav");
        if (System.IO.File.Exists(path)) return path;
        float[] samples = await LocalVoicePackService.WithVoiceAsync(paths, tts => tts.Speak(SampleLine, voice, 1f, null, null, ct).Samples, null, ct).ConfigureAwait(false);
        System.IO.Directory.CreateDirectory(paths.VoiceCacheDirectory);
        KokoroSynthesizer.WriteWav(path, samples);
        return path;
    }

    public static async Task<VoiceOverTake?> TakeForAsync(ApplicationPaths paths, CaptionTrack? track, OutputTimeline timeline, CancellationToken ct)
        => (await BuildAsync(paths, track, timeline, ct).ConfigureAwait(false))?.Take;

    public static Task<VoiceOverTake?> TakeForOutputAsync(ApplicationPaths paths, CaptionTrack outputTrack, double outputSec, CancellationToken ct)
        => TakeForAsync(paths, outputTrack, OutputTimeline.Create(Math.Max(0.001, outputSec) * 1000.0, null), ct);

    public static async Task<NarrationBuild?> BuildAsync(ApplicationPaths paths, CaptionTrack? track, OutputTimeline timeline, CancellationToken ct)
    {
        if (!NarrationBuilder.WantsVoice(track)) return null;
        var status = LocalVoicePackService.Status(paths);
        if (!status.IsReady)
        {
            RuntimeLog.Info("LocalVoice", $"{Tag}: captions stay silent because the AI Voice pack is not ready ({status.Message}).");
            return null;
        }
        if (!LocalAiGpu.Current.IsSuitable)
        {
            RuntimeLog.Info("LocalVoice", $"{Tag}: captions stay silent because {LocalAiGpu.Current.Reason}");
            return null;
        }

        string cache = paths.VoiceCacheDirectory;
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            NarrationBuild? build = await Task.Run(() => NarrationBuilder.Build(track!, timeline, cache, null, ct), ct).ConfigureAwait(false);
            if (build == null)
            {
                NarratorVoice voice = NarrationBuilder.VoiceOf(track)!.Value;
                build = await LocalVoicePackService.WithVoiceAsync(paths,
                    tts => NarrationBuilder.Build(track!, timeline, cache,
                        (text, hints, emphasis, speed, token) => tts.Speak(text, voice, speed, hints, emphasis, token).Samples, ct),
                    null, ct).ConfigureAwait(false);
            }
            if (build == null) return null;
            Report(build, started.ElapsedMilliseconds);
            if (build.Synthesized > 0) NarrationBuilder.Prune(cache);
            return build;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is OrtException or System.IO.IOException or UnauthorizedAccessException)
        {
            RuntimeLog.Warn("LocalVoice", $"{Tag}: the AI voice could not be made ({ex.Message}); captions stay silent for this render.");
            return null;
        }
    }

    private static void Report(NarrationBuild build, long ms)
    {
        int faster = build.Lines.Count(l => l.Speed > 1f && l.Problem == null);
        int trimmed = build.Lines.Count(l => l.Trimmed);
        int failed = build.Lines.Count(l => l.Problem != null);
        RuntimeLog.Info("LocalVoice",
            $"{Tag}: {build.Spoken}/{build.Lines.Count} caption line(s) voiced in {ms} ms ({build.Synthesized} newly spoken, the rest from {NarrationBuilder.CacheTag}); " +
            $"{faster} sped up ({NarrationFit.Tag}), {trimmed} cut short, {failed} failed.");
        foreach (var l in build.Lines.Where(l => l.Problem != null || l.Trimmed))
            RuntimeLog.Info("LocalVoice", $"{Tag}: line {l.LineId} at {l.OutputStartSec:0.00}s — {(l.Problem ?? "too long for its gap, faded out early")}.");
    }
}
