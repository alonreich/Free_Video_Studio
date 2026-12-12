using System;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App.Services;

public sealed class ExportCoordinator : IExportCoordinator
{
    private const string Area = "EXPORT";

    private readonly IFaultSink _faults;
    private readonly object _gate = new();

    private ExportState _state = ExportState.Idle;
    private CancellationTokenSource? _cts;
    private Task? _inFlight;
    private bool _cancelRequested;

    public ExportCoordinator(IFaultSink faults)
        => _faults = faults ?? throw new ArgumentNullException(nameof(faults));

    public event EventHandler<ExportState>? StateChanged;
    public event EventHandler<ExportCompletion>? Completed;

    public ExportState State
    {
        get { lock (_gate) { return _state; } }
    }

    public Task<ExportCompletion> StartAsync(ExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Runner);

        var settled = new TaskCompletionSource<ExportCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource cts;

        lock (_gate)
        {
            if (_state != ExportState.Idle)
            {
                return Task.FromResult(new ExportCompletion(ExportOutcome.Rejected, null, false));
            }

            cts = new CancellationTokenSource();
            _cts = cts;
            _cancelRequested = false;
            _state = ExportState.Running;
            _inFlight = settled.Task;
        }

        RaiseStateChanged(ExportState.Running);

        RunSessionAsync(request, cts, settled).Forget();
        return settled.Task;
    }

    public bool Cancel()
    {
        lock (_gate)
        {
            if (_state != ExportState.Running || _cts == null) return false;

            _state = ExportState.Cancelling;
            _cancelRequested = true;

            try
            {
                _cts.Cancel();
            }
            catch (Exception ex)
            {
                _faults.Degraded(Area,
                    "Stopping the export hit an error. It is still being stopped; the editor keeps working.", ex);
            }
        }

        RaiseStateChanged(ExportState.Cancelling);
        return true;
    }

    public async Task<bool> ShutdownAsync(TimeSpan timeout)
    {
        Cancel();

        Task? inFlight;
        lock (_gate) { inFlight = _inFlight; }
        if (inFlight == null) return true;

        if (!inFlight.IsCompleted)
        {
            await Task.WhenAny(inFlight, Task.Delay(timeout)).ConfigureAwait(false);
        }

        if (!inFlight.IsCompleted)
        {
            _faults.Recoverable(Area,
                $"Shutdown: the export did not stop within {timeout.TotalMilliseconds:F0} ms; continuing teardown. State stays Cancelling.");
            return false;
        }

        return true;
    }

    private async Task RunSessionAsync(
        ExportRequest request, CancellationTokenSource cts, TaskCompletionSource<ExportCompletion> settled)
    {
        ExportOutcome outcome;
        Exception? error = null;

        try
        {
            using var browserPause = FreeVideoStudio.App.Controls.VideoBrowserPictures.Pause();
            outcome = await request.Runner.RunAsync(cts.Token);
        }
        catch (OperationCanceledException oce)
        {
            outcome = ExportOutcome.Cancelled;
            error = oce;
        }
        catch (Exception ex)
        {
            outcome = ExportOutcome.Failed;
            error = ex;
            _faults.Recoverable(Area, $"Export runner ({request.Origin}) threw; returned to the caller as Failed.", ex);
        }

        settled.TrySetResult(Finish(cts, outcome, error));
    }

    private ExportCompletion Finish(CancellationTokenSource cts, ExportOutcome outcome, Exception? error)
    {
        bool cancelRequested;
        lock (_gate)
        {
            cancelRequested = _cancelRequested;
            if (ReferenceEquals(_cts, cts)) _cts = null;
            _inFlight = null;
            _state = ExportState.Idle;
        }

        try { cts.Dispose(); }
        catch (Exception ex) { _faults.Recoverable(Area, "CancellationTokenSource.Dispose threw after the export finished.", ex); }

        var completion = new ExportCompletion(outcome, error, cancelRequested);

        RaiseStateChanged(ExportState.Idle);

        try { Completed?.Invoke(this, completion); }
        catch (Exception ex)
        {
            _faults.Degraded(Area,
                "The export finished, but its result could not be shown. The file on disk is unaffected and the editor keeps working.", ex);
        }

        return completion;
    }

    private void RaiseStateChanged(ExportState state)
    {
        try { StateChanged?.Invoke(this, state); }
        catch (Exception ex)
        {
            _faults.Degraded(Area,
                "The export status display could not update. The export itself is unaffected.", ex);
        }
    }
}
