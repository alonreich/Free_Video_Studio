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
    CommentaryProfile Profile = CommentaryProfile.OtherGame,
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
    bool ForVoice = false,
    IReadOnlyList<CommentaryPiece>? Pieces = null,
    bool StoryFirst = true,
    CommentaryExamine? Examine = null,
    IReadOnlyList<string>? OtherLines = null)
{
    public bool InteractiveReview { get; init; }
    internal bool CanReview => InteractiveReview && RewriteOf == null;
    internal bool ReviewGameSound => CanReview && CommentaryProfiles.IsGame(Profile);
    public CommentaryPersonality EffectivePersonality =>
        (Personality ?? CommentaryPersonality.FromPreset(CommentaryPersonality.PresetForTone(Tone))).Normalized();

    public CaptionTone EffectiveTone => Personality?.Normalized().DominantTone ?? Tone;
}

public sealed record CommentaryResult(CaptionTrack Track, int FailedChunks, int TotalChunks, string? ContextNote = null, CommentaryOutcome? Outcome = null)
{
    public bool ReviewOverSound { get; init; }
}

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

    public const string PlanSpeedTag = "AIPLANSPEED_01";
    public const double ClaudePlanPartSec = 20.0;
    public const double ClaudePlanStillsPerSecond = 1.0;
    public const double DefaultStillsPerSecond = 2.0;

    internal static Func<AiVendor, bool>? ViaPlanOverride { get; set; }

    public static bool ViaPlan(AiVendor vendor) => ViaPlanOverride?.Invoke(vendor) ?? AiProviderSwitch.Store.Current.UsesSubscription(vendor);

    public static double StillsPerSecondFor(AiVendor vendor) => vendor == AiVendor.Anthropic && ViaPlan(vendor) ? ClaudePlanStillsPerSecond : DefaultStillsPerSecond;

    public static double PartSecFor(AiVendor vendor) => vendor switch
    {
        AiVendor.Anthropic when ViaPlan(vendor) => ClaudePlanPartSec,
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
        if (request.Pieces is { } pieces && pieces.Any(p => string.IsNullOrWhiteSpace(p.Path) || !File.Exists(p.Path)))
            throw new ArgumentException("A joined video file does not exist", nameof(request));

        if (request.DurationSec <= 0.1)
            return new CommentaryResult(new CaptionTrack(request.Style, request.Position, request.EffectiveTone, request.Language, Array.Empty<CaptionLine>(), request.Look, request.Size, Profile: request.Profile), 0, 0);

        if (request.CanReview && !HasRoom(request))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new CommentaryResult(new CaptionTrack(request.Style, request.Position, request.EffectiveTone, request.Language, [], request.Look, request.Size, Profile: request.Profile),
                0, 0, Outcome: new CommentaryOutcome(0, 0, [], 0, request.ForVoice) { Skipped = 1 });
        }
        IAiVisionProvider provider = request.Provider ?? AiVisionProviders.Get(request.Vendor);
        string effectiveModel = EffectiveModel(request.Vendor, request.Model);

        var plannedParts = CommentaryStoryBuilder.PlanParts(request);
        var chunks = plannedParts.Select(p => (p.Start, p.End)).ToList();
        CommentaryPersonality personality = request.EffectivePersonality;
        var rawLines = new List<CaptionLine>();
        var rawCandidates = new List<MomentCandidate>();
        var partSound = new SoundEvidence?[chunks.Count];
        var partUnsure = new int[chunks.Count];
        int lineIdCounter = 1;
        int failed = 0;
        string vendorName = request.Vendor switch { AiVendor.Anthropic => "Claude", AiVendor.OpenAI => "OpenAI", _ => "Gemini" };

        CommentaryStory? story = null;
        string? contextNote = null;
        var examine = CommentaryStoryBuilder.ExamineOf(request);
        double storyShift = request.StartSec - examine.StartSec;

        int skipped = 0;
        CommentaryResult Finish()
        {
            var meta = rawCandidates.ToDictionary(c => c.Line.Id);
            var candidates = (request.RewriteOf == null ? DeduplicateLines(rawLines) : rawLines.ToList())
                .Select(l => meta.TryGetValue(l.Id, out var m) ? m with { Line = l } : new MomentCandidate(l, l.SourceStartSec, MomentKind.Unspecified))
                .ToList();
            var context = EditorialContextFor(request, personality, story, examine.StartSec, SoundEvidence.Combine(partSound.Where(e => e != null)!));
            var decision = request.RewriteOf == null
                ? CommentaryEditorial.Decide(candidates, context, personality.Chattiness, request.CanReview)
                : CommentaryEditorial.PickRewrite(candidates, context);
            bool overSound = false;
            if (request.ReviewGameSound && decision.Kept.Count == 0 && context.Sound is { Source: SoundEvidenceSource.Measured, Protected.Count: > 0 } measured
                && decision.LeftOut.Any(l => l.Reason.StartsWith(CommentaryEditorial.NoRoomReason, StringComparison.Ordinal)))
            {
                LogDecision(decision, context, meta, consoleLog);
                var review = context with { Sound = ReviewSound(measured) };
                var alternative = CommentaryEditorial.Decide(candidates, review, personality.Chattiness, allowShortening: true);
                if (alternative.Kept.Count > 0)
                {
                    overSound = true;
                    context = review;
                    decision = alternative;
                    consoleLog?.Invoke("Commentary: offering game sound overlap for review (AIGAMEREVIEW_01).");
                }
            }
            LogDecision(decision, context, meta, consoleLog);
            int fitsWithoutVoice = request.RewriteOf == null && request.ForVoice && decision.Kept.Count == 0 && candidates.Count > 0
                ? CommentaryEditorial.Decide(candidates, context with { ForVoice = false }, personality.Chattiness).Kept.Count
                : 0;
            var outcome = new CommentaryOutcome(rawLines.Count + partUnsure.Sum(), partUnsure.Sum(), decision.LeftOut.Select(l => l.Reason).ToList(), fitsWithoutVoice, request.ForVoice);
            foreach (var merged in rawLines.Where(l => candidates.All(c => c.Line.Id != l.Id)))
                consoleLog?.Invoke(FormattableString.Invariant($"Commentary: left out \"{merged.Text}\" (proposed {merged.SourceStartSec:0.00}-{merged.SourceEndSec:0.00} s source): it overlaps another suggested line the AI was at least as sure about."));
            string? note = contextNote;
            if (partSound.Any(e => e?.Source == SoundEvidenceSource.Unknown) && decision.Kept.Count > 0)
            {
                note = note == null ? CommentarySound.UnknownSoundNote : note + " " + CommentarySound.UnknownSoundNote;
                consoleLog?.Invoke($"Commentary: {CommentarySound.UnknownSoundNote} ({CommentarySound.Tag}).");
            }
            var deduplicated = decision.Lines;
            var readable = EnsureReadableOnScreen(deduplicated, request.Timeline, request.TimelineOffsetSec, request.StartSec, request.StartSec + request.DurationSec,
                personality.MinReadableSec);
            var finalLines = new List<CaptionLine>(readable.Count);
            foreach (var l in readable)
                finalLines.Add(l with { Words = CaptionTimeline.DistributeWords(l.Text, l.SourceStartSec, l.SourceEndSec) });
            return new CommentaryResult(
                new CaptionTrack(request.Style, request.Position, request.EffectiveTone, request.Language, finalLines, request.Look, request.Size, Profile: request.Profile),
                failed,
                chunks.Count,
                note,
                outcome with { Skipped = skipped, Rejected = decision.LeftOut.Take(5).Select(l => l.Line.Text).ToArray() })
            {
                ReviewOverSound = overSound
            };
        }

        var partLines = new List<CaptionLine>?[chunks.Count];
        var partMoments = new List<MomentCandidate>?[chunks.Count];
        bool hears = AiVisionProviders.WatchesVideoWithAudio(request.Vendor);
        var sentPart = new bool[chunks.Count];
        int width = Math.Clamp(request.Parallelism, 1, MaxParallelParts);
        using var lanes = new SemaphoreSlim(width, width);
        using var askLane = new SemaphoreSlim(1, 1);
        using var stopAll = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var prefetchStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var prefetchLane = new SemaphoreSlim(CommentaryEvidence.PrefetchLanes, CommentaryEvidence.PrefetchLanes);
        var prefetch = new Task?[chunks.Count];
        int prefetchStarted = 0;
        void StartPrefetch()
        {
            if (!CommentaryEvidence.Enabled || Interlocked.Exchange(ref prefetchStarted, 1) == 1) return;
            for (int i = 0; i < chunks.Count; i++)
            {
                double a = request.StartSec + chunks[i].Start, b = request.StartSec + chunks[i].End, dur = chunks[i].End - chunks[i].Start;
                if (CutSpansInPart(request.Timeline, request.TimelineOffsetSec, a, b).Sum(c => c.End - c.Start) >= dur - 0.05) continue;
                var part = plannedParts[i];
                prefetch[i] = Task.Run(() => PrefetchPartAsync(request, part.Path, part.SourceStartSec, dur, hears, prefetchLane, prefetchStop.Token));
            }
            RuntimeLog.Info("AiCommentary", $"{CommentaryEvidence.Tag}: preparing {prefetch.Count(t => t != null)} part(s) on this PC while the AI works.");
        }
        int lanesReduced = 0;
        int partsDone = 0;
        bool examinesMore = CommentaryStoryBuilder.ExaminesMoreThanItWrites(request);
        bool storyFirst = WillBuildStory(request);
        bool storyKnown = storyFirst && StoryAlreadyKnown(request, provider.Vendor, effectiveModel);
        double askSec = Math.Max(TypicalSecondsPerPart, AiRequestTiming.TypicalSeconds(request.Vendor) + 5);
        AiProgress.Plan(
            new AiProgressStage("story", $"Looking at the whole edited video ({examine.DurationSec:0} s) to understand its story", storyFirst && !storyKnown ? askSec + 5 : 0),
            new AiProgressStage("parts", $"Writing captions in {chunks.Count} part{(chunks.Count == 1 ? "" : "s")}", Math.Ceiling(chunks.Count / (double)width) * askSec));
        try
        {
            if (storyFirst) AiProgress.Enter("story");
            if (storyFirst)
            {
                story = await BuildStoryAsync(request, provider, apiKey, effectiveModel, progress, consoleLog, cancellationToken, StartPrefetch).ConfigureAwait(false);
                if (story == null)
                {
                    contextNote = ReducedContextNote(examinesMore);
                    consoleLog?.Invoke($"Commentary: {contextNote}");
                    progress?.Report(contextNote);
                    RuntimeLog.Info("AiCommentary", $"{CommentaryStoryBuilder.WholeTag}: no whole-video story; writing from the {(examinesMore ? "selected range" : "parts")} only.");
                }
            }
            StartPrefetch();

            AiProgress.Enter("parts");
            AiProgress.Units(0, chunks.Count);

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
                    bool SkipUnusable(SoundEvidence evidence)
                    {
                        if (!request.CanReview) return false;
                        var placement = EditorialContextFor(request, personality, story, examine.StartSec, evidence);
                        if (chunkEndSec < placement.RangeEndSec - 0.001 && !placement.SceneBreaks!.Any(b => Math.Abs(b - chunkEndSec) < 0.001)) return false;
                        if (CommentaryEditorial.SpeakingWindows(placement, chunkStartSec, chunkEndSec).Count > 0) return false;
                        Interlocked.Increment(ref skipped);
                        AiProgress.Units(Interlocked.Increment(ref partsDone), chunks.Count);
                        consoleLog?.Invoke($"Commentary: part {i + 1} has no readable window. No caption request sent (AIGAMEREVIEW_01).");
                        return true;
                    }
                    if (hears && SkipUnusable(SoundEvidence.Unknown)) return;

                    string statusMsg = $"Writing captions · part {i + 1} of {chunks.Count} ({chunk.Start:0.0}s – {chunk.End:0.0}s)…";
                    progress?.Report(statusMsg);
                    consoleLog?.Invoke($"Commentary: {statusMsg}");

                    string partTag = chunks.Count > 1 ? $"part {i + 1} of {chunks.Count} · " : string.Empty;
                    progress?.Report($"Writing captions · {partTag}preparing {chunkDurSec:0} s of video on this PC…");
                    PartMedia media = await PreparePartMediaAsync(request, plannedParts[i].Path, plannedParts[i].SourceStartSec, chunkDurSec, cuts, consoleLog, ct).ConfigureAwait(false);
                    string? soundNotes = null;
                    if (!hears)
                    {
                        var measured = CommentarySound.Shift(await SoundAsync(plannedParts[i].Path, plannedParts[i].SourceStartSec, chunkDurSec, ct).ConfigureAwait(false), chunkStartSec);
                        partSound[i] = measured;
                        var promptSound = request.ReviewGameSound ? ReviewSound(measured) : measured;
                        if (SkipUnusable(promptSound)) return;
                        soundNotes = CommentarySound.DescribeForPrompt(promptSound, chunkStartSec, chunkEndSec);
                        if (!promptSound.Protected.SequenceEqual(measured.Protected))
                            soundNotes = "The local check separates possible voices from other game sounds imperfectly. Suggest short lines for visible key events even during game effects. "
                                + (promptSound.Protected.Count == 0 ? "No clear voice was detected. Speech may still be present." : soundNotes);
                        if (request.RewriteOf == null && CommentaryEditorial.DescribeWindows(
                                EditorialContextFor(request, personality, story, examine.StartSec, promptSound), chunkStartSec, chunkEndSec, request.CanReview) is { } windows)
                        {
                            soundNotes += " " + windows;
                            consoleLog?.Invoke($"Commentary: part {i + 1}, told the AI: {windows} ({CommentaryEditorial.WindowTag})");
                        }
                        consoleLog?.Invoke($"Commentary: part {i + 1} sound check on this PC: {measured.Source}, {measured.Protected.Count} stretch(es) of talking or sound to keep clear ({CommentarySound.Tag}).");
                    }

                    sentPart[i] = true;
                    string prompt = AiCommentaryPrompts.BuildPrompt(personality, request.Profile, request.Language, request.CustomNotes,
                        DescribePlayback(request.Timeline, request.TimelineOffsetSec, chunkStartSec, chunkEndSec),
                        canHearAudio: hears,
                        killTimesInPart: KillTimesForPart(request.KillTimesSec, chunkStartSec, chunkEndSec),
                        rewriteOf: request.RewriteOf,
                        storyNotes: StoryNotes(i, chunks, request.DurationSec, EarlierLines(partLines, i)) + CommentaryStoryBuilder.Notes(story, chunk.Start + storyShift, chunk.End + storyShift),
                        forVoice: request.ForVoice,
                        stillsPerSecond: StillsPerSecondFor(request.Vendor),
                        soundNotes: soundNotes,
                        otherLines: request.OtherLines);
                    progress?.Report($"Writing captions · {partTag}{vendorName} is watching it and writing lines…");
                    Action<string> partLog = m =>
                    {
                        consoleLog?.Invoke(m);
                        if (PlainWaitNotice(m) is { } wait) progress?.Report($"Writing captions · {partTag}{wait}");
                    };

                    List<MomentCandidate>? chunkLines = null;
                    for (int attempt = 0; ; attempt++)
                    {
                        ct.ThrowIfCancellationRequested();
                        AiProviderException failure;
                        try
                        {
                            string responseJson = await SendPartAsync(request, provider, apiKey, effectiveModel, prompt, media, partLog, ct).ConfigureAwait(false);
                            int localId = 1;
                            if (TryParseCandidates(responseJson, chunkStartSec, chunkEndSec, ref localId, out var parsed, out var heardSounds))
                            {
                                chunkLines = parsed;
                                if (hears) partSound[i] = heardSounds ?? SoundEvidence.Unknown;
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
                        chunkLines = chunkLines.Where(l => l.Line.Confidence >= TacticalMinConfidence).ToList();
                        partUnsure[i] = before - chunkLines.Count;
                        if (chunkLines.Count < before)
                            consoleLog?.Invoke($"Commentary: part {i + 1}: {before - chunkLines.Count} unsure line(s) left out (TACTICAL_01).");
                    }
                    consoleLog?.Invoke($"Commentary: part {i + 1} yielded {chunkLines.Count} line(s).");
                    partMoments[i] = chunkLines;
                    partLines[i] = chunkLines.Select(c => c.Line).ToList();
                    int done = Interlocked.Increment(ref partsDone);
                    AiProgress.Units(done, chunks.Count);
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
                rawCandidates.Clear();
                failed = 0;
                lineIdCounter = 1;
                for (int i = 0; i < chunks.Count; i++)
                {
                    if (partMoments[i] is { } moments)
                        foreach (var m in moments)
                        {
                            var l = m.Line with { Id = lineIdCounter++ };
                            rawLines.Add(l);
                            rawCandidates.Add(m with { Line = l });
                        }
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
        finally
        {
            prefetchStop.Cancel();
            await Task.WhenAll(prefetch.Where(t => t != null)!).ConfigureAwait(false);
        }
    }

    internal static string EffectiveModel(AiVendor vendor, string? model) => vendor switch
    {
        AiVendor.Anthropic => ClaudeProvider.ResolveModel(model),
        AiVendor.OpenAI => OpenAiProvider.ResolveModel(model),
        _ => GeminiClient.ResolveModel(model),
    };

    private static async Task PrefetchPartAsync(CommentaryRequest request, string path, double sourceStartSec, double durSec, bool hears,
        SemaphoreSlim lane, CancellationToken ct)
    {
        try
        {
            await lane.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await PartMediaAsync(request, path, sourceStartSec, durSec, null, ct).ConfigureAwait(false);
                if (!hears) await SoundAsync(path, sourceStartSec, durSec, ct).ConfigureAwait(false);
            }
            finally { lane.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            RuntimeLog.Debug("AiCommentary", $"{CommentaryEvidence.Tag}: early preparation of {sourceStartSec:0.0}s stopped with the run.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RuntimeLog.Info("AiCommentary", $"{CommentaryEvidence.Tag}: early preparation of {sourceStartSec:0.0}s failed ({ex.Message}); the part prepares its own media.");
        }
    }

    internal static Task<SoundEvidence> SoundAsync(string path, double sourceStartSec, double durSec, CancellationToken ct)
        => CommentaryEvidence.GetAsync(CommentaryEvidence.Kind.Sound,
            $"{CommentaryEvidence.FileKey(path)}|{CommentaryEvidence.Num(sourceStartSec)}|{CommentaryEvidence.Num(durSec)}",
            token => CommentarySound.MeasureAsync(path, sourceStartSec, durSec, token),
            e => 64 + 16L * (e.Protected.Count + (e.LikelySpeech?.Count ?? 0)),
            e => e.Source is SoundEvidenceSource.Measured or SoundEvidenceSource.NoSoundTrack,
            ct);

    private static SoundEvidence ReviewSound(SoundEvidence sound)
        => sound with { Protected = sound.LikelySpeech ?? sound.Protected };

    internal static bool HasRoom(CommentaryRequest request)
    {
        var context = EditorialContextFor(request, request.EffectivePersonality, null, request.StartSec, SoundEvidence.Unknown);
        return CommentaryEditorial.SpeakingWindows(context, context.RangeStartSec, context.RangeEndSec).Count > 0;
    }

    internal static EditorialContext EditorialContextFor(CommentaryRequest request, CommentaryPersonality personality, CommentaryStory? story, double examineStartSec, SoundEvidence sound)
    {
        double a = request.StartSec, b = request.StartSec + request.DurationSec;
        var breaks = new List<double>();
        if (request.Pieces is { Count: > 1 } pieces)
            breaks.AddRange(pieces.Select(p => p.TimelineStartSec).Where(t => t > a + 0.05 && t < b - 0.05));
        breaks.AddRange(CutSpansInPart(request.Timeline, request.TimelineOffsetSec, a, b).Select(c => a + c.Start).Where(t => t > a + 0.05));
        return new EditorialContext(
            personality, request.ForVoice, a, b, Math.Min(examineStartSec, a), request.Timeline, request.TimelineOffsetSec,
            story?.KeyMoments.Select(h => h with { T = examineStartSec + h.T, Explains = h.Explains + examineStartSec }).ToList(),
            story?.Beats.Select(x => x with { Start = examineStartSec + x.Start, End = examineStartSec + x.End }).ToList(),
            request.KillTimesSec, sound, breaks, request.OtherLines, request.Profile);
    }

    private static void LogDecision(EditorialDecision decision, EditorialContext context, IReadOnlyDictionary<int, MomentCandidate> candidates, Action<string>? consoleLog)
    {
        if (consoleLog == null) return;
        consoleLog($"Commentary: sound evidence {context.Sound?.Source ?? SoundEvidenceSource.Unknown}; kept {decision.Kept.Count} line(s), left out {decision.LeftOut.Count} ({CommentaryEditorial.Tag}, {CommentaryPacing.Tag}).");
        if (context.Sound is { Protected.Count: > 0 } sound)
            consoleLog("Commentary: protected source intervals (s): " + string.Join(", ", sound.Protected.Select(p => FormattableString.Invariant($"{p.Start:0.00}-{p.End:0.00}"))));
        foreach (var k in decision.Kept)
            consoleLog(FormattableString.Invariant($"Commentary: \"{k.Line.Text}\" ({k.Kind}), event {k.EventSec:0.00} s; placed {k.Line.SourceStartSec:0.00}-{k.Line.SourceEndSec:0.00} s source, waits {k.MovedBySec:0.00} s on the finished video."));
        foreach (var (line, reason) in decision.LeftOut)
            consoleLog(FormattableString.Invariant($"Commentary: left out \"{line.Text}\" (event {candidates.GetValueOrDefault(line.Id)?.EventSec ?? line.SourceStartSec:0.00} s, proposed {line.SourceStartSec:0.00}-{line.SourceEndSec:0.00} s source): {reason}."));
    }

    private static bool IsPartLevelFailure(AiProviderException ex)
        => ex.Kind is AiProviderErrorKind.MalformedResponse or AiProviderErrorKind.Blocked
            or AiProviderErrorKind.BadRequest or AiProviderErrorKind.Timeout or AiProviderErrorKind.Truncated
            or AiProviderErrorKind.Overloaded or AiProviderErrorKind.Network or AiProviderErrorKind.RateLimited;

    private sealed record PartMedia(AiVideoInput? Video, IReadOnlyList<AiImageInput> Frames);

    public static IReadOnlyList<(double Start, double End)> SentParts(CommentaryRequest request)
    {
        var sent = new List<(double Start, double End)>();
        foreach (var part in CommentaryStoryBuilder.PlanParts(request))
        {
            double a = request.StartSec + part.Start, b = request.StartSec + part.End;
            var cuts = CutSpansInPart(request.Timeline, request.TimelineOffsetSec, a, b);
            if (cuts.Sum(c => c.End - c.Start) >= part.End - part.Start - 0.05) continue;
            sent.Add((part.Start, part.End));
        }
        return sent;
    }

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

    internal static string PartMediaKey(AiVendor vendor, string videoPath, double sourceStartSec, double durSec)
        => string.Join("|", vendor == AiVendor.Google ? "mp4:640:crf28:aac64" : $"stills:{StillsPerSecondFor(vendor):0.##}:640:q3",
            CommentaryEvidence.FileKey(videoPath), CommentaryEvidence.Num(sourceStartSec), CommentaryEvidence.Num(durSec));

    private static Task<PartMedia> PartMediaAsync(CommentaryRequest request, string videoPath, double sourceStartSec, double durSec,
        Action<string>? consoleLog, CancellationToken ct)
    {
        string vendorName = AiVisionProviders.DisplayName(request.Vendor);
        return CommentaryEvidence.GetAsync(CommentaryEvidence.Kind.PartMedia, PartMediaKey(request.Vendor, videoPath, sourceStartSec, durSec),
            async token =>
            {
                if (request.Vendor == AiVendor.Google)
                {
                    consoleLog?.Invoke($"Preparing {durSec:0.0}s video + audio clip with FFmpeg for {vendorName}…");
                    byte[] mp4Bytes = await ExtractVideoChunkAsync(videoPath, sourceStartSec, durSec, consoleLog, token).ConfigureAwait(false);
                    return new PartMedia(new AiVideoInput(mp4Bytes, "video/mp4", 2.0), Array.Empty<AiImageInput>());
                }
                consoleLog?.Invoke($"Extracting {StillsPerSecondFor(request.Vendor):0.#} fps video stills with FFmpeg for {vendorName}…");
                var sampled = FrameSamplerForTests != null
                    ? await FrameSamplerForTests(videoPath, sourceStartSec, durSec, token).ConfigureAwait(false)
                    : await AiFrameSequenceExtractor.SampleFramesAsync(
                        videoPath, sourceStartSec, durSec, StillsPerSecondFor(request.Vendor), 640, consoleLog, token).ConfigureAwait(false);
                return new PartMedia(null, sampled);
            },
            m => (m.Video?.Data.LongLength ?? 0) + m.Frames.Sum(f => (long)f.Data.Length),
            m => m.Video != null || m.Frames.Count > 0,
            ct);
    }

    private static async Task<PartMedia> PreparePartMediaAsync(CommentaryRequest request, string videoPath, double chunkStartSec, double chunkDurSec,
        IReadOnlyList<(double Start, double End)> cuts, Action<string>? consoleLog, CancellationToken ct)
    {
        var raw = await PartMediaAsync(request, videoPath, chunkStartSec, chunkDurSec, consoleLog, ct).ConfigureAwait(false);
        if (raw.Video != null) return raw;
        var frames = raw.Frames;
        int all = frames.Count;
        frames = DropFramesInCuts(frames, cuts, StillsPerSecondFor(request.Vendor));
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
                AiCommentaryPrompts.SchemaFor(request.ForVoice, hearsSound: true), null,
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
        bool ok = TryParseCandidates(json, chunkOffsetSec, chunkLimitSec, ref lineIdCounter, out var candidates, out _);
        lines = candidates.Select(c => c.Line).ToList();
        return ok;
    }

    public static bool TryParseCandidates(
        string json,
        double chunkOffsetSec,
        double chunkLimitSec,
        ref int lineIdCounter,
        out List<MomentCandidate> candidates,
        out SoundEvidence? heard)
    {
        candidates = new List<MomentCandidate>();
        heard = null;
        if (string.IsNullOrWhiteSpace(json)) return false;
        var lines = candidates;

        try
        {
            using var doc = JsonDocument.Parse(GeminiClient.StripCodeFence(json));
            JsonElement root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in root.EnumerateArray())
                {
                    if (TryParseLine(el, chunkOffsetSec, chunkLimitSec, ref lineIdCounter, out MomentCandidate? line) && line != null)
                        lines.Add(line);
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("sounds", out JsonElement soundsEl) && soundsEl.ValueKind == JsonValueKind.Array)
                    heard = ParseSounds(soundsEl, chunkOffsetSec, chunkLimitSec);
                if (root.TryGetProperty("lines", out JsonElement linesEl) && linesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in linesEl.EnumerateArray())
                    {
                        if (TryParseLine(el, chunkOffsetSec, chunkLimitSec, ref lineIdCounter, out MomentCandidate? line) && line != null)
                            lines.Add(line);
                    }
                }
                else if (root.TryGetProperty("text", out JsonElement single) && single.ValueKind == JsonValueKind.String)
                {
                    if (TryParseLine(root, chunkOffsetSec, chunkLimitSec, ref lineIdCounter, out MomentCandidate? line) && line != null)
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
        out MomentCandidate? candidate)
    {
        candidate = null;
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

        double eventAbs = absStart;
        if (el.TryGetProperty("event", out var evProp) && evProp.ValueKind == JsonValueKind.Number && evProp.TryGetDouble(out double ev) && double.IsFinite(ev))
        {
            eventAbs = chunkOffsetSec + Math.Max(0, ev);
            if (chunkLimitSec > chunkOffsetSec) eventAbs = Math.Min(eventAbs, chunkLimitSec);
        }
        MomentKind kind = el.TryGetProperty("moment", out var mProp) && mProp.ValueKind == JsonValueKind.String
            ? CommentaryEditorial.ParseKind(mProp.GetString())
            : MomentKind.Unspecified;

        var line = new CaptionLine(
            lineIdCounter++,
            absStart,
            absEnd,
            text.Trim(),
            emphasis.Count > 0 ? emphasis : null,
            confidence,
            Pronunciations: pron);
        candidate = new MomentCandidate(line, eventAbs, kind);
        return true;
    }

    private static SoundEvidence ParseSounds(JsonElement sounds, double chunkOffsetSec, double chunkLimitSec)
    {
        var spans = new List<TimeSpanSec>();
        foreach (var el in sounds.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            if (!el.TryGetProperty("start", out var a) || a.ValueKind != JsonValueKind.Number || !a.TryGetDouble(out double s) || !double.IsFinite(s)) continue;
            if (!el.TryGetProperty("end", out var b) || b.ValueKind != JsonValueKind.Number || !b.TryGetDouble(out double e) || !double.IsFinite(e)) continue;
            double absS = chunkOffsetSec + Math.Max(0, s), absE = chunkOffsetSec + Math.Max(0, e);
            if (chunkLimitSec > chunkOffsetSec) { absS = Math.Min(absS, chunkLimitSec); absE = Math.Min(absE, chunkLimitSec); }
            if (absE > absS) spans.Add(new TimeSpanSec(absS, absE));
        }
        return new SoundEvidence(CommentarySound.MergeSpans(spans, 0.05), SoundEvidenceSource.Heard);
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

    internal const string StoryTag = "AISTORY_01";

    public static bool WillBuildStory(CommentaryRequest r)
        => r.StoryFirst && (CommentaryStoryBuilder.ExaminesMoreThanItWrites(r) || (r.RewriteOf == null && CommentaryStoryBuilder.PlanParts(r).Count > 1));

    public static int StoryStillCount(CommentaryRequest r)
        => WillBuildStory(r) && !StoryAlreadyKnown(r, r.Vendor, EffectiveModel(r.Vendor, r.Model)) ? CommentaryStoryBuilder.StoryStillTimes(r).Count : 0;

    internal static string StoryFactKey(CommentaryRequest r, AiVendor vendor, string model)
    {
        var e = CommentaryStoryBuilder.ExamineOf(r);
        var parts = new List<string?>
        {
            CommentaryEvidence.Tag + "-story-v1", vendor.ToString(), model, r.Profile.ToString(), r.CustomNotes?.Trim() ?? "",
            CommentaryEvidence.Num(e.StartSec), CommentaryEvidence.Num(e.DurationSec),
            CommentaryEvidence.EditSignature(r.Timeline, r.TimelineOffsetSec, e.StartSec, e.EndSec),
        };
        foreach (CommentaryPiece p in CommentaryStoryBuilder.PiecesOf(e, r.VideoPath))
            parts.Add($"{CommentaryEvidence.FileKey(p.Path)}@{CommentaryEvidence.Num(p.SourceStartSec)}/{CommentaryEvidence.Num(p.TimelineStartSec)}+{CommentaryEvidence.Num(p.DurationSec)}");
        return AiResultCache.Key(parts.ToArray());
    }

    internal static bool StoryAlreadyKnown(CommentaryRequest r, AiVendor vendor, string model)
        => CommentaryEvidence.Enabled && AiResultCache.Has<CommentaryStory>(StoryFactKey(r, vendor, model));

    internal static string ReducedContextNote(bool examinesMore) => examinesMore
        ? "The AI could not see the rest of the video this time, so these captions only know about the part you selected."
        : "The AI could not see the whole video's story this time, so each part was written on its own.";

    private static readonly AsyncLocal<Func<string, double, CancellationToken, Task<byte[]?>>?> StillSampler = new();

    internal static Func<string, double, CancellationToken, Task<byte[]?>>? StillSamplerForTests { get => StillSampler.Value; set => StillSampler.Value = value; }

    private static string ScratchDirectory => ApplicationPaths.CreateDefault().TempDirectory;

    internal static async Task<CommentaryStory?> BuildStoryAsync(CommentaryRequest request, IAiVisionProvider provider, string apiKey, string model,
        IProgress<string>? progress, Action<string>? consoleLog, CancellationToken ct, Action? beforeAsk = null)
    {
        if (FrameSamplerForTests != null && StillSamplerForTests == null) return null;
        var ci = CultureInfo.InvariantCulture;
        var examine = CommentaryStoryBuilder.ExamineOf(request);
        string? factKey = CommentaryEvidence.Enabled ? StoryFactKey(request, provider.Vendor, model) : null;
        if (factKey != null && AiResultCache.TryGet<CommentaryStory>(factKey, out var known))
        {
            beforeAsk?.Invoke();
            CommentaryEvidence.CountStoryReused();
            consoleLog?.Invoke($"Commentary: reused the story of the whole edited video ({examine.DurationSec:0.#} s) from your last run on this same edit. No new AI request and no pictures prepared.");
            RuntimeLog.Info("AiCommentary", $"{CommentaryEvidence.Tag}: story reused for a new style or selection (same footage, clip order, cuts and speed).");
            return known;
        }
        progress?.Report($"Looking at the whole edited video ({examine.DurationSec:0} s) first to understand its story…");
        consoleLog?.Invoke($"Commentary: looking at the whole edited video ({examine.DurationSec:0.#} s), from start to end, to understand the story before writing {request.DurationSec:0.#} s of captions.");
        bool removed = false;
        var wanted = new List<(double T, string Path, double SourceSec)>();
        foreach (double t in CommentaryStoryBuilder.StoryStillTimes(request))
        {
            double abs = examine.StartSec + t;
            var cut = CutSpansInPart(request.Timeline, request.TimelineOffsetSec, abs, abs + 0.05);
            if (cut.Count > 0) { removed = true; continue; }
            if (CommentaryStoryBuilder.LocateExamined(request, abs) is not { } at) continue;
            wanted.Add((t, at.Path, at.SourceSec));
        }
        var pictures = new byte[]?[wanted.Count];
        using (var stillLanes = new SemaphoreSlim(CommentaryEvidence.StillLanes, CommentaryEvidence.StillLanes))
        {
            await Task.WhenAll(wanted.Select(async (w, k) =>
            {
                await stillLanes.WaitAsync(ct).ConfigureAwait(false);
                try { pictures[k] = await StoryStillAsync(w.Path, w.SourceSec, ct).ConfigureAwait(false); }
                finally { stillLanes.Release(); }
            })).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        var stills = new List<AiImageInput>();
        for (int k = 0; k < wanted.Count; k++)
            if (pictures[k] is { Length: > 0 } jpg)
                stills.Add(new AiImageInput(jpg, "image/jpeg", $"[t={wanted[k].T.ToString("0.0", ci)}s]", AiReasoningPolicy.ImageDetail(AiUsage.Commentary)));
        if (stills.Count < 2)
        {
            consoleLog?.Invoke("Commentary: not enough pictures for a story overview; writing parts without it.");
            return null;
        }
        int clips = CommentaryStoryBuilder.PiecesOf(examine, request.VideoPath).Count;
        double writeA = request.StartSec - examine.StartSec;
        string prompt = CommentaryStoryBuilder.BuildPrompt(request.Profile, request.CustomNotes, stills.Count, examine.DurationSec, clips,
            writeA, writeA + request.DurationSec, removed);
        string storyKey = StoryCacheKey(prompt, stills, provider.Vendor, model,
            CommentaryEvidence.EditSignature(request.Timeline, request.TimelineOffsetSec, examine.StartSec, examine.EndSec));
        beforeAsk?.Invoke();
        if (AiResultCache.TryGet<CommentaryStory>(storyKey, out var reused))
        {
            consoleLog?.Invoke("Commentary: reused the story overview from your last run on these same pictures. No new AI request.");
            RuntimeLog.Info("AiCommentary", $"{StoryReuseTag}: story overview reused ({stills.Count} stills, no request).");
            if (factKey != null) AiResultCache.Put(factKey, reused);
            return reused;
        }
        try
        {
            string json = await provider.GenerateJsonAsync(apiKey, model, prompt, stills, null, CommentaryStoryBuilder.StoryJsonSchema, null,
                GeminiCallOptions.Tracking, consoleLog, ct).ConfigureAwait(false);
            if (CommentaryStoryBuilder.TryParse(json, examine.DurationSec, out var story) && story != null)
            {
                consoleLog?.Invoke($"Commentary: story understood — {story.Summary}");
                RuntimeLog.Info("AiCommentary", $"{StoryTag}: story overview from {stills.Count} stills, {story.Beats.Count} beat(s).");
                AiResultCache.Put(storyKey, story);
                if (factKey != null) AiResultCache.Put(factKey, story);
                return story;
            }
            consoleLog?.Invoke("Commentary: the story overview could not be read; writing parts without it.");
        }
        catch (AiProviderException ex) when (!ct.IsCancellationRequested)
        {
            consoleLog?.Invoke($"Commentary: story overview failed ({ex.Message}); writing parts without it.");
            RuntimeLog.Info("AiCommentary", $"{StoryTag}: overview failed ({ex.Kind}); parts continue without it.");
        }
        return null;
    }

    internal const string StoryReuseTag = "AISTORYREUSE_01";

    internal static string StoryCacheKey(string prompt, IReadOnlyList<AiImageInput> stills, AiVendor vendor, string model, string? edit = null)
    {
        var parts = new List<string?> { StoryReuseTag, vendor.ToString(), model, prompt, edit ?? "" };
        foreach (AiImageInput s in stills)
            parts.Add(s.Label + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s.Data)));
        return AiResultCache.Key(parts.ToArray());
    }

    private sealed record StillBytes(byte[]? Jpeg);

    public const int StoryJpegQuality = 80;

    private static async Task<byte[]?> StoryStillAsync(string videoPath, double atSec, CancellationToken ct)
    {
        string seek = Math.Max(0, atSec).ToString("0.000", CultureInfo.InvariantCulture);
        var still = await CommentaryEvidence.GetAsync(CommentaryEvidence.Kind.Still,
            $"{CommentaryEvidence.FileKey(videoPath)}|{seek}|{CommentaryStoryBuilder.StillWidth}",
            async token => new StillBytes(StillSamplerForTests != null
                ? await StillSamplerForTests(videoPath, atSec, token).ConfigureAwait(false)
                : await DecodeStillAsync(videoPath, seek, token).ConfigureAwait(false)),
            s => s.Jpeg?.LongLength ?? 0,
            s => s.Jpeg is { Length: > 0 },
            ct).ConfigureAwait(false);
        return still.Jpeg;
    }

    private static Task<byte[]?> DecodeStillAsync(string videoPath, string seek, CancellationToken ct)
        => VideoFrameGrabber.GrabAsync<byte[]>(
            BinaryPathResolver.Resolve("ffmpeg.exe", "backend", "binaries"), videoPath,
            VideoFrameRequest.AtFfmpegSeek(seek, CommentaryStoryBuilder.StillWidth, evenHeight: true), TimeSpan.FromSeconds(20),
            EncodeStoryJpeg,
            (budget, token) => ExtractStillAsync(videoPath, double.Parse(seek, CultureInfo.InvariantCulture), token),
            ct);

    internal static byte[] EncodeStoryJpeg(DecodedVideoFrame frame)
    {
        var info = new SkiaSharp.SKImageInfo(frame.Width, frame.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque);
        using SkiaSharp.SKData pixels = SkiaSharp.SKData.CreateCopy(frame.Pixels);
        using SkiaSharp.SKImage image = SkiaSharp.SKImage.FromPixels(info, pixels, frame.Stride)
            ?? throw new IOException("Could not wrap the decoded story picture.");
        using SkiaSharp.SKData jpeg = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, StoryJpegQuality)
            ?? throw new IOException("Could not encode the story picture.");
        return jpeg.ToArray();
    }

    private static async Task<byte[]?> ExtractStillAsync(string videoPath, double atSec, CancellationToken ct)
    {
        string dir = ScratchDirectory;
        Directory.CreateDirectory(dir);
        string jpg = Path.Combine(dir, $"ai_story_{Guid.NewGuid():N}.jpg");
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
            foreach (string a in new[] { "-y", "-ss", Math.Max(0, atSec).ToString("0.000", ci), "-i", videoPath, "-frames:v", "1",
                         "-vf", $"scale={CommentaryStoryBuilder.StillWidth}:-2", "-q:v", "4", jpg })
                psi.ArgumentList.Add(a);
            var (exit, _, _) = await AsyncProcessRunner.RunAsync(psi, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
            return exit == 0 && File.Exists(jpg) ? await File.ReadAllBytesAsync(jpg, ct).ConfigureAwait(false) : null;
        }
        finally
        {
            try { if (File.Exists(jpg)) File.Delete(jpg); }
            catch (Exception ex) { RuntimeLog.Swallowed(ex); }
        }
    }

    private static async Task<byte[]> ExtractVideoChunkAsync(
        string videoPath,
        double startSec,
        double durationSec,
        Action<string>? consoleLog,
        CancellationToken token)
    {
        string tempDir = ScratchDirectory;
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
