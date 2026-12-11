using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using FreeVideoStudio.App.Infrastructure;

namespace FreeVideoStudio.App.Services;

public sealed record AiProgressStage(string Id, string Phase, double ExpectedSec);

public sealed record AiProgressSnapshot(double Fraction, TimeSpan Elapsed, TimeSpan? Left, string Phase, string Detail, bool Finished, int Step = 0, int Steps = 0)
{
    public string StepText => Steps > 1 && Step > 0 ? $"Step {Step} of {Steps}: " : string.Empty;

    public int Percent => (int)Math.Floor(Math.Clamp(Fraction, 0, 1) * 100);
}

public sealed class AiProgressTracker
{
    internal const double CreepCeiling = 0.95;
    private readonly object _gate = new();
    private readonly Func<DateTime> _now;
    private readonly DateTime _start;
    private readonly List<AiProgressStage> _stages = new();
    private int _current = -1;
    private DateTime _stageStart;
    private DateTime _unitStart;
    private int _unitsDone;
    private int _unitsTotal;
    private double? _known;
    private double _shown;
    private string _phase;
    private string _detail = string.Empty;
    private bool _finished;
    private DateTime _finishedAt;
    private AiProgressTracker? _child;

    public AiProgressTracker(string firstPhase = "Getting ready…", Func<DateTime>? now = null)
    {
        _now = now ?? (() => DateTime.UtcNow);
        _start = _now();
        _stageStart = _start;
        _unitStart = _start;
        _phase = firstPhase;
    }

    public void Plan(IEnumerable<AiProgressStage> stages)
    {
        lock (_gate)
        {
            _stages.Clear();
            foreach (var s in stages)
                if (s.ExpectedSec > 0) _stages.Add(s);
            _current = -1;
        }
    }

    public void AddStage(AiProgressStage stage)
    {
        lock (_gate)
        {
            if (stage.ExpectedSec <= 0 || _stages.Any(s => s.Id == stage.Id)) return;
            _stages.Add(stage);
        }
    }

    public void Enter(string id, string? phase = null)
    {
        lock (_gate)
        {
            int index = _stages.FindIndex(s => s.Id == id);
            if (index < 0)
            {
                if (phase != null) _phase = phase;
                return;
            }
            if (index < _current) return;
            if (index != _current)
            {
                _current = index;
                _stageStart = _now();
                _unitStart = _stageStart;
                _unitsDone = 0;
                _unitsTotal = 0;
                _known = null;
            }
            _phase = phase ?? _stages[index].Phase;
        }
    }

    public void Units(int done, int total)
    {
        lock (_gate)
        {
            if (total <= 0) return;
            done = Math.Clamp(done, 0, total);
            if (done != _unitsDone || total != _unitsTotal) _unitStart = _now();
            _unitsDone = done;
            _unitsTotal = total;
        }
    }

    public void Fraction(double fraction)
    {
        lock (_gate) _known = Math.Clamp(fraction, 0, 1);
    }

    public void Nest(AiProgressTracker? child)
    {
        lock (_gate) _child = child;
    }

    public void Say(string detail)
    {
        lock (_gate) _detail = detail ?? string.Empty;
    }

    public void Finish()
    {
        lock (_gate)
        {
            if (_finished) return;
            _finished = true;
            _finishedAt = _now();
            _shown = 1;
        }
    }

    internal static double Creep(double elapsedSec, double expectedSec)
    {
        if (expectedSec <= 0 || elapsedSec <= 0) return 0;
        return CreepCeiling * (1 - Math.Exp(-elapsedSec / expectedSec));
    }

    public AiProgressSnapshot Snapshot()
    {
        AiProgressSnapshot? inner = _child?.Snapshot();
        lock (_gate)
        {
            DateTime now = _finished ? _finishedAt : _now();
            TimeSpan elapsed = now - _start;
            if (_finished) return new AiProgressSnapshot(1, elapsed, TimeSpan.Zero, _phase, _detail, true, _stages.Count, _stages.Count);
            double fraction;
            if (_stages.Count == 0)
            {
                fraction = _known ?? Creep(elapsed.TotalSeconds, 30);
            }
            else
            {
                double total = _stages.Sum(s => s.ExpectedSec);
                double before = _current <= 0 ? 0 : _stages.Take(_current).Sum(s => s.ExpectedSec);
                double partial = 0;
                if (_current >= 0)
                {
                    var stage = _stages[_current];
                    if (inner != null) partial = inner.Fraction;
                    else if (_known is double k) partial = k;
                    else if (_unitsTotal > 0)
                    {
                        double unitSec = stage.ExpectedSec / _unitsTotal;
                        double next = _unitsDone < _unitsTotal ? Creep((now - _unitStart).TotalSeconds, unitSec) : 0;
                        partial = (_unitsDone + next) / _unitsTotal;
                    }
                    else partial = Creep((now - _stageStart).TotalSeconds, stage.ExpectedSec);
                }
                fraction = (before + (_current >= 0 ? _stages[_current].ExpectedSec * partial : 0)) / total;
            }
            fraction = Math.Clamp(fraction, 0, 0.99);
            if (fraction < _shown) fraction = _shown;
            _shown = fraction;
            string phase = inner != null && inner.Phase.Length > 0 ? $"{_phase} — {inner.Phase}" : _phase;
            return new AiProgressSnapshot(fraction, elapsed, EstimateLeft(fraction, elapsed), phase, _detail, false, _current + 1, _stages.Count);
        }
    }

    private TimeSpan? EstimateLeft(double fraction, TimeSpan elapsed)
    {
        double total = _stages.Sum(s => s.ExpectedSec);
        double planned = total > 0 ? total * (1 - fraction) : double.NaN;
        double measured = fraction >= 0.05 ? elapsed.TotalSeconds * (1 - fraction) / fraction : double.NaN;
        double left;
        if (double.IsNaN(planned) && double.IsNaN(measured)) return null;
        if (double.IsNaN(measured)) left = planned;
        else if (double.IsNaN(planned)) left = measured;
        else
        {
            double w = Math.Clamp((fraction - 0.05) / 0.25, 0, 1);
            left = planned * (1 - w) + measured * w;
        }
        return TimeSpan.FromSeconds(Math.Max(0, left));
    }

    public static string Clock(TimeSpan t)
        => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    public static string LeftText(TimeSpan? left)
    {
        if (left is not { } l) return string.Empty;
        double s = l.TotalSeconds;
        if (s < 10) return "almost done";
        if (s < 90) return $"about {Math.Max(10, (int)(Math.Round(s / 5) * 5))} s left (estimate)";
        return $"about {(int)Math.Round(s / 60)} min left (estimate)";
    }
}

public static class AiProgress
{
    internal const string Tag = "AIPROGRESSBAR_01";
    private static readonly AsyncLocal<AiProgressTracker?> Ambient = new();

    public static AiProgressTracker? Current => Ambient.Value;

    public static IDisposable Use(AiProgressTracker? tracker)
    {
        var previous = Ambient.Value;
        Ambient.Value = tracker;
        return new Restore(previous);
    }

    private sealed class Restore : IDisposable
    {
        private readonly AiProgressTracker? _previous;
        public Restore(AiProgressTracker? previous) => _previous = previous;
        public void Dispose() => Ambient.Value = _previous;
    }

    public static void Plan(params AiProgressStage[] stages) => Ambient.Value?.Plan(stages);

    public static void Enter(string id, string? phase = null) => Ambient.Value?.Enter(id, phase);

    public static void Units(int done, int total) => Ambient.Value?.Units(done, total);

    public static void Fraction(double fraction) => Ambient.Value?.Fraction(fraction);

    public static void Say(string detail) => Ambient.Value?.Say(detail);
}

public static class AiRequestTiming
{
    internal const double DefaultKeySeconds = 15;
    internal const double DefaultPlanSeconds = 25;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (double Sum, int Count)> Seen = new(StringComparer.Ordinal);

    public static void Observe(string route, TimeSpan took)
    {
        if (string.IsNullOrWhiteSpace(route) || took <= TimeSpan.Zero || took > TimeSpan.FromMinutes(10)) return;
        lock (Gate)
        {
            Seen.TryGetValue(route, out var s);
            Seen[route] = (s.Sum + took.TotalSeconds, s.Count + 1);
        }
    }

    public static double TypicalSeconds(string route)
    {
        lock (Gate)
            if (Seen.TryGetValue(route, out var s) && s.Count > 0) return Math.Clamp(s.Sum / s.Count, 1, 600);
        return IsPlanRoute(route) ? DefaultPlanSeconds : DefaultKeySeconds;
    }

    public static double TypicalSeconds(AiVendor vendor) => TypicalSeconds(RouteFor(AiProviderSwitch.Store.Current, vendor));

    internal static bool IsPlanRoute(string route)
        => AiCliBridge.AllTools.Any(t => AiCliBridge.ToolName(t) == route);

    public static string RouteFor(AppSettings settings, AiVendor vendor)
        => settings.UsesSubscription(vendor) ? AiCliBridge.ToolName(AiCliBridge.ToolFor(vendor))
            : vendor == AiVendor.OpenAI && ChatGptAuth.IsSignedIn ? "ChatGPT plan"
            : AiVisionProviders.DisplayName(vendor);

    internal static void Reset()
    {
        lock (Gate) Seen.Clear();
    }
}
