using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using FreeVideoStudio.App.Services;

namespace FreeVideoStudio.App.Controls;

public sealed class AiProgressPanel : UserControl
{
    internal const string ProgressTag = "AIPROGRESSBAR_01";
    public const double BarHeight = 22;
    public const double CompactBarHeight = 10;
    private readonly ProgressBar _bar;
    private readonly TextBlock _percent;
    private readonly TextBlock _phase;
    private readonly TextBlock _times;
    private readonly DispatcherTimer _timer;
    private AiProgressTracker? _tracker;
    private bool _compact;

    public AiProgressPanel()
    {
        _bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = BarHeight,
            MinHeight = BarHeight,
            CornerRadius = new CornerRadius(BarHeight / 2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _bar[!ProgressBar.ForegroundProperty] = new DynamicResourceExtension("AppAccentBrush");
        _bar[!ProgressBar.BackgroundProperty] = new DynamicResourceExtension("AppPanelBrush");
        AutomationProperties.SetName(_bar, "AI progress");
        _percent = new TextBlock { FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 48, TextAlignment = TextAlignment.Right };
        _percent[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize18");
        _percent[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("AppTextPrimaryBrush");
        _phase = new TextBlock { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _phase[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize12");
        _phase[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("AppTextPrimaryBrush");
        AutomationProperties.SetLiveSetting(_phase, AutomationLiveSetting.Polite);
        _times = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 0, 0) };
        _times[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize12");
        _times[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("AppTextMutedBrush");
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Refresh());
        IsVisible = false;
        Build();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
        AttachedToVisualTree += (_, _) => { if (_tracker != null) _timer.Start(); };
    }

    public bool Compact
    {
        get => _compact;
        set
        {
            if (_compact == value) return;
            _compact = value;
            Build();
        }
    }

    public AiProgressTracker? Tracker => _tracker;

    private void Build()
    {
        Detach(_bar);
        Detach(_percent);
        Detach(_phase);
        Detach(_times);
        if (_compact)
        {
            _bar.Height = _bar.MinHeight = CompactBarHeight;
            _bar.CornerRadius = new CornerRadius(CompactBarHeight / 2);
            _bar.Width = 120;
            _percent.MinWidth = 32;
            _percent[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize11");
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(_bar);
            row.Children.Add(_percent);
            Content = row;
            return;
        }
        _bar.Height = _bar.MinHeight = BarHeight;
        _bar.CornerRadius = new CornerRadius(BarHeight / 2);
        _bar.Width = double.NaN;
        _percent.MinWidth = 48;
        _percent[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize18");
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        top.Children.Add(_bar);
        Grid.SetColumn(_percent, 1);
        top.Children.Add(_percent);
        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        bottom.Children.Add(_phase);
        Grid.SetColumn(_times, 1);
        bottom.Children.Add(_times);
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(top);
        stack.Children.Add(bottom);
        Content = stack;
    }

    private static void Detach(Control c)
    {
        if (c.Parent is Panel p) p.Children.Remove(c);
    }

    public void Track(AiProgressTracker? tracker)
    {
        _tracker = tracker;
        IsVisible = tracker != null;
        if (tracker == null)
        {
            _timer.Stop();
            return;
        }
        Refresh();
        _timer.Start();
    }

    public void Refresh()
    {
        if (_tracker is not { } t) return;
        AiProgressSnapshot s = t.Snapshot();
        _bar.Value = s.Fraction * 100;
        _percent.Text = $"{s.Percent}%";
        _phase.Text = s.StepText + s.Phase;
        string left = s.Finished ? "done" : AiProgressTracker.LeftText(s.Left);
        _times.Text = $"{AiProgressTracker.Clock(s.Elapsed)} so far" + (left.Length > 0 ? " · " + left : string.Empty);
        if (_compact) ToolTip.SetTip(this, $"{s.StepText}{s.Phase}\n{_times.Text}");
        if (s.Finished) _timer.Stop();
    }
}
