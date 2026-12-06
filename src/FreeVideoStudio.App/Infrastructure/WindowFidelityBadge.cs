using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Infrastructure;

public sealed class WindowFidelityBadge
{
    public const int RefreshMs = 1000;

    private readonly PreviewFidelityBadge _badge = new();
    private readonly Func<Control?> _host;
    private readonly Func<PreviewFidelityInputs?> _inputs;
    private readonly string _window;
    private readonly DispatcherTimer _timer;

    private WindowFidelityBadge(Window owner, string window, Func<Control?> host, Func<PreviewFidelityInputs?> inputs)
    {
        _window = window;
        _host = host;
        _inputs = inputs;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RefreshMs) };
        _timer.Tick += (_, _) => Refresh();
        owner.Closed += (_, _) => _timer.Stop();
    }

    public static WindowFidelityBadge Start(Window owner, string window, Func<Control?> host, Func<PreviewFidelityInputs?> inputs)
    {
        var badge = new WindowFidelityBadge(owner, window, host, inputs);
        badge._timer.Start();
        return badge;
    }

    public System.Collections.Generic.IReadOnlyList<PreviewFidelityIssue> Issues => _badge.Issues;

    public void Refresh()
    {
        try
        {
            var host = _host();
            var inputs = host == null ? null : _inputs();
            if (host == null || inputs == null) { _badge.Hide(); return; }
            _badge.Attach(host);
            var issues = PreviewFidelity.Evaluate(inputs);
            if (_badge.Show(issues))
                RuntimeLog.Info("PreviewFidelity", issues.Count == 0
                    ? $"{_window}: preview matches the export."
                    : $"{_window}: preview differs from the export: " + string.Join(", ", issues.Select(i => i.Code)));
        }
        catch (Exception ex) { RuntimeLog.SwallowedThrottled(ex); }
    }

    public static bool LimiterWanted()
    {
        var s = SettingsManager.Instance;
        return s.Defaults.AutoSpikeFlattening && s.PeakFlatteningPrompt != AudioFixPrompt.NeverApply;
    }

    public static bool MergerLimiterWanted() => SettingsManager.Instance.Defaults.AutoSpikeFlattening;

    public static bool MergerClipMatchWanted() => SettingsManager.Instance.MergerMatchClipLoudness;

    public static bool MusicDucks(MusicWizardResult? music) => music != null && (music.EnableDucking || music.EnableCarving);
}
