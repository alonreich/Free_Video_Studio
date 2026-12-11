using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.Core.Media;

public sealed record HudDetectionRequest(
    Func<CancellationToken, Task<IReadOnlyList<HudCandidate>>> LocalDetect,
    AiHudFrame? AiFrame,
    int SourceWidth,
    int SourceHeight);

public sealed record HudLocalPreview(long Generation, IReadOnlyList<HudCandidate> Candidates);

public sealed record HudDetectionResult(
    long Generation,
    IReadOnlyList<HudCandidate> Candidates,
    IReadOnlyList<HudCandidate> LocalCandidates,
    bool LocalSucceeded,
    bool LocalTimedOut,
    AiHudOutcome? AiOutcome,
    int AiCandidateCount,
    string? AiMessage = null,
    bool AiReused = false);

public sealed class HudDetectionCoordinator : IDisposable
{
    public const string FaultArea = "CROP";

    private readonly IAiHudDetectionService? _ai;
    private readonly IFaultSink _faults;
    private readonly object _gate = new();
    private long _generation;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public HudDetectionCoordinator(IAiHudDetectionService? ai, IFaultSink faults)
    {
        _ai = ai;
        _faults = faults ?? throw new ArgumentNullException(nameof(faults));
    }

    public IAiHudDetectionService? AiService => _ai;

    public bool IsCurrent(long generation)
    {
        lock (_gate) return !_disposed && generation == _generation;
    }

    public void Cancel()
    {
        CancellationTokenSource? old;
        lock (_gate)
        {
            _generation++;
            old = _cts;
            _cts = null;
        }
        CancelQuietly(old);
    }

    public async Task<HudDetectionResult?> RunAsync(
        HudDetectionRequest request,
        IProgress<HudAutoDetector.DetectionProgress>? progress = null,
        IProgress<HudLocalPreview>? localReady = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        long generation;
        CancellationToken token;
        CancellationTokenSource? previous;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            generation = ++_generation;
            previous = _cts;
            _cts = new CancellationTokenSource();
            token = _cts.Token;
        }
        CancelQuietly(previous);

        Task<AiHudDetectionResult>? aiTask = null;
        AiHudOutcome? aiOutcome = null;
        if (request.AiFrame != null)
        {
            if (_ai == null || !_ai.IsConfigured)
                aiOutcome = AiHudOutcome.NotConfigured;
            else
                aiTask = RunAiGuardedAsync(_ai, request.AiFrame, token);
        }

        IReadOnlyList<HudCandidate> local = Array.Empty<HudCandidate>();
        bool localSucceeded = false;
        bool localTimedOut = false;
        try
        {
            local = await request.LocalDetect(token).ConfigureAwait(false) ?? Array.Empty<HudCandidate>();
            localSucceeded = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await ObserveAsync(aiTask).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException ex)
        {
            localTimedOut = true;
            _faults.Recoverable(FaultArea, "Local Magic Wand reached its time ceiling.", ex);
        }
        catch (Exception ex)
        {
            _faults.Degraded(FaultArea,
                "The offline Magic Wand could not read this clip. You can still drag a box round a HUD piece yourself.",
                ex);
        }

        if (aiTask != null)
        {
            if (!token.IsCancellationRequested)
                progress?.Report(new HudAutoDetector.DetectionProgress(99, $"Waiting for {_ai!.ProviderName}'s suggestions…"));
            if (localReady != null && localSucceeded && !aiTask.IsCompleted && !token.IsCancellationRequested && IsCurrent(generation))
                localReady.Report(new HudLocalPreview(generation, local));

            AiHudDetectionResult? aiResult;
            try
            {
                aiResult = await aiTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return null;
            }

            aiOutcome = aiResult.Outcome;
            if (token.IsCancellationRequested || !IsCurrent(generation)) return null;

            string? aiMessage = ReportAiOutcome(aiResult);
            IReadOnlyList<HudCandidate> fused = FuseWithAi(local, aiResult, request.SourceWidth, request.SourceHeight, out int aiCount);
            return Publish(generation, token, fused, local, localSucceeded, localTimedOut, aiOutcome, aiCount, aiMessage, aiResult.Reused);
        }

        return Publish(generation, token, local, local, localSucceeded, localTimedOut, aiOutcome, 0);
    }

    private HudDetectionResult? Publish(
        long generation, CancellationToken token, IReadOnlyList<HudCandidate> candidates, IReadOnlyList<HudCandidate> local,
        bool localSucceeded, bool localTimedOut, AiHudOutcome? aiOutcome, int aiCount, string? aiMessage = null, bool aiReused = false)
    {
        if (token.IsCancellationRequested || !IsCurrent(generation)) return null;
        return new HudDetectionResult(generation, candidates, local, localSucceeded, localTimedOut, aiOutcome, aiCount, aiMessage, aiReused);
    }

    private static IReadOnlyList<HudCandidate> FuseWithAi(
        IReadOnlyList<HudCandidate> local, AiHudDetectionResult aiResult, int sourceWidth, int sourceHeight, out int aiCount)
    {
        aiCount = 0;
        if (aiResult.Outcome != AiHudOutcome.Success || aiResult.Candidates.Count == 0 || sourceWidth <= 0 || sourceHeight <= 0)
            return local;

        var converted = new List<HudCandidate>(aiResult.Candidates.Count);
        foreach (AiHudCandidate c in aiResult.Candidates)
        {
            if (!AiHudResponseParser.IsValid(c)) continue;

            (int x, int y, int w, int h) = AiHudGeometry.ToSourcePixels(c, sourceWidth, sourceHeight);
            if (w < MinSourcePixels || h < MinSourcePixels) continue;

            converted.Add(new HudCandidate(x, y, w, h, AiHudLabelMapper.ToRoleKey(c.Label), c.Label, c.Confidence, HudCandidateSource.Ai));
        }

        aiCount = converted.Count;
        return HudCandidateFusion.Fuse(local, converted);
    }

    public const int MinSourcePixels = 4;

    public const string ReasonTag = "WANDREASON_01";

    public static string? AiOutcomeMessage(AiHudDetectionResult result) => result.Outcome switch
    {
        AiHudOutcome.Success or AiHudOutcome.NotConfigured => null,
        AiHudOutcome.Timeout => "The AI timed out (it took too long to answer). Press MAGIC WAND again later to retry. The offline Magic Wand results are still shown.",
        AiHudOutcome.RateLimited => "The AI company is rate-limiting requests right now. Wait a minute. Press MAGIC WAND again. The offline Magic Wand results are still shown.",
        AiHudOutcome.NetworkError => $"{result.UserMessage ?? "The AI could not be reached (check your internet connection)."} Press MAGIC WAND again to retry. The offline Magic Wand results are still shown.",
        AiHudOutcome.MalformedResponse => "The AI sent an answer that could not be used. Press MAGIC WAND again to retry, or pick another model in Settings › AI. The offline Magic Wand results are still shown.",
        AiHudOutcome.AccountProblem => $"{result.UserMessage ?? "Your AI key or model needs attention."} Press Fix AI key… or open Settings › AI. The offline Magic Wand results are still shown.",
        _ => $"{result.UserMessage ?? "AI suggestions are not available right now."} Press MAGIC WAND again to retry. The offline Magic Wand results are still shown.",
    };

    private string? ReportAiOutcome(AiHudDetectionResult result)
    {
        string? message = AiOutcomeMessage(result);
        if (message != null)
            _faults.Degraded(FaultArea, message, technicalDetail: $"AI HUD outcome {result.Outcome}: {result.Detail}");
        return message;
    }

    private async Task<AiHudDetectionResult> RunAiGuardedAsync(IAiHudDetectionService ai, AiHudFrame frame, CancellationToken token)
    {
        try
        {
            return await ai.DetectAsync(frame, token).ConfigureAwait(false)
                ?? AiHudDetectionResult.Failed(AiHudOutcome.ModelError, "provider returned null");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _faults.Recoverable(FaultArea, "AI HUD provider threw instead of returning an outcome.", ex);
            return AiHudDetectionResult.Failed(AiHudOutcome.ModelError, ex.GetType().Name);
        }
    }

    private async Task ObserveAsync(Task<AiHudDetectionResult>? task)
    {
        if (task == null) return;
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void CancelQuietly(CancellationTokenSource? cts)
    {
        if (cts == null) return;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException ex)
        {
            _faults.Recoverable(FaultArea, "Magic Wand token already disposed.", ex);
        }
        finally
        {
            cts.Dispose();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? old;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            old = _cts;
            _cts = null;
        }
        CancelQuietly(old);
    }
}
