using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Controls;

public sealed class AiZoomReviewPanel : UserControl
{
    public const string FixTag = "AIREVIEWPANEL_01";
    public const string KeepText = "Keep";
    public const string DiscardText = "Discard";
    public const string FixTrackingText = "Fix tracking";
    public const string CancelText = "Cancel";
    public const string PlayerFailedText = "The preview could not start. You can still keep or discard the zoom.";
    public const string ReviewHeadline = "Check the results:";
    public const string SoftZoomText = "Soft Zoom In";
    public const string SoftZoomTip = "On: the camera glides into the zoom over half a second before the block and glides back out after it, like Slow Zoom-In on a manual zoom. Off: the zoom starts and ends instantly.";
    public const string ReviewLayoutTag = "AIREVIEWPANEL_02";

    internal const double SeekStepSec = PreviewKeySeek.StepSeconds;
    private const double VideoAspect = 16.0 / 9.0;

    private readonly Action? _onReplay;
    private readonly string? _videoPath;
    private readonly double _startSec;
    private readonly double _durationSec;
    private readonly Func<double, string>? _cropAtTime;
    private readonly MpvVideoView _videoHost;
    private readonly Border _videoBorder;
    private readonly Path _playIcon;
    private readonly Path _pauseIcon;
    private readonly TextBlock _statusText;
    private readonly TextBlock _noteText;
    private readonly TextBlock _elapsedText;
    private readonly Slider _timeline;
    private readonly ToggleSwitch? _softZoomSwitch;
    private double _videoAspect = VideoAspect;
    private Size _videoArea;
    private readonly Button _backBtn;
    private readonly Button _playBtn;
    private readonly Button _fwdBtn;
    private readonly DispatcherTimer? _playbackTimer;
    private Task? _startTask;
    private string? _lastCrop;
    private bool _syncingTimeline;
    private bool _scrubbing;
    private bool _isPlaying = true;
    private bool _playerFailed;
    private bool _stopped;
    private double? _startAtAbsSec;

    public event Action<AiZoomPreviewAction>? ActionChosen;

    public event Action<bool>? SoftZoomChanged;

    internal bool? SoftZoomOn => _softZoomSwitch?.IsChecked;

    internal double VideoAspectForTesting => _videoAspect;

    public double CurrentPlaybackTimeSec { get; private set; }

    internal bool IsPlayingState => _isPlaying;

    internal bool PlayerFailed => _playerFailed;

    internal string StatusTextForTesting => _statusText.Text ?? string.Empty;

    public AiZoomReviewPanel(Action? onReplay, string? usageSummary, string? videoPath, double startSec, double durationSec, Func<double, string>? cropAtTime, bool? softZoom = null)
    {
        _onReplay = onReplay;
        _videoPath = videoPath;
        _startSec = startSec;
        _durationSec = durationSec;
        _cropAtTime = cropAtTime;
        CurrentPlaybackTimeSec = startSec;

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,Auto") };

        var topRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 6) };
        _noteText = new TextBlock
        {
            Name = "AiReviewNoteText",
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeResources.Brush(this, "AppWarningBrush", Brushes.Goldenrod),
            [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize12"),
        };
        AutomationProperties.SetLiveSetting(_noteText, AutomationLiveSetting.Polite);
        _statusText = new TextBlock
        {
            Name = "AiReviewStatusText",
            Text = string.Empty,
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeResources.Brush(this, "AppWarningBrush", Brushes.Goldenrod),
            [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize12"),
        };
        AutomationProperties.SetLiveSetting(_statusText, AutomationLiveSetting.Polite);
        var notes = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        notes.Children.Add(_noteText);
        notes.Children.Add(_statusText);
        topRow.Children.Add(notes);
        if (!string.IsNullOrWhiteSpace(usageSummary))
        {
            var usageBlock = new TextBlock
            {
                Text = usageSummary,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 420,
                Foreground = ThemeResources.Brush(this, "AppTextMutedBrush", Brushes.Gray),
                [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize11"),
            };
            Grid.SetColumn(usageBlock, 1);
            topRow.Children.Add(usageBlock);
        }
        root.Children.Add(topRow);

        var videoArea = new Panel { ClipToBounds = true };
        _videoBorder = new Border
        {
            Width = 720,
            Height = 405,
            Background = ThemeResources.Brush(this, "AppVideoSurfaceBrush", Brushes.Black),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _videoHost = new MpvVideoView
        {
            Name = "AiPreviewModalVideoHost",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _videoBorder.Child = _videoHost;
        videoArea.Children.Add(_videoBorder);
        videoArea.SizeChanged += (_, e) => { _videoArea = e.NewSize; FitVideo(); };
        Grid.SetRow(videoArea, 1);
        root.Children.Add(videoArea);

        var ruler = new ReviewTimelineRuler { Duration = Math.Max(0.1, durationSec), Height = 22, Margin = new Thickness(62, 10, 62, 0), IsHitTestVisible = false };
        Grid.SetRow(ruler, 2);
        root.Children.Add(ruler);

        var timeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("56,*,56"), Margin = new Thickness(0, 0, 0, 4) };
        _elapsedText = new TextBlock { Text = FormatClock(0), VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeResources.Brush(this, "AppTextPrimaryBrush", Brushes.White), [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize11") };
        _timeline = new Slider { Name = "AiReviewTimeline", Minimum = 0, Maximum = Math.Max(0.1, durationSec), Value = 0, Margin = new Thickness(6, 0) };
        ToolTip.SetTip(_timeline, "Click or drag to jump to any moment of this block. Left and Right arrows step 2 seconds.");
        AutomationProperties.SetName(_timeline, "Position in the block");
        _timeline.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty || _syncingTimeline) return;
            SeekTo(_startSec + _timeline.Value);
        };
        _timeline.AddHandler(PointerPressedEvent, (_, _) => _scrubbing = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        _timeline.AddHandler(PointerReleasedEvent, (_, _) => _scrubbing = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        var totalText = new TextBlock { Text = FormatClock(durationSec), VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, Foreground = ThemeResources.Brush(this, "AppTextMutedBrush", Brushes.Gray), [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("AppFontSize11") };
        Grid.SetColumn(_timeline, 1);
        Grid.SetColumn(totalText, 2);
        timeRow.Children.Add(_elapsedText);
        timeRow.Children.Add(_timeline);
        timeRow.Children.Add(totalText);
        Grid.SetRow(timeRow, 3);
        root.Children.Add(timeRow);

        var transport = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 30, Margin = new Thickness(12, 0) };
        _backBtn = new Button { Name = "AiReviewBackBtn", Content = "⏪ 2s", MinWidth = 70, MinHeight = 36, HorizontalContentAlignment = HorizontalAlignment.Center };
        _backBtn.Classes.Add("Secondary");
        ToolTip.SetTip(_backBtn, "Go back 2 seconds (Left arrow).");
        AutomationProperties.SetName(_backBtn, "Back 2 seconds");
        _backBtn.Click += (_, _) => SeekBy(-SeekStepSec);
        _playIcon = new Path { Stretch = Stretch.Uniform, IsVisible = false };
        _pauseIcon = new Path { Stretch = Stretch.Uniform };
        _playIcon.Bind(Path.DataProperty, _playIcon.GetResourceObservable("AppPlayIconGeometry"));
        _pauseIcon.Bind(Path.DataProperty, _pauseIcon.GetResourceObservable("AppPauseIconGeometry"));
        _playIcon.Bind(Shape.FillProperty, _playIcon.GetResourceObservable("AppOnAccentTextBrush"));
        _pauseIcon.Bind(Shape.FillProperty, _pauseIcon.GetResourceObservable("AppOnAccentTextBrush"));
        var iconPanel = new Panel { Width = 18, Height = 18 };
        iconPanel.Children.Add(_playIcon);
        iconPanel.Children.Add(_pauseIcon);
        _playBtn = new Button
        {
            Name = "AiReviewPlayPauseBtn",
            Content = iconPanel,
            MinWidth = 70,
            MinHeight = 36,
            Padding = new Thickness(16, 8),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _playBtn.Classes.Add("Primary");
        ToolTip.SetTip(_playBtn, "Play or pause (Space). At the end it starts again from the beginning.");
        AutomationProperties.SetName(_playBtn, "Play or pause");
        _playBtn.Click += (_, _) => HandleReplay();
        _fwdBtn = new Button { Name = "AiReviewForwardBtn", Content = "2s ⏩", MinWidth = 70, MinHeight = 36, HorizontalContentAlignment = HorizontalAlignment.Center };
        _fwdBtn.Classes.Add("Secondary");
        ToolTip.SetTip(_fwdBtn, "Go forward 2 seconds (Right arrow).");
        AutomationProperties.SetName(_fwdBtn, "Forward 2 seconds");
        _fwdBtn.Click += (_, _) => SeekBy(SeekStepSec);
        transport.Children.Add(_backBtn);
        transport.Children.Add(_playBtn);
        transport.Children.Add(_fwdBtn);

        var bottomRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 4, 0, 0) };
        var discardBtn = new Button { Name = "AiReviewDiscardBtn", Content = DiscardText, MinWidth = 100, MinHeight = 40 };
        discardBtn.Classes.Add("Danger");
        ToolTip.SetTip(discardBtn, "Throws this AI zoom away. Your block stays as it was.");
        discardBtn.Click += (_, _) => Choose(AiZoomPreviewAction.Discard);
        bottomRow.Children.Add(discardBtn);

        Grid.SetColumn(transport, 1);
        bottomRow.Children.Add(transport);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Spacing = 10 };
        if (softZoom.HasValue)
        {
            _softZoomSwitch = new ToggleSwitch
            {
                Name = "AiReviewSoftZoomSwitch",
                IsChecked = softZoom.Value,
                OnContent = SoftZoomText,
                OffContent = SoftZoomText,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            };
            ToolTip.SetTip(_softZoomSwitch, SoftZoomTip);
            AutomationProperties.SetName(_softZoomSwitch, SoftZoomText);
            _softZoomSwitch.IsCheckedChanged += (_, _) =>
            {
                _lastCrop = null;
                SoftZoomChanged?.Invoke(_softZoomSwitch.IsChecked == true);
            };
            btnRow.Children.Add(_softZoomSwitch);
        }
        var fixBtn = new Button { Name = "AiReviewFixTrackingBtn", Content = FixTrackingText, MinWidth = 140, MinHeight = 44, HorizontalContentAlignment = HorizontalAlignment.Center };
        fixBtn.Classes.Add("Secondary");
        ToolTip.SetTip(fixBtn, "Pause where it went wrong, then press this to point at the right target there. Your marks are kept.");
        fixBtn.Click += (_, _) => Choose(AiZoomPreviewAction.FixTracking);
        var keepBtn = new Button { Name = "AiReviewKeepBtn", Content = KeepText, MinWidth = 140, MinHeight = 44, HorizontalContentAlignment = HorizontalAlignment.Center };
        keepBtn.Classes.Add("Success");
        ToolTip.SetTip(keepBtn, "Keeps this AI zoom on the block. Ctrl+Z takes it off again.");
        keepBtn.Click += (_, _) => Choose(AiZoomPreviewAction.Keep);
        btnRow.Children.Add(fixBtn);
        btnRow.Children.Add(keepBtn);
        Grid.SetColumn(btnRow, 2);
        bottomRow.Children.Add(btnRow);
        Grid.SetRow(bottomRow, 4);
        root.Children.Add(bottomRow);

        Content = root;

        if (!string.IsNullOrEmpty(_videoPath) && _durationSec > 0)
        {
            _playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _playbackTimer.Tick += (_, _) => OnPlaybackTick();
        }
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => StartAsync().Forget(), DispatcherPriority.Background);
    }

    public void SetNote(string? text)
    {
        _noteText.Text = text ?? string.Empty;
        _noteText.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    public void StartAt(double absSec) => _startAtAbsSec = absSec;

    public Task StartAsync() => _startTask ??= StartCoreAsync();

    private async Task StartCoreAsync()
    {
        if (string.IsNullOrEmpty(_videoPath) || _durationSec <= 0 || _stopped) return;
        try
        {
            string mpvPath = BinaryPathResolver.Resolve("mpv.exe", "frontend", "binaries", "backend");
            if (!System.IO.File.Exists(mpvPath))
            {
                ShowPlayerFailed("mpv.exe was not found at " + mpvPath);
                return;
            }
            await _videoHost.StartMpvProcessAsync(mpvPath);
            if (_videoHost.IpcClient == null)
            {
                ShowPlayerFailed("The player did not start.");
                return;
            }
            double startAt = Math.Clamp(_startAtAbsSec ?? _startSec, _startSec, _startSec + Math.Max(0, _durationSec - 0.05));
            await _videoHost.IpcClient.LoadFileAsync(_videoPath, startAt);
            await _videoHost.IpcClient.SetPropertyAsync("time-pos", startAt.ToString(CultureInfo.InvariantCulture));
            SyncTimeline(startAt);
            await _videoHost.IpcClient.SetPropertyAsync("pause", "no");
            TogglePlaybackState(true);
            _playbackTimer?.Start();
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            ShowPlayerFailed(ex.Message);
        }
    }

    internal void ShowPlayerFailed(string reason)
    {
        RuntimeLog.Info("AiReview", $"{FixTag}: preview player failed: {reason}");
        _playerFailed = true;
        TogglePlaybackState(false);
        _statusText.Text = PlayerFailedText;
        _statusText.IsVisible = true;
        _backBtn.IsEnabled = false;
        _playBtn.IsEnabled = false;
        _fwdBtn.IsEnabled = false;
        _timeline.IsEnabled = false;
    }

    public async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;
        _playbackTimer?.Stop();
        if (_videoHost.IpcClient != null) CurrentPlaybackTimeSec = _videoHost.IpcClient.CurrentTime;
        try { await _videoHost.ShutdownAsync(); } catch (Exception ex) { RuntimeLog.Swallowed(ex); }
    }

    private void Choose(AiZoomPreviewAction action)
    {
        if (_videoHost.IpcClient != null)
        {
            CurrentPlaybackTimeSec = _videoHost.IpcClient.CurrentTime;
            _videoHost.IpcClient.SetPropertyAsync("pause", "yes").Forget();
        }
        ActionChosen?.Invoke(action);
    }

    public bool HandleKey(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || _playerFailed) return false;
        switch (e.Key)
        {
            case Key.Space:
                HandleReplay();
                return true;
            case Key.Left:
                SeekBy(-SeekStepSec);
                return true;
            case Key.Right:
                SeekBy(SeekStepSec);
                return true;
            default:
                return false;
        }
    }

    internal static string FormatClock(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return ts.ToString(ts.TotalHours >= 1 ? @"h\:mm\:ss\.f" : @"m\:ss\.f", CultureInfo.InvariantCulture);
    }

    internal static (double W, double H) FitSixteenNine(double availW, double availH) => FitAspect(availW, availH, VideoAspect);

    internal static (double W, double H) FitAspect(double availW, double availH, double aspect)
    {
        if (availW <= 0 || availH <= 0 || aspect <= 0) return (0, 0);
        double w = Math.Min(availW, availH * aspect);
        return (Math.Floor(w), Math.Floor(w / aspect));
    }

    internal static double? CropAspect(string? crop)
    {
        if (string.IsNullOrEmpty(crop)) return null;
        int plus = crop.IndexOf('+');
        string size = plus > 0 ? crop[..plus] : crop;
        int x = size.IndexOf('x');
        if (x <= 0) return null;
        if (!double.TryParse(size[..x], NumberStyles.Float, CultureInfo.InvariantCulture, out double w)) return null;
        if (!double.TryParse(size[(x + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double h)) return null;
        return w > 0 && h > 0 ? w / h : null;
    }

    private void FitVideo()
    {
        var (w, h) = FitAspect(_videoArea.Width, _videoArea.Height, _videoAspect);
        if (w < 90 || h < 90) return;
        if (Math.Abs(_videoBorder.Width - w) < 0.5 && Math.Abs(_videoBorder.Height - h) < 0.5) return;
        _videoBorder.Width = w;
        _videoBorder.Height = h;
    }

    internal void ApplyCropAspect(string? crop)
    {
        double aspect = CropAspect(crop) ?? VideoAspect;
        if (Math.Abs(aspect - _videoAspect) < 0.01) return;
        _videoAspect = aspect;
        FitVideo();
    }

    private void SeekBy(double deltaSec)
    {
        double cur = _videoHost.IpcClient?.CurrentTime ?? (_startSec + _timeline.Value);
        SeekTo(cur + deltaSec);
    }

    private void SeekTo(double absSec)
    {
        double target = Math.Clamp(absSec, _startSec, _startSec + Math.Max(0, _durationSec - 0.05));
        SyncTimeline(target);
        CurrentPlaybackTimeSec = target;
        if (_videoHost.IpcClient == null) return;
        _videoHost.IpcClient.SetPropertyAsync("time-pos", target.ToString(CultureInfo.InvariantCulture)).Forget();
    }

    private void SyncTimeline(double absSec)
    {
        double rel = Math.Clamp(absSec - _startSec, 0, Math.Max(0, _durationSec));
        _elapsedText.Text = FormatClock(rel);
        if (_scrubbing) return;
        _syncingTimeline = true;
        _timeline.Value = rel;
        _syncingTimeline = false;
    }

    private void OnPlaybackTick()
    {
        if (_videoHost.IpcClient == null) return;
        double cur = _videoHost.IpcClient.CurrentTime;
        CurrentPlaybackTimeSec = cur;
        double loopEndSec = _startSec + _durationSec;
        SyncTimeline(cur);
        if (cur >= loopEndSec && !_videoHost.IpcClient.IsPaused)
        {
            _videoHost.IpcClient.SetPropertyAsync("pause", "yes").Forget();
            SetPlaybackEnded();
        }
        if (_cropAtTime != null)
        {
            string crop = _cropAtTime(cur) ?? "";
            if (crop != _lastCrop)
            {
                _lastCrop = crop;
                ApplyCropAspect(crop);
                _videoHost.IpcClient.SetPropertyAsync("video-crop", crop).Forget();
            }
        }
    }

    private void HandleReplay()
    {
        if (_videoHost.IpcClient != null && !string.IsNullOrEmpty(_videoPath) && _durationSec > 0)
        {
            double cur = _videoHost.IpcClient.CurrentTime;
            double loopEndSec = _startSec + _durationSec;
            if (!_videoHost.IpcClient.IsPaused && cur < loopEndSec - 0.1)
            {
                _videoHost.IpcClient.SetPropertyAsync("pause", "yes").Forget();
                TogglePlaybackState(false);
                return;
            }
            if (cur >= loopEndSec - 0.1)
            {
                _videoHost.IpcClient.SetPropertyAsync("time-pos", _startSec.ToString(CultureInfo.InvariantCulture)).Forget();
                SyncTimeline(_startSec);
            }
            _videoHost.IpcClient.SetPropertyAsync("pause", "no").Forget();
            TogglePlaybackState(true);
            return;
        }
        _onReplay?.Invoke();
    }

    public void SetPlaybackEnded() => TogglePlaybackState(false);

    public void TogglePlaybackState(bool isPlaying)
    {
        _isPlaying = isPlaying;
        _playIcon.IsVisible = !isPlaying;
        _pauseIcon.IsVisible = isPlaying;
    }
}
