using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Services;

public sealed record CommentaryRequest(
    string VideoPath,
    double StartSec,
    double DurationSec,
    AiVendor Vendor,
    string? Model,
    CaptionTone Tone = CaptionTone.Hype,
    AiGameProfile Profile = AiGameProfile.ThirdPerson,
    string Language = "en",
    CaptionStyle Style = CaptionStyle.Karaoke,
    CaptionPosition Position = CaptionPosition.BottomContent,
    string? CustomNotes = null,
    IAiVisionProvider? Provider = null,
    OutputTimeline? Timeline = null,
    double TimelineOffsetSec = 0.0,
    CommentaryPersonality? Personality = null,
    IReadOnlyList<double>? KillTimesSec = null,
    string? RewriteOf = null,
    CaptionLook Look = CaptionLook.Outline,
    CaptionSize Size = CaptionSize.Medium,
    int Parallelism = CommentaryService.MaxParallelParts,
    bool ForVoice = false)
{
    public CommentaryPersonality EffectivePersonality =>
        (Personality ?? CommentaryPersonality.FromPreset(CommentaryPersonality.PresetForTone(Tone))).Normalized();

    public CaptionTone EffectiveTone => Personality?.Normalized().DominantTone ?? Tone;
}

public sealed record CommentaryResult(CaptionTrack Track, int FailedChunks, int TotalChunks);

public sealed class CommentaryCancelledException : OperationCanceledException
{
    public CommentaryCancelledException(CommentaryResult partial) : base("AI Commentary was cancelled.") => Partial = partial;
    public CommentaryResult Partial { get; }
}

public static class CommentaryService
{
    public const double MaxChunkSec = 8.0;
    public const double ChunkOverlapSec = 1.0;
    public const double MinLineDurationSec = 0.5;

    public const double MinReadableOutputSec = 1.2;

    internal static Func<string, double, double, CancellationToken, Task<IReadOnlyList<AiImageInput>>>? FrameSamplerForTests { get; set; }

    public const double TacticalMinConfidence = 0.4;

    public static IReadOnlyList<double>? KillTimesForPart(IReadOnlyList<double>? killTimesSec, double partStartSec, double partEndSec)
    {
        if (killTimesSec is null || killTimesSec.Count == 0) return null;
        return killTimesSec.Where(t => t >= partStartSec && t < partEndSec)
            .OrderBy(t => t)
            .Select(t => Math.Round(t - partStartSec, 1))
            .ToList();
    }

    public const int ConfirmAbovePartCount = 6;

    public const double TypicalSecondsPerPart = 12.0;

    public const int MaxParallelParts = 2;

    public const string ParallelTag = "AIPARALLEL_01";

    public const string BigPartsTag = "AICOMMBIGPARTS_01";
    public const double GeminiPartSec = 30.0;
    public const double ClaudePartSec = 10.0;
    public const double OpenAiPartSec = 20.0;
    public const int EarlierLinesInPrompt = 6;

    public static double PartSecFor(AiVendor vendor) => vendor switch
    {
        AiVendor.Anthropic => ClaudePartSec,
        AiVendor.OpenAI => OpenAiPartSec,
        _ => GeminiPartSec,
    };

    public static IReadOnlyList<(double Start, double End)> PlanChunksFor(AiVendor vendor, double durationSec)
        => PlanChunks(durationSec, PartSecFor(vendor));

    internal static IReadOnlyList<string> EarlierLines(IReadOnlyList<CaptionLine>?[] partLines, int partIndex)
    {
        var texts = new List<string>();
        for (int k = 0; k < partIndex && k < partLines.Length; k++)
            if (partLines[k] is { } done)
                foreach (var l in done) texts.Add(l.Text);
        return texts.Count <= EarlierLinesInPrompt ? texts : texts.GetRange(texts.Count - EarlierLinesInPrompt, EarlierLinesInPrompt);
    }

    internal static string StoryNotes(int partIndex, IReadOnlyList<(double Start, double End)> chunks, double totalSec, IReadOnlyList<string> earlier)
    {
        if (chunks.Count <= 1 || partIndex < 0 || partIndex >= chunks.Count) return string.Empty;
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var c = chunks[partIndex];
        string where = $"This clip is part {partIndex + 1} of {chunks.Count} of one {totalSec.ToString("0", ci)} s video (it covers {c.Start.ToString("0.0", ci)} s to {c.End.ToString("0.0", ci)} s of it). Keep the story going across parts.\n";
        if (earlier.Count == 0) return where;
        return where + "Lines you already said earlier in this video (do not repeat them; continue from them):\n"
            + string.Join("\n", earlier.Select(t => "- " + t.Replace('\n', ' '))) + "\n";
    }

    internal static string? PlainWaitNotice(string message)
    {
        if (string.IsNullOrEmpty(message)) return null;
        if (message.Contains("is still working on its answer", StringComparison.Ordinal)) return message;
        if (!message.StartsWith("[", StringComparison.Ordinal) || message.IndexOf("retry", StringComparison.OrdinalIgnoreCase) < 0) return null;
        int close = message.IndexOf(']');
        string text = close > 0 && close + 1 < message.Length ? message[(close + 1)..].Trim() : message;
        int http = text.IndexOf(" (HTTP", StringComparison.Ordinal);
        return http > 0 ? text[..http] : text;
    }

    internal static Exception? FirstRealFailure(IEnumerable<Task> tasks)
    {
        foreach (var t in tasks)
            if (t.IsFaulted && t.Exception?.InnerException is { } inner && inner is not OperationCanceledException)
                return inner;
        return null;
    }

    public static IReadOnlyList<(double Start, double End)> PlanChunks(
        double durationSec,
        double maxChunkSec = MaxChunkSec,
        double overlapSec = ChunkOverlapSec)
    {
        var list = new List<(double, double)>();
        if (durationSec <= 0) return list;

        if (durationSec <= maxChunkSec + 0.5)
        {
            list.Add((0, durationSec));
            return list;
        }

        double step = Math.Max(1.0, maxChunkSec - overlapSec);
        double cursor = 0;

        while (cursor < durationSec)
        {
            double end = Math.Min(durationSec, cursor + maxChunkSec);
            list.Add((cursor, end));
            if (end >= durationSec - 0.001) break;
            cursor += step;
        }

        return list;
    }

    public static async Task<CaptionTrack> GenerateCommentaryAsync(
        CommentaryRequest request,
        string apiKey,
        IProgress<string>? progress = null,
        Action<string>? consoleLog = null,
        CancellationToken cancellationToken = default)
        => (await GenerateCommentaryWithReportAsync(request, apiKey, progress, consoleLog, cancellationToken).ConfigureAwait(false)).Track;

    public static async Task<CommentaryResult> GenerateCommentaryWithReportAsync(
        CommentaryRequest request,
        string apiKey,
        IProgress<string>? progress = null,
        Action<string>? consoleLog = null,
        CancellationToken cancellationToken = default,
        Func<int, int, AiProviderException, Task<AiPartFailureChoice>>? onPartFailed = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.VideoPath) || !File.Exists(request.VideoPath))
            throw new ArgumentException("Video file does not exist", nameof(request));

        if (request.DurationSec <= 0.1)
            return new CommentaryResult(new CaptionTrack(request.Style, request.Position, request.EffectiveTone, request.Language, Array.Empty<CaptionLine>(), request.Look, request.Size), 0, 0);

        IAiVisionProvider provider = request.Provider ?? AiVisionProviders.Get(request.Vendor);
        string effectiveModel = request.Vendor switch
        {
            AiVendor.Anthropic => ClaudeProvider.ResolveModel(request.Model),
            AiVendor.OpenAI => OpenAiProvider.ResolveModel(request.Model),
            _ => GeminiClient.ResolveModel(request.Model),
        };

        var chunks = PlanChunksFor(request.Vendor, request.DurationSec);
        CommentaryPersonality personality = request.EffectivePersonality;
        var rawLines = new List<CaptionLine>();
        int lineIdCounter = 1;
        int failed = 0;
        string vendorName = request.Vendor switch { AiVendor.Anthropic => "Claude", AiVendor.OpenAI => "OpenAI", _ => "Gemini" };

        CommentaryResult Finish()
        {
            var deduplicated = DeduplicateLines(rawLines);
            var readable = EnsureReadableOnScreen(deduplicated, request.Timeline, request.TimelineOffsetSec, request.StartSec, request.StartSec + request.DurationSec,
                personality.MinReadableSec);
            var finalLines = new List<CaptionLine>(readable.Count);
            foreach (var l in readable)
                finalLines.Add(l with { Words = CaptionTimeline.DistributeWords(l.Text, l.SourceStartSec, l.SourceEndSec) });
            return new CommentaryResult(
                new CaptionTrack(request.Style, request.Position, request.EffectiveTone, request.Language, finalLines, request.Look, request.Size),
                failed,
                chunks.Count);
        }

        var partLines = new List<CaptionLine>?[chunks.Count];
        var sentPart = new bool[chunks.Count];
        int width = Math.Clamp(request.Parallelism, 1, MaxParallelParts);
        using var lanes = new SemaphoreSlim(width, width);
        using var askLane = new SemaphoreSlim(1, 1);
        using var stopAll = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        int lanesReduced = 0;
        int partsDone = 0;

        async Task RunPartAsync(int i)
        {
            var ct = stopAll.Token;
            await lanes.WaitAsync(ct).ConfigureAwait(false);
            bool releaseLane = true;
            try
            {
                ct.ThrowIfCancellationRequested();
                var chunk = chunks[i];
                double chunkStartSec = request.StartSec + chunk.Start;
                double chunkEndSec = request.StartSec + chunk.End;
                double chunkDurSec = chunk.End - chunk.Start;

                var cuts = CutSpansInPart(request.Timeline, request.TimelineOffsetSec, chunkStartSec, chunkEndSec);
                if (cuts.Sum(c => c.End - c.Start) >= chunkDurSec - 0.05)
                {
                    consoleLog?.Invoke($"Commentary: part {i + 1} of {chunks.Count} is cut from the finished video — nothing sent.");
                    return;
                }
                sentPart[i] = true;

                string statusMsg = $"Writing captions · part {i + 1} of {chunks.Count} ({chunk.Start:0.0}s – {chunk.End:0.0}s)…";
                progress?.Report(statusMsg);
                consoleLog?.Invoke($"Commentary: {statusMsg}");

                string prompt = AiCommentaryPrompts.BuildPrompt(personality, request.Profile, request.Language, request.CustomNotes,
                    DescribePlayback(request.Timeline, request.TimelineOffsetSec, chunkStartSec, chunkEndSec),
                    canHearAudio: AiVisionProviders.WatchesVideoWithAudio(request.Vendor),
                    killTimesInPart: KillTimesForPart(request.KillTimesSec, chunkStartSec, chunkEndSec),
                    rewriteOf: request.RewriteOf,
                    storyNotes: StoryNotes(i, chunks, request.DurationSec, EarlierLines(partLines, i)),
                    forVoice: request.ForVoice);

                string partTag = chunks.Count > 1 ? $"part {i + 1} of {chunks.Count} · " : string.Empty;
                progress?.Report($"Writing captions · {partTag}preparing {chunkDurSec:0} s of video on this PC…");
                PartMedia media = await PreparePartMediaAsync(request, chunkStartSec, chunkDurSec, cuts, consoleLog, ct).ConfigureAwait(false);
                progress?.Report($"Writing captions · {partTag}{vendorName} is watching it and writing lines…");
                Action<string> partLog = m =>
                {
                    consoleLog?.Invoke(m);
                    if (PlainWaitNotice(m) is { } wait) progress?.Report($"Writing captions · {partTag}{wait}");
                };

                List<CaptionLine>? chunkLines = null;
                for (int attempt = 0; ; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    AiProviderException failure;
                    try
                    {
                        string responseJson = await SendPartAsync(request, provider, apiKey, effectiveModel, prompt, media, partLog, ct).ConfigureAwait(false);
                        int localId = 1;
                        if (TryParseCommentaryResponse(responseJson, chunkStartSec, chunkEndSec, ref localId, out var parsed))
                        {
                            chunkLines = parsed;
                            break;
                        }
                        RuntimeLog.Warn("AiCommentary", AiDiagnostics.Tag + FreeVideoStudio.Core.Diagnostics.SecretRedactor.RedactSecrets(
                            $"Part {i + 1} returned unusable JSON ({responseJson.Length} chars). Prompt excerpt: {GeminiClient.Truncate(prompt, 300)} | Raw response: {GeminiClient.Truncate(responseJson, 800)}"));
                        failure = new AiProviderException(request.Vendor, AiProviderErrorKind.MalformedResponse,
                            $"{vendorName}'s answer for this part could not be used.");
                    }
                    catch (AiProviderException ex) when (IsPartLevelFailure(ex))
                    {
                        failure = ex;
                    }

                    if (failure.Kind == AiProviderErrorKind.RateLimited && width > 1 && Interlocked.Exchange(ref lanesReduced, 1) == 0)
                    {
                        releaseLane = false;
                        consoleLog?.Invoke("Commentary: the AI company asked to slow down — sending one part at a time from now on.");
                    }
                    if (attempt == 0 && AiAnswerGuard.IsFeatureRetryable(failure))
                    {
                        consoleLog?.Invoke($"Commentary: part {i + 1} failed ({failure.Message}) — retrying once.");
                        continue;
                    }
                    consoleLog?.Invoke($"Commentary: part {i + 1} failed ({failure.Message}).");
                    AiPartFailureChoice choice;
                    await askLane.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        choice = onPartFailed == null
                            ? AiPartFailureChoice.Skip
                            : await onPartFailed(i + 1, chunks.Count, failure).ConfigureAwait(false);
                    }
                    finally { askLane.Release(); }
                    if (choice == AiPartFailureChoice.Retry) continue;
                    if (choice == AiPartFailureChoice.Stop) throw failure;
                    break;
                }

                if (chunkLines == null) return;
                if (personality.Tactical >= CommentaryPersonality.LongLinesFromTactical)
                {
                    int before = chunkLines.Count;
                    chunkLines = chunkLines.Where(l => l.Confidence >= TacticalMinConfidence).ToList();
                    if (chunkLines.Count < before)
                        consoleLog?.Invoke($"Commentary: part {i + 1}: {before - chunkLines.Count} unsure line(s) left out (TACTICAL_01).");
                }
                consoleLog?.Invoke($"Commentary: part {i + 1} yielded {chunkLines.Count} line(s).");
                partLines[i] = chunkLines;
                int done = Interlocked.Increment(ref partsDone);
                progress?.Report($"Writing captions · {done} of {chunks.Count} parts done…");
            }
            finally
            {
                if (releaseLane) lanes.Release();
            }
        }

        void Collect()
        {
            rawLines.Clear();
            failed = 0;
            lineIdCounter = 1;
            for (int i = 0; i < chunks.Count; i++)
            {
                if (partLines[i] is { } lines)
                    foreach (var l in lines) rawLines.Add(l with { Id = lineIdCounter++ });
                else if (sentPart[i]) failed++;
            }
        }

        var partTasks = new Task[chunks.Count];
        for (int i = 0; i < chunks.Count; i++)
        {
            int index = i;
            partTasks[i] = Task.Run(async () =>
            {
                try { await RunPartAsync(index).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    try { stopAll.Cancel(); } catch (ObjectDisposedException disposed) { RuntimeLog.Swallowed(disposed); }
                    throw;
                }
            });
        }
        try
        {
            await Task.WhenAll(partTasks).ConfigureAwait(false);
        }
        catch (Exception) when (FirstRealFailure(partTasks) is { } real)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(real).Throw();
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Collect();
            if (rawLines.Count > 0) throw new CommentaryCancelledException(Finish());
            throw;
        }
        Collect();

        if (failed == chunks.Count)
            throw new AiProviderException(request.Vendor, AiProviderErrorKind.MalformedResponse,
                $"{vendorName} did not return readable commentary for any part of this range. Please try again.");

        var result = Finish();
        consoleLog?.Invoke($"Commentary generation complete: {result.Track.Lines?.Count ?? 0} line(s) ready{(failed > 0 ? $", {failed} of {chunks.Count} part(s) failed" : "")}.");
        return result;
    }

    private static bool IsPartLevelFailure(AiProviderException ex)
        => ex.Kind is AiProviderErrorKind.MalformedResponse or AiProviderErrorKind.Blocked
            or AiProviderErrorKind.BadRequest or AiProviderErrorKind.Timeout or AiProviderErrorKind.Truncated
            or AiProviderErrorKind.Overloaded or AiProviderErrorKind.Network or AiProviderErrorKind.RateLimited;

    private sealed record PartMedia(AiVideoInput? Video, IReadOnlyList<AiImageInput> Frames);

    public static IReadOnlyList<(double Start, double End)> SentParts(OutputTimeline? timeline, double timelineOffsetSec, double startSec, double durationSec, AiVendor vendor = AiVendor.Google)
    {
        var sent = new List<(double Start, double End)>();
        foreach (var chunk in PlanChunksFor(vendor, durationSec))
        {
            double a = startSec + chunk.Start, b = startSec + chunk.End;
            var cuts = CutSpansInPart(timeline, timelineOffsetSec, a, b);
            if (cuts.Sum(c => c.End - c.Start) >= chunk.End - chunk.Start - 0.05) continue;
            sent.Add(chunk);
        }
        return sent;
    }

    internal static IReadOnlyList<(double Start, double End)> CutSpansInPart(OutputTimeline? timeline, double timelineOffsetSec, double absStartSec, double absEndSec)
    {
        var list = new List<(double, double)>();
        if (timeline == null) return list;
        foreach (var sp in timeline.DescribeSourceRange(absStartSec - timelineOffsetSec, absEndSec - timelineOffsetSec))
        {
            if (!sp.IsCut) continue;
            double a = Math.Max(0, sp.AbsStartSec + timelineOffsetSec - absStartSec);
            double b = Math.Max(a, Math.Min(absEndSec - absStartSec, sp.AbsEndSec + timelineOffsetSec - absStartSec));
            if (b > a) list.Add((a, b));
        }
        return list;
    }

    internal static IReadOnlyList<AiImageInput> DropFramesInCuts(IReadOnlyList<AiImageInput> frames, IReadOnlyList<(double Start, double End)> cuts, double fps = 2.0)
    {
        if (cuts.Count == 0) return frames;
        double interval = fps > 0 ? 1.0 / fps : 0.5;
        var kept = new List<AiImageInput>(frames.Count);
        for (int i = 0; i < frames.Count; i++)
        {
            double t = i * interval;
            if (!cuts.Any(c => t >= c.Start && t < c.End)) kept.Add(frames[i]);
        }
        return kept;
    }

    private static async Task<PartMedia> PreparePartMediaAsync(CommentaryRequest request, double chunkStartSec, double chunkDurSec,
        IReadOnlyList<(double Start, double End)> cuts, Action<string>? consoleLog, CancellationToken ct)
    {
        string vendorName = AiVisionProviders.DisplayName(request.Vendor);
        if (request.Vendor == AiVendor.Google)
        {
            consoleLog?.Invoke($"Preparing {chunkDurSec:0.0}s video + audio clip with FFmpeg for {vendorName}…");
            byte[] mp4Bytes = await ExtractVideoChunkAsync(request.VideoPath, chunkStartSec, chunkDurSec, consoleLog, ct).ConfigureAwait(false);
            return new PartMedia(new AiVideoInput(mp4Bytes, "video/mp4", 2.0), Array.Empty<AiImageInput>());
        }

        consoleLog?.Invoke($"Extracting 2 fps video stills with FFmpeg for {vendorName}…");
        var frames = FrameSamplerForTests != null
            ? await FrameSamplerForTests(request.VideoPath, chunkStartSec, chunkDurSec, ct).ConfigureAwait(false)
            : await AiFrameSequenceExtractor.SampleFramesAsync(
                request.VideoPath, chunkStartSec, chunkDurSec, 2.0, 640, consoleLog, ct).ConfigureAwait(false);
        int all = frames.Count;
        frames = DropFramesInCuts(frames, cuts);
        if (frames.Count < all) consoleLog?.Invoke($"Left out {all - frames.Count} still(s) from cut footage.");
        string? detail = AiReasoningPolicy.ImageDetail(AiUsage.Commentary);
        return new PartMedia(null, frames.Select(f => f with { Detail = detail }).ToList());
    }

    private static async Task<string> SendPartAsync(
        CommentaryRequest request, IAiVisionProvider provider, string apiKey, string model, string prompt,
        PartMedia media, Action<string>? consoleLog, CancellationToken ct)
    {
        string vendorName = AiVisionProviders.DisplayName(request.Vendor);
        if (media.Video != null)
        {
            consoleLog?.Invoke($"Sending {media.Video.Data.Length / 1024} KB video clip to {vendorName} ({model})…");
            return await provider.GenerateJsonAsync(
                apiKey, model, prompt, Array.Empty<AiImageInput>(), media.Video,
                AiCommentaryPrompts.SchemaFor(request.ForVoice), null,
                GeminiCallOptions.Creative, consoleLog, ct).ConfigureAwait(false);
        }
        if (media.Frames.Count == 0)
            throw new AiProviderException(request.Vendor, AiProviderErrorKind.MalformedResponse,
                "No pictures could be read from this part of the video.", "frame sampling produced 0 frames");
        long totalKb = media.Frames.Sum(f => f.Data.LongLength) / 1024;
        consoleLog?.Invoke($"Sending {media.Frames.Count} still frame(s) ({totalKb} KB) to {vendorName} ({model})…");
        return await provider.GenerateJsonAsync(
            apiKey, model, prompt, media.Frames, null,
            AiCommentaryPrompts.SchemaFor(request.ForVoice), null,
            GeminiCallOptions.Creative, consoleLog, ct).ConfigureAwait(false);
    }

    public static string? DescribePlayback(OutputTimeline? timeline, double timelineOffsetSec, double absStartSec, double absEndSec)
    {
        if (timeline == null) return null;
        var spans = timeline.DescribeSourceRange(absStartSec - timelineOffsetSec, absEndSec - timelineOffsetSec);
        if (spans.Count == 0) return null;
        bool allNormal = true;
        var ci = CultureInfo.InvariantCulture;
        var lines = new List<string>();
        foreach (var sp in spans)
        {
            double a = Math.Max(0, sp.AbsStartSec + timelineOffsetSec - absStartSec), b = Math.Max(a, sp.AbsEndSec + timelineOffsetSec - absStartSec);
            if (sp.IsCut)
            {
                allNormal = false;
                lines.Add($"- {a.ToString("0.0", ci)}s to {b.ToString("0.0", ci)}s is CUT from the final video: write no line there.");
            }
            else if (sp.FreezeHoldSec > 0)
            {
                allNormal = false;
                lines.Add($"- At {a.ToString("0.0", ci)}s the picture FREEZES for {sp.FreezeHoldSec.ToString("0.0", ci)}s: a good moment for a reaction line.");
            }
            else if (Math.Abs(sp.Speed - 1.0) > 0.01)
            {
                allNormal = false;
                string kind = sp.Speed < 1 ? "SLOW MOTION — viewers see it longer, give it a strong line" : "FAST FORWARD — viewers see it briefly, keep lines few and very short";
                lines.Add($"- {a.ToString("0.0", ci)}s to {b.ToString("0.0", ci)}s plays at {sp.Speed.ToString("0.##", ci)}x ({kind}).");
            }
        }
        return allNormal ? null : string.Join("\n", lines);
    }

    public static List<CaptionLine> EnsureReadableOnScreen(IReadOnlyList<CaptionLine> lines, OutputTimeline? timeline, double timelineOffsetSec, double rangeStartSec, double rangeEndSec,
        double minReadableSec = MinReadableOutputSec)
    {
        var sorted = lines
            .Select(l => l with
            {
                SourceStartSec = Math.Clamp(l.SourceStartSec, rangeStartSec, rangeEndSec),
                SourceEndSec = Math.Clamp(l.SourceEndSec, rangeStartSec, rangeEndSec),
            })
            .Where(l => l.SourceEndSec > l.SourceStartSec + 0.05)
            .OrderBy(l => l.SourceStartSec)
            .ToList();

        double ToOut(double abs) => timeline?.SourceToOutput(abs - timelineOffsetSec) ?? abs;
        double ToAbs(double outSec) => timeline != null ? timeline.OriginSec + timeline.OutputToSourceRelative(outSec) + timelineOffsetSec : outSec;

        double rangeOutEnd = ToOut(rangeEndSec);
        var result = new List<CaptionLine>(sorted.Count);
        for (int i = 0; i < sorted.Count; i++)
        {
            var l = sorted[i];
            double outStart = ToOut(l.SourceStartSec), outEnd = ToOut(l.SourceEndSec);
            if (outEnd - outStart >= minReadableSec - 0.001) { result.Add(l); continue; }

            double limitOut = rangeOutEnd;
            if (i + 1 < sorted.Count) limitOut = Math.Min(limitOut, ToOut(sorted[i + 1].SourceStartSec));
            double wantOut = Math.Min(outStart + minReadableSec, Math.Max(outEnd, limitOut));
            double newEnd = Math.Clamp(ToAbs(wantOut), l.SourceEndSec, rangeEndSec);
            result.Add(l with { SourceEndSec = newEnd });
        }
        return result;
    }

    public static CaptionTrack MergeSegment(CaptionTrack? existing, CaptionTrack generated, double rangeStartSec, double rangeEndSec)
    {
        var kept = new List<CaptionLine>();
        foreach (var line in existing?.Lines ?? Array.Empty<CaptionLine>())
        {
            double s = line.SourceStartSec, e = line.SourceEndSec;
            if (e <= rangeStartSec || s >= rangeEndSec) { kept.Add(line); continue; }
            if (s >= rangeStartSec && e <= rangeEndSec) continue;

            double before = rangeStartSec - s, after = e - rangeEndSec;
            CaptionLine trimmed = before >= after
                ? line with { SourceEndSec = rangeStartSec }
                : line with { SourceStartSec = rangeEndSec };
            if (trimmed.SourceEndSec - trimmed.SourceStartSec < MinLineDurationSec) continue;
            kept.Add(trimmed with { Words = CaptionTimeline.DistributeWords(trimmed.Text, trimmed.SourceStartSec, trimmed.SourceEndSec) });
        }

        kept.AddRange(generated.Lines ?? Array.Empty<CaptionLine>());
        var ordered = kept.OrderBy(l => l.SourceStartSec).Select((l, i) => l with { Id = i + 1 }).ToList();
        return generated with { Lines = ordered };
    }

    public static List<CaptionLine> ParseCommentaryResponse(
        string json,
        double chunkOffsetSec,
        double chunkLimitSec,
        ref int lineIdCounter)
    {
        TryParseCommentaryResponse(json, chunkOffsetSec, chunkLimitSec, ref lineIdCounter, out var lines);
        return lines;
    }

    internal const string UnknownShapeTag = "AICOMMSHAPE_01";

    public static bool TryParseCommentaryResponse(
        string json,
        double chunkOffsetSec,
        double chunkLimitSec,
        ref int lineIdCounter,
        out List<CaptionLine> lines)
    {
        lines = new List<CaptionLine>();
        if (string.IsNullOrWhiteSpace(json)) return false;

        try
        {
            using var doc = JsonDocument.Parse(GeminiClient.StripCodeFence(json));
            JsonElement root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in root.EnumerateArray())
                {
                    if (TryParseLine(el, chunkOffsetSec, chunkLimitSec, ref lineIdCounter, out CaptionLine? line) && line != null)
                        lines.Add(line);
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("lines", out JsonElement linesEl) && linesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in linesEl.EnumerateArray())
                    {
                        if (TryParseLine(el, chunkOffsetSec, chunkLimitSec, ref lineIdCounter, out CaptionLine? line) && line != null)
                            lines.Add(line);
                    }
                }
                else if (root.TryGetProperty("text", out JsonElement single) && single.ValueKind == JsonValueKind.String)
                {
                    if (TryParseLine(root, chunkOffsetSec, chunkLimitSec, ref lineIdCounter, out CaptionLine? line) && line != null)
                        lines.Add(line);
                }
                else
                {
                    RuntimeLog.Warn("AiCommentary", $"{UnknownShapeTag}: the answer is an object without lines or a caption line.");
                    return false;
                }
            }
            else
            {
                RuntimeLog.Warn("AiCommentary", $"{UnknownShapeTag}: the answer is a {root.ValueKind}, not a list of caption lines.");
                return false;
            }
        }
        catch (JsonException ex)
        {
            RuntimeLog.Swallowed(ex);
            return false;
        }

        return true;
    }

    private static bool TryParseLine(
        JsonElement el,
        double chunkOffsetSec,
        double chunkLimitSec,
        ref int lineIdCounter,
        out CaptionLine? line)
    {
        line = null;
        if (el.ValueKind != JsonValueKind.Object) return false;

        double start = 0;
        double end = 0;
        string text = "";
        var emphasis = new List<string>();
        double confidence = 1.0;

        if (el.TryGetProperty("start", out var sProp) && sProp.ValueKind == JsonValueKind.Number && sProp.TryGetDouble(out double s)) start = s;
        if (el.TryGetProperty("end", out var eProp) && eProp.ValueKind == JsonValueKind.Number && eProp.TryGetDouble(out double e)) end = e;
        if (el.TryGetProperty("text", out var tProp) && tProp.ValueKind == JsonValueKind.String) text = tProp.GetString() ?? "";

        if (el.TryGetProperty("emphasis", out var empProp) && empProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var emp in empProp.EnumerateArray())
            {
                string? w = emp.ValueKind == JsonValueKind.String ? emp.GetString() : null;
                if (!string.IsNullOrWhiteSpace(w)) emphasis.Add(w.Trim());
            }
        }

        if (el.TryGetProperty("confidence", out var confProp) && confProp.ValueKind == JsonValueKind.Number && confProp.TryGetDouble(out double c))
            confidence = Math.Clamp(c, 0.0, 1.0);

        IReadOnlyList<CaptionPronunciation>? pron = null;
        if (el.TryGetProperty("pron", out var pronProp) && pronProp.ValueKind == JsonValueKind.Array)
            pron = CaptionTrackJson.ReadPronunciations(System.Text.Json.Nodes.JsonNode.Parse(pronProp.GetRawText()));

        if (string.IsNullOrWhiteSpace(text)) return false;
        if (end <= start) end = start + 1.5;

        if (!double.IsFinite(start) || !double.IsFinite(end)) return false;

        double absStart = chunkOffsetSec + Math.Max(0, start);
        double absEnd = chunkOffsetSec + end;
        if (chunkLimitSec > chunkOffsetSec)
        {
            if (absStart >= chunkLimitSec - 0.1) return false;
            absEnd = Math.Min(absEnd, chunkLimitSec);
        }

        if (absEnd - absStart < MinLineDurationSec)
            absEnd = chunkLimitSec > chunkOffsetSec ? Math.Min(absStart + MinLineDurationSec, chunkLimitSec) : absStart + MinLineDurationSec;
        if (absEnd <= absStart) return false;

        line = new CaptionLine(
            lineIdCounter++,
            absStart,
            absEnd,
            text.Trim(),
            emphasis.Count > 0 ? emphasis : null,
            confidence,
            Pronunciations: pron);

        return true;
    }

    public static List<CaptionLine> DeduplicateLines(IReadOnlyList<CaptionLine> lines)
    {
        if (lines == null || lines.Count <= 1) return lines?.ToList() ?? new List<CaptionLine>();

        var sorted = lines.OrderBy(l => l.SourceStartSec).ToList();
        var result = new List<CaptionLine>(sorted.Count);

        for (int i = 0; i < sorted.Count; i++)
        {
            var current = sorted[i];
            if (result.Count == 0)
            {
                result.Add(current);
                continue;
            }

            var previous = result[^1];

            if (current.SourceStartSec < previous.SourceEndSec - 0.2)
            {
                double overlap = previous.SourceEndSec - current.SourceStartSec;
                double minDur = Math.Min(previous.SourceEndSec - previous.SourceStartSec, current.SourceEndSec - current.SourceStartSec);
                bool highTemporalOverlap = (overlap / minDur) > 0.45;

                bool textSimilar = previous.Text.Equals(current.Text, StringComparison.OrdinalIgnoreCase)
                    || previous.Text.Contains(current.Text, StringComparison.OrdinalIgnoreCase)
                    || current.Text.Contains(previous.Text, StringComparison.OrdinalIgnoreCase);

                if (highTemporalOverlap || textSimilar)
                {
                    if (current.Confidence > previous.Confidence)
                    {
                        result[^1] = current with
                        {
                            SourceStartSec = Math.Min(previous.SourceStartSec, current.SourceStartSec),
                            SourceEndSec = Math.Max(previous.SourceEndSec, current.SourceEndSec),
                        };
                    }
                    else
                    {
                        result[^1] = previous with
                        {
                            SourceEndSec = Math.Max(previous.SourceEndSec, current.SourceEndSec),
                        };
                    }
                    continue;
                }
            }

            result.Add(current);
        }

        return result;
    }

    private static async Task<byte[]> ExtractVideoChunkAsync(
        string videoPath,
        double startSec,
        double durationSec,
        Action<string>? consoleLog,
        CancellationToken token)
    {
        string tempDir = ApplicationPaths.CreateDefault().TempDirectory;
        Directory.CreateDirectory(tempDir);
        string tempMp4Path = Path.Combine(tempDir, $"ai_comm_{Guid.NewGuid():N}.mp4");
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

            foreach (string a in new[]
            {
                "-y", "-ss", startSec.ToString("0.000", ci), "-t", durationSec.ToString("0.000", ci),
                "-i", videoPath, "-vf", "scale=640:-2", "-c:v", "libx264", "-preset", "ultrafast",
                "-crf", "28", "-c:a", "aac", "-b:a", "64k", tempMp4Path
            }) psi.ArgumentList.Add(a);

            var (exitCode, _, stderr) = await AsyncProcessRunner.RunAsync(psi, TimeSpan.FromSeconds(30), token).ConfigureAwait(false);

            if (exitCode != 0 || !File.Exists(tempMp4Path))
            {
                psi.ArgumentList.Clear();
                foreach (string a in new[]
                {
                    "-y", "-ss", startSec.ToString("0.000", ci), "-t", durationSec.ToString("0.000", ci),
                    "-i", videoPath, "-vf", "scale=640:-2", "-c:v", "libx264", "-preset", "ultrafast",
                    "-crf", "28", "-an", tempMp4Path
                }) psi.ArgumentList.Add(a);

                var (exit2, _, err2) = await AsyncProcessRunner.RunAsync(psi, TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                if (exit2 != 0 || !File.Exists(tempMp4Path))
                    throw new InvalidOperationException($"FFmpeg could not prepare preview clip (exit {exit2}): {GeminiClient.Truncate(err2, 400)}");
            }

            byte[] bytes = await File.ReadAllBytesAsync(tempMp4Path, token).ConfigureAwait(false);
            consoleLog?.Invoke($"Prepared {durationSec:0.0}s commentary clip ({bytes.Length / 1024} KB).");
            return bytes;
        }
        finally
        {
            try
            {
                if (File.Exists(tempMp4Path)) File.Delete(tempMp4Path);
            }
            catch (Exception ex)
            {
                RuntimeLog.Swallowed(ex);
            }
        }
    }
}
