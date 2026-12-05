using Avalonia;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Ipc;
using FreeVideoStudio.Core.Media;
using System.Diagnostics;
using System.IO;
using System;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Threading.Tasks;

using System.Globalization;
using FreeVideoStudio.Core.Abstractions;
namespace FreeVideoStudio.App;

public class FileNameConverter : Avalonia.Data.Converters.IValueConverter
{
    public static readonly FileNameConverter Instance = new();
    public object? Convert(object? v, Type t, object? p, CultureInfo c) => v is string s ? System.IO.Path.GetFileName(s) : v?.ToString() ?? "";
    public object? ConvertBack(object? v, Type t, object? p, CultureInfo c) => v;
}

internal sealed record VideoFileFingerprint(string Path, long SizeBytes, DateTime LastWriteUtc, string Sha256);

public partial class VideoMergerWindow : Window, Services.IToolNavigationResultSource
{
    public double MergerVolume { get; set; } = 100;
    private MpvVideoView? _videoHost;
    private bool _isSeeking = false;
    private double? _nextSeekTarget = null;
    private bool _isTimerUpdatingSlider = false;
    private bool _isTimelineDrawn = false;
    public ObservableCollection<string> VideoQueue { get; } = new();

    public static readonly Avalonia.StyledProperty<bool> HasVideosProperty =
        Avalonia.AvaloniaProperty.Register<VideoMergerWindow, bool>(nameof(HasVideos), false);
    public bool HasVideos
    {
        get => GetValue(HasVideosProperty);
        set => SetValue(HasVideosProperty, value);
    }

    public static readonly Avalonia.StyledProperty<double> QualitySliderValueProperty =
        Avalonia.AvaloniaProperty.Register<VideoMergerWindow, double>(nameof(QualitySliderValue), 19.0);
    public double QualitySliderValue
    {
        get => GetValue(QualitySliderValueProperty);
        set => SetValue(QualitySliderValueProperty, value);
    }

    public static readonly Avalonia.StyledProperty<double> MainSpeedSliderValueProperty =
        Avalonia.AvaloniaProperty.Register<VideoMergerWindow, double>(nameof(MainSpeedSliderValue), 10.0);
    public double MainSpeedSliderValue
    {
        get => GetValue(MainSpeedSliderValueProperty);
        set => SetValue(MainSpeedSliderValueProperty, value);
    }

    private MusicWizardResult? _musicResult;

    private bool _isSafeToClose = false;
    internal bool IsSafeToClose { get => _isSafeToClose; set => _isSafeToClose = value; }
    private MergerWorker? _activeMergerWorker;
    private System.Threading.CancellationTokenSource? _mergeCts;

    private Avalonia.Threading.DispatcherTimer? _playbackTimer;
    private readonly ApplicationPaths _paths = ApplicationPaths.CreateDefault();

    private double _baseSpeed = 1.0;

    private string? _outputDirectory;
    private string _ffprobePath = "";

    private double _cachedTotalDurationSec = 0;
    private Services.OutputSizeEstimator? _mergerSizeEstimator;
    private Services.LatestEstimateWorker<Services.MergerSizeRequest>? _mergerSizeWorker;
    private Services.MergerSizeRequest? _lastMergerSizeRequest;
    private Services.EstimateMedia[]? _knownSizeSources;

    private bool _musicIsStale = false;
    private string _musicQueueSignature = "";

    private readonly object _videoFingerprintLock = new();
    private readonly Dictionary<string, Task<VideoFileFingerprint?>> _videoFingerprintTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Threading.SemaphoreSlim _videoHashSemaphore = new(1, 1);

    private readonly System.Threading.SemaphoreSlim _externalDropGate = new(1, 1);
    private readonly FreeVideoStudio.Core.Infrastructure.RecoveryManager _recovery = new FreeVideoStudio.Core.Infrastructure.RecoveryManager(FreeVideoStudio.Core.Infrastructure.ApplicationPaths.CreateDefault());

    public VideoMergerWindow()
    {
        InitializeComponent();
        Title = $"Free Video Studio - Video Merger v{DeploymentLifecycle.GetCurrentVersion()}";

        Controls.WindowResizeGrip.Attach(this, "Drag to resize the Video Merger");
        _recovery.AcquireLock();
        FreeVideoStudio.App.WindowBoundsHelper.Track(this, "VideoMergerBounds", fitDisplayOnFirstRun: true);

        _ffprobePath = FreeVideoStudio.Core.Infrastructure.BinaryPathResolver.Resolve("ffprobe.exe", "backend", "binaries");

        this.Loaded += (s, e) => Controls.CoachOverlay.Register(this, Controls.CoachTours.MergerKey, Controls.CoachTours.Merger);

        this.Loaded += (s, e) =>
        {
            StartPreviewInitialization();
        };

        _playbackTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _playbackTimer.Tick += PlaybackTimer_Tick;
        _playbackTimer.Start();

        InitializeControls();
        WireUpEvents();
        InitializeSliders();
        LoadOutputDirectoryAsync().Forget();

        Win32FileDropInterop.Attach(this, paths => AddExternalVideosAsync(paths).Forget());
    }

    private void InitializeControls()
    {
        var videoList = VideoListCtl;
        if (videoList != null)
        {
            videoList.ItemsSource = VideoQueue;
            videoList.SelectionChanged += (s, e) =>
            {
                if (videoList.SelectedItem is string path && _videoHost?.IpcClient != null)
                {
                    StartAutoPreview(path);
                }
                UpdateQueueState();
                UpdatePreviewAvailable();
            };
            videoList.AddHandler(Avalonia.Input.DragDrop.DragOverEvent, VideoList_DragOver);
            videoList.AddHandler(Avalonia.Input.DragDrop.DragLeaveEvent, VideoList_DragLeave);
            videoList.AddHandler(Avalonia.Input.DragDrop.DropEvent, VideoList_Drop);
            videoList.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent, VideoList_PointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            videoList.AddHandler(Avalonia.Input.InputElement.PointerMovedEvent, VideoList_PointerMoved, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            videoList.AddHandler(Avalonia.Input.InputElement.PointerReleasedEvent, VideoList_PointerReleased, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            videoList.AddHandler(Avalonia.Input.InputElement.PointerCaptureLostEvent, VideoList_PointerCaptureLost, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        }
        VideoQueue.CollectionChanged += VideoQueue_CollectionChanged;

        var timelineSlider = this.FindControl<Slider>("TimelineSlider");
        var timelineOverlay = this.FindControl<Border>("TimelineOverlay");
        var canvas = this.FindControl<Avalonia.Controls.Canvas>("TimelineMarkersCanvas");

        Controls.TimelineKnob.Attach(canvas, timelineSlider); AttachMergerPlayhead(canvas, timelineSlider);

        if (timelineSlider != null)
        {
            timelineSlider.ValueChanged += (s, e) =>
            {
                if (!_isTimerUpdatingSlider)
                {
                    double duration = PreviewDurationSec();
                    if (duration > 0)
                    {
                        double targetTime = (e.NewValue / 100.0) * duration;
                        _ = SeekPreview(targetTime);
                    }
                }
            };
        }
        if (timelineOverlay != null && canvas != null && timelineSlider != null)
        {
            bool isScrubbing = false;
            timelineOverlay.PointerPressed += (s, e) => {
                if (e.GetCurrentPoint(timelineOverlay).Properties.IsLeftButtonPressed && IsOnSeekRows(e, canvas)) {
                    isScrubbing = true;
                    e.Pointer.Capture(timelineOverlay);
                    SeekTimelineFromPointer(e, canvas, timelineSlider);
                }
            };
            timelineOverlay.PointerMoved += (s, e) => {
                if (isScrubbing && e.GetCurrentPoint(timelineOverlay).Properties.IsLeftButtonPressed) {
                    SeekTimelineFromPointer(e, canvas, timelineSlider);
                }
            };
            timelineOverlay.PointerReleased += (s, e) => {
                isScrubbing = false;
                e.Pointer.Capture(null);
            };
        }
    }

    private void SeekTimelineFromPointer(Avalonia.Input.PointerEventArgs e, Avalonia.Controls.Canvas timelineCanvas, Slider timelineSlider)
    {
        double duration = PreviewDurationSec();
        double width = timelineCanvas.Bounds.Width;
        if (duration <= 0 || width <= 0) return;

        double x = Math.Clamp(e.GetPosition(timelineCanvas).X, 0, width);
        double sliderValue = (x / width) * 100.0;
        double targetTime = (sliderValue / 100.0) * duration;

        try
        {
            _isTimerUpdatingSlider = true;
            timelineSlider.Value = sliderValue;
        }
        finally
        {
            _isTimerUpdatingSlider = false;
        }

        _ = SeekPreview(targetTime);
        e.Handled = true;
    }

    private void WireUpEvents()
    {
        var returnBtn = this.FindControl<MenuItem>("MenuReturnToApp");
        if (returnBtn != null) returnBtn.Click += async (s, e) => await ReturnToMainAppAsync();

        var menuExit = this.FindControl<MenuItem>("MenuExit");
        if (menuExit != null) menuExit.Click += (s, e) => { ShutdownVideoPipelineForProcessExit(); Environment.Exit(0); };

        var mergerHelpBtn = this.FindControl<Button>("MergerHelpButton");
        if (mergerHelpBtn != null) mergerHelpBtn.Click += (s, e) => Controls.CoachOverlay.Replay(this);

        var returnToMainBtn = this.FindControl<Button>("ReturnToMainAppButton");
        if (returnToMainBtn != null) returnToMainBtn.Click += async (s, e) => await ReturnToMainAppAsync();

        var playPauseBtn = this.FindControl<Button>("PlayPauseButton");
        if (playPauseBtn != null)
        {
            playPauseBtn.Click += (s, e) =>
            {
                TakeManualControl();
                if (_videoHost?.IpcClient != null)
                    _videoHost.IpcClient.SetPropertyAsync("pause", _videoHost.IpcClient.IsPaused ? "no" : "yes").Forget();
            };
        }

        var fastBackwardBtn = this.FindControl<Button>("FastBackwardButton");
        if (fastBackwardBtn != null)
        {
            fastBackwardBtn.Click += (s, e) =>
            {
                TakeManualControl();
                if (_videoHost?.IpcClient != null)
                {
                    double target = Math.Max(0, PreviewPositionSec() - 10);
                    _ = SeekPreview(target);
                }
            };
        }

        var fastForwardBtn = this.FindControl<Button>("FastForwardButton");
        if (fastForwardBtn != null)
        {
            fastForwardBtn.Click += (s, e) =>
            {
                TakeManualControl();
                if (_videoHost?.IpcClient != null)
                {
                    double dur = PreviewDurationSec();
                    double target = dur > 0 ? Math.Min(dur, PreviewPositionSec() + 10) : PreviewPositionSec() + 10;
                    _ = SeekPreview(target);
                }
            };
        }

        var overlayLayer = OverlayLayerCtl;
        if (overlayLayer != null)
        {
            overlayLayer.CancelRequested += (_, _) =>
            {
                if (_mergeCts != null && !_mergeCts.IsCancellationRequested)
                {
                    RuntimeLog.Info("MERGER", "User requested merge cancellation.");
                    SetQueueStatus("Canceling merge...", false);
                    _mergeCts.Cancel();
                    _activeMergerWorker?.Cancel();
                }
            };
        }

        var addBtn = this.FindControl<Button>("AddVideoButton");
        if (addBtn != null) addBtn.Click += (s, e) => OnAddVideoClicked();

        var menuAddVideo = this.FindControl<MenuItem>("MenuAddVideo");
        if (menuAddVideo != null) menuAddVideo.Click += (s, e) => OnAddVideoClicked();

        var menuOutputFolder = MenuOutputFolderCtl;
        if (menuOutputFolder != null) menuOutputFolder.Click += async (s, e) => OnChooseOutputFolder();

        var menuSettings = this.FindControl<MenuItem>("MenuSettings");
        if (menuSettings != null)
        {
            menuSettings.Click += async (s, e) =>
            {
                var settingsWin = new FreeVideoStudio.App.Controls.SettingsWindow(Services.SettingsWindowServices.CreateDefault());
                if (await settingsWin.ShowDialog<bool>(this)) SyncFromSavedSettings();
            };
        }

        var menuAbout = this.FindControl<MenuItem>("MenuAbout");
        if (menuAbout != null)
        {
            menuAbout.Click += async (s, e) =>
            {
                if (await FreeVideoStudio.App.Controls.SettingsWindow.ShowAboutAsync(this)) SyncFromSavedSettings();
            };
        }

        var menuRemoveSelected = this.FindControl<MenuItem>("MenuRemoveSelected");
        if (menuRemoveSelected != null)
        {
            menuRemoveSelected.Click += async (s, e) =>
            {
                await RequestRemoveSelectedAsync();
            };
        }

        var menuClearAll = this.FindControl<MenuItem>("MenuClearAll");
        if (menuClearAll != null)
        {
            menuClearAll.Click += async (s, e) =>
            {
                if (!FreeVideoStudio.App.Infrastructure.SettingsManager.Instance.ConfirmVideoMergerClearAll)
                {
                    VideoQueue.Clear();
                }
                else
                {
                    var dlg = new FreeVideoStudio.App.Controls.ConfirmDialogWindow();
                    dlg.SetTitle("Clear All");
                    dlg.SetMessage("Remove ALL videos from the queue and start over?\nThis cannot be undone.");
                    dlg.SetButtonText("YES, CLEAR ALL", "CANCEL");
                    await dlg.ShowDialog(this);
                    if (dlg.Result)
                        VideoQueue.Clear();
                }
            };
        }

        var addMusicBtn = AddMusicButtonCtl;
        if (addMusicBtn != null)
        {
            addMusicBtn.Click += async (s, e) =>
            {
                try
                {
                    await OnAddMusicClickedAsync();
                }
                catch (Exception ex)
                {
                    RuntimeLog.Fail("MERGER", $"Add Music failed: {ex.Message}");
                    SetQueueStatus("Could not open the music wizard. Please try again.", true);
                }
            };
        }

        var removeBtn = this.FindControl<Button>("RemoveVideoButton");
        if (removeBtn != null)
        {
            removeBtn.Click += (s, e) =>
            {
                OnToolbarRemoveFlyoutOpened();
                RequestRemoveClipsAsync(TakeToolbarRemoveIds()).Forget();
            };
        }

        var moveUpBtn = this.FindControl<Button>("MoveUpButton");
        if (moveUpBtn != null) moveUpBtn.Click += (s, e) => MoveVideo(-1);

        var moveDownBtn = this.FindControl<Button>("MoveDownButton");
        if (moveDownBtn != null) moveDownBtn.Click += (s, e) => MoveVideo(1);

        var mergeBtn = this.FindControl<Button>("MergeButton");
        if (mergeBtn != null) mergeBtn.Click += async (s, e) => await OnMergeClicked(mergeBtn);

        WireQueueContextMenu();
        InitializeScraper();

        WireUpVolumeSlider();
        AttachTitleBarDrag();
        AddHandler(Avalonia.Input.InputElement.KeyDownEvent, MergerKeyDownHandler, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        UpdateQueueState();
    }

    private void ExecuteRemoveSelected()
    {
        var ids = TakeToolbarRemoveIds();
        if (ids.Count == 0) ids = SelectedQueueClipIds();
        RemoveQueueClips(ids);
    }

    private void VideoQueue_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        UpdateQueueState();
        InvalidateMusicIfStale();
        DebouncedQualityProbe();
        ScheduleTimelineRebuild();

        PublishQueueToProject();
    }

    private void PublishQueueToProject()
        => NoteEdlChanged();

    private void MoveVideo(int direction)
    {
        var ids = SelectedQueueClipIds();
        MoveQueueClips(ids, direction);
    }

    private void InitializeSliders()
    {
        var qualitySlider = this.FindControl<FreeVideoStudio.App.Controls.SpinningWheelSlider>("QualitySlider");
        if (qualitySlider != null)
        {
            qualitySlider.SetRange(0, 19);
            var qualityLabels = new System.Collections.Generic.List<string>();
            for (int i = 0; i < 20; i++) qualityLabels.Add($"{(i + 1) * 5}%");
            qualitySlider.SetLabels(qualityLabels);
            qualitySlider.Value = 19;
            QualitySliderValue = 19.0;
            qualitySlider.ValueChanged += (s, v) => { QualitySliderValue = v; DebouncedQualityProbe(); };
            qualitySlider.ValueChangeCompleted += (s, v) => RuntimeLog.Info("UI", $"Quality slider set to {(v + 1) * 5}%");
        }
        UpdateQualityProbe();

        var speedSlider = this.FindControl<FreeVideoStudio.App.Controls.SpinningWheelSlider>("MainSpeedSlider");
        if (speedSlider != null)
        {
            speedSlider.SetRange(1, 40);
            var speedLabels = new System.Collections.Generic.List<string>();
            for (int i = 1; i <= 40; i++) speedLabels.Add((i / 10.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "x");
            speedSlider.SetLabels(speedLabels);
            speedSlider.Value = 10;
            MainSpeedSliderValue = 10.0;
            SpeedPresetButtons.ConfigureBaseButton(this, SpeedPresetButtons.NativeDefaultSpeed, "Set speed to the app default 1.1x");
            SpeedPresetButtons.WirePresetButtons(this, SpeedPresetButtons.NativeDefaultSpeed, ApplySpeedPreset);
            speedSlider.ValueChanged += (s, v) =>
            {
                _baseSpeed = v / 10.0;
                MainSpeedSliderValue = v;
                if (_videoHost?.IpcClient != null)
                    _videoHost?.IpcClient?.SetPropertyAsync("speed", _baseSpeed.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)).Forget();
                UpdateSpeedLabel();
                UpdateEstimatedSize();
                UpdateNormalizeInfo();
            };
        }
        UpdateSpeedLabel();
        UpdateNormalizeInfo();
    }

    private void DebouncedQualityProbe() => UpdateEstimatedSize();

    private void InvalidateMusicIfStale()
    {
        if (_musicResult == null) return;

        string currentSig = string.Join("|", VideoQueue);
        if (currentSig != _musicQueueSignature)
        {
            _musicIsStale = true;
            var addMusicBtn = AddMusicButtonCtl;
            if (addMusicBtn != null)
            {
                addMusicBtn.Content = "⚠ MUSIC STALE — RE-SETUP";
                addMusicBtn.Classes.Clear();
                addMusicBtn.Classes.Add("Danger");
                ToolTip.SetTip(addMusicBtn, "The video queue changed after music was set up. Click to re-configure music.");
            }
            SetQueueStatus("⚠ Music setup is stale — queue changed. Re-run Add Music before merging.", true);
        }

        UpdatePreviewAvailable();
        UpdateEstimatedSize();
    }

    private void UpdateNormalizeInfo()
    {
        var info = this.FindControl<TextBlock>("NormalizeInfoText");
        if (info == null) return;
        if (VideoQueue.Count > 0)
            info.Text = "Output: 1920×1080 @ 60fps";
        else
            info.Text = "";
    }

    private void UpdateOutputPathDisplay()
    {
        var pathText = this.FindControl<TextBlock>("OutputPathText");
        if (pathText == null) return;
        if (!string.IsNullOrEmpty(_outputDirectory))
            pathText.Text = "→ " + System.IO.Path.GetFileName(_outputDirectory);
    }

    private void UpdatePreviewAvailable()
    {
        var vl = VideoListCtl;
        bool hasVideo = _videoHost?.IpcClient != null && vl?.SelectedItem is string && VideoQueue.Count > 0;
        var noVideo = this.FindControl<Border>("NoVideoOverlay");
        var timelineOverlay = this.FindControl<Border>("TimelineOverlay");
        var playBtn = this.FindControl<Button>("PlayPauseButton");
        var ffBtn = this.FindControl<Button>("FastForwardButton");
        var fbBtn = this.FindControl<Button>("FastBackwardButton");

        if (noVideo != null) noVideo.IsVisible = !hasVideo;
        if (timelineOverlay != null) timelineOverlay.IsVisible = hasVideo;
        if (playBtn != null) playBtn.IsEnabled = hasVideo;
        if (ffBtn != null) ffBtn.IsEnabled = hasVideo;
        if (fbBtn != null) fbBtn.IsEnabled = hasVideo;
    }

    private void ApplySpeedPreset(double speed)
    {
        var speedSlider = this.FindControl<FreeVideoStudio.App.Controls.SpinningWheelSlider>("MainSpeedSlider");
        SpeedPresetButtons.SetSpinningWheelValue(speedSlider, speed);
        _baseSpeed = PlaybackSpeed.Clamp(speed);
        MainSpeedSliderValue = (int)Math.Round(_baseSpeed * 10.0, MidpointRounding.AwayFromZero);
        if (_videoHost?.IpcClient != null)
            _videoHost.IpcClient.SetPropertyAsync("speed", _baseSpeed.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)).Forget();
        UpdateSpeedLabel();
        UpdateEstimatedSize();
    }

    internal double BaseSpeedForTesting => _baseSpeed;
    internal void ApplySpeedPresetForTesting(double speed) => ApplySpeedPreset(speed);

    private void UpdateQualityProbe() => UpdateEstimatedSize();

    private List<string> SnapshotVideoQueue() => new(VideoQueue);

    private void UpdateEstimatedSize()
    {
        _mergerSizeEstimator ??= new Services.OutputSizeEstimator(() => _ffprobePath);
        _mergerSizeWorker ??= new Services.LatestEstimateWorker<Services.MergerSizeRequest>(
            _mergerSizeEstimator.EstimateMergerAsync, PaintSizeEstimate,
            action => Avalonia.Threading.Dispatcher.UIThread.Post(action), Services.OutputSizeEstimator.QuickMergerEstimate);
        int quality = (this.FindControl<Controls.SpinningWheelSlider>("QualitySlider")?.Value + 1) * 5 ?? 100;
        var request = new Services.MergerSizeRequest(VideoQueue.ToArray(), _baseSpeed, quality, _knownSizeSources, EdlOutputSec());
        if (_lastMergerSizeRequest is { } previous && previous.Speed == request.Speed && previous.OutputSeconds == request.OutputSeconds &&
            previous.Quality == request.Quality && previous.Paths.SequenceEqual(request.Paths)) return;
        bool queueChanged = _lastMergerSizeRequest == null || !_lastMergerSizeRequest.Paths.SequenceEqual(request.Paths);
        _lastMergerSizeRequest = request;
        if (queueChanged)
        {
            var size = this.FindControl<TextBlock>("EstimatedSizeText");
            if (size != null) size.Text = request.Paths.Length == 0 ? "—" : "Calculating…";
            var length = this.FindControl<TextBlock>("EstimatedLengthText");
            if (length != null) length.Text = "—";
            _cachedTotalDurationSec = 0;
        }
        _mergerSizeWorker.Request(request);
    }

    private void PaintSizeEstimate(Services.OutputSizeEstimate estimate)
    {
        var size = this.FindControl<TextBlock>("EstimatedSizeText");
        if (size != null)
        {
            size.Text = estimate.Text;
            ToolTip.SetTip(size, "Estimated size of the finished video, including sound. The actual file size may differ.");
        }
        var length = this.FindControl<TextBlock>("EstimatedLengthText");
        if (length != null) length.Text = estimate.DurationSeconds > 0 ? FormatDuration(estimate.DurationSeconds) : "—";
        PaintMergedLength();
        _cachedTotalDurationSec = estimate.Sources?.Sum(s => s.Duration) ?? 0;
        _knownSizeSources = estimate.Sources?.ToArray();
        _clipDurations.Clear();
        if (estimate.Sources != null)
            foreach (var media in estimate.Sources) _clipDurations[media.Path] = media.Duration;

        int quality = _lastMergerSizeRequest?.Quality ?? 100;
        var label = this.FindControl<TextBlock>("QualityLabel");
        if (label == null) return;
        if (quality >= 100) { label.Text = "100% — Lossless"; return; }
        if (!estimate.Megabytes.HasValue) { label.Text = $"{quality}%"; return; }
        double bpp = estimate.VideoKbps * 1000 / (1920.0 * 1080 * 60 * 1.5);
        string description = bpp switch
        {
            < 0.02 => "Unwatchable", < 0.04 => "Pixelated", < 0.06 => "Blurry",
            < 0.1 => "Clear", < 0.15 => "Sharp", < 0.25 => "Crisp-Clear", _ => "Lifelike"
        };
        label.Text = $"{quality}% — {description}";
    }

    private static string FormatDuration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0) return "\u2014";

        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes}:{ts.Seconds:00}";
    }

    private void UpdateSpeedLabel() { Infrastructure.SpeedLabel.Apply(this, _baseSpeed); NoteEdlChanged(); }

    private void WireUpVolumeSlider()
    {
        Infrastructure.MasterVolumeUi.Bind(this, VolumeSliderCtl,
            this.FindControl<TextBlock>("VolumeBadgeText"),
            this.FindControl<Avalonia.Controls.Shapes.Path>("VolumeSpeakerIcon"),
            this.FindControl<Button>("SpeakerHitBox"),
            ApplyPreviewPlayersVolume,
            onUserTouch: TakeManualControl);
    }

    private async void OnAddVideoClicked()
    {
        RuntimeLog.Info("UI", "User clicked Add Video in Video Merger.");
        var topLevel = Avalonia.Controls.TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var options = new FilePickerOpenOptions
        {
            Title = "Add Videos to Merger",
            AllowMultiple = true,
            FileTypeFilter = new[] { new FilePickerFileType("Video Files") { Patterns = new[] { "*.mp4", "*.mkv", "*.avi", "*.mov" } } }
        };

        string startPath = "";
        try
        {
            var state = await new StateTransferStore(_paths).LoadAsync();
            if (state != null && state.TryGetPropertyValue("MergerUploadDirectory", out var node) && node != null)
            {
                string sp = node.ToString();
                if (System.IO.Directory.Exists(sp)) startPath = sp;
            }
        }
        catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }

        if (string.IsNullOrEmpty(startPath) || !System.IO.Directory.Exists(startPath))
            startPath = GetDownloadsPath();

        if (!string.IsNullOrEmpty(startPath) && Directory.Exists(startPath))
        {
            try { options.SuggestedStartLocation = await topLevel.StorageProvider.TryGetFolderFromPathAsync(new Uri(startPath)); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(options);

        if (files.Count > 0)
        {
            try
            {
                string? directory = System.IO.Path.GetDirectoryName(files[0].Path.LocalPath);
                if (!string.IsNullOrWhiteSpace(directory))
                    await new StateTransferStore(_paths).UpdatePropertiesAsync(new System.Text.Json.Nodes.JsonObject { ["MergerUploadDirectory"] = directory });
            }
            catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
        }

        int addedCount = 0;
        int skippedCount = 0;

        foreach (var file in files)
        {
            string path = NormalizeVideoPath(file.Path.LocalPath);
            if (!await ShouldAddVideoToQueueAsync(path))
            {
                skippedCount++;
                continue;
            }

            VideoQueue.Add(path);
            addedCount++;
        }

        if (addedCount > 0)
        {
            var vl = VideoListCtl;
            if (vl != null && vl.SelectedIndex < 0 && VideoQueue.Count > 0) vl.SelectedIndex = 0;
        }

        string status = files.Count == 0
            ? "No files selected."
            : skippedCount > 0
                ? $"{addedCount} video file(s) added. {skippedCount} duplicate file(s) skipped."
                : $"{addedCount} video file(s) added.";
        SetQueueStatus(status, false);
    }

    private async Task<bool> ShouldAddVideoToQueueAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            SetQueueStatus("Skipped a missing video file.", true);
            return false;
        }

        string normalizedPath = NormalizeVideoPath(path);
        string? exactDuplicatePath = VideoQueue.FirstOrDefault(existing => SameVideoPath(existing, normalizedPath));
        if (exactDuplicatePath != null)
            return await ConfirmExactDuplicateAsync(normalizedPath);

        string? contentDuplicatePath = await FindContentDuplicatePathAsync(normalizedPath);
        if (contentDuplicatePath != null)
            return await ConfirmContentDuplicateAsync(normalizedPath, contentDuplicatePath);

        return true;
    }

    private async Task<string?> FindContentDuplicatePathAsync(string candidatePath)
    {
        if (!TryGetVideoFileSnapshot(candidatePath, out long candidateSize, out _))
            return null;

        var sameSizeQueuedPaths = VideoQueue
            .Select(NormalizeVideoPath)
            .Where(existing => !SameVideoPath(existing, candidatePath))
            .Where(existing => TryGetVideoFileSnapshot(existing, out long existingSize, out _) && existingSize == candidateSize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (sameSizeQueuedPaths.Count == 0)
            return null;

        SetQueueStatus($"Checking duplicate content for {Path.GetFileName(candidatePath)}...", false);

        var candidateTask = GetOrStartVideoFingerprintAsync(candidatePath);
        var queuedTasks = sameSizeQueuedPaths.Select(GetOrStartVideoFingerprintAsync).ToArray();

        var candidateFingerprint = await candidateTask;
        if (candidateFingerprint == null)
            return null;

        var queuedFingerprints = await Task.WhenAll(queuedTasks);
        foreach (var queuedFingerprint in queuedFingerprints)
        {
            if (queuedFingerprint == null)
                continue;

            if (queuedFingerprint.SizeBytes == candidateFingerprint.SizeBytes &&
                string.Equals(queuedFingerprint.Sha256, candidateFingerprint.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return queuedFingerprint.Path;
            }
        }

        return null;
    }

    private async Task<bool> ConfirmExactDuplicateAsync(string duplicatePath)
    {
        var dlg = new FreeVideoStudio.App.Controls.ConfirmDialogWindow();
        dlg.SetTitle("Duplicate Video Detected");
        dlg.SetMessage(
            $"This exact video is already in the queue:\n\n" +
            $"{Path.GetFileName(duplicatePath)}\n\n" +
            "Adding it again will repeat the same clip in the final merged video.\n\n" +
            "Do you want to add it anyway?");
        dlg.SetButtonText("ADD ANYWAY", "SKIP DUPLICATE");
        await dlg.ShowDialog<bool>(this);
        return dlg.Result;
    }

    private async Task<bool> ConfirmContentDuplicateAsync(string candidatePath, string queuedPath)
    {
        var dlg = new FreeVideoStudio.App.Controls.ConfirmDialogWindow();
        dlg.SetTitle("Duplicate Video Content Detected");
        dlg.SetMessage(
            "This file appears to be the same video as one already in the queue.\n\n" +
            $"New file:\n{Path.GetFileName(candidatePath)}\n\n" +
            $"Already queued:\n{Path.GetFileName(queuedPath)}\n\n" +
            "The file names or locations are different, but the file size and content hash match. " +
            "Adding it again will repeat the same clip in the final merged video.\n\n" +
            "Do you want to add it anyway?");
        dlg.SetButtonText("ADD ANYWAY", "SKIP DUPLICATE");
        await dlg.ShowDialog<bool>(this);
        return dlg.Result;
    }

    private Task<VideoFileFingerprint?> GetOrStartVideoFingerprintAsync(string path)
    {
        string normalizedPath = NormalizeVideoPath(path);
        if (!TryGetVideoFileSnapshot(normalizedPath, out long sizeBytes, out DateTime lastWriteUtc))
            return Task.FromResult<VideoFileFingerprint?>(null);

        lock (_videoFingerprintLock)
        {
            if (_videoFingerprintTasks.TryGetValue(normalizedPath, out var existingTask))
                return existingTask;

            var task = CreateVideoFingerprintAsync(normalizedPath);
            _videoFingerprintTasks[normalizedPath] = task;
            return task;
        }
    }

    private async Task<VideoFileFingerprint?> CreateVideoFingerprintAsync(string path)
    {
        try
        {
            await _videoHashSemaphore.WaitAsync();
            try
            {
                if (!TryGetVideoFileSnapshot(path, out _, out _))
                    return null;

                string sha256 = await ComputeSha256Async(path);
                if (!TryGetVideoFileSnapshot(path, out long sizeBytes, out DateTime lastWriteUtc))
                    return null;

                return new VideoFileFingerprint(path, sizeBytes, lastWriteUtc, sha256);
            }
            finally
            {
                _videoHashSemaphore.Release();
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Info("VideoMerger", $"Could not fingerprint {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
        finally
        {
            lock (_videoFingerprintLock)
            {
                _videoFingerprintTasks.Remove(path);
            }
        }
    }

    private static async Task<string> ComputeSha256Async(string path)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1024 * 1024,
            useAsync: true);

        using var sha256 = SHA256.Create();
        byte[] hash = await sha256.ComputeHashAsync(stream);
        return Convert.ToHexString(hash);
    }

    private static bool TryGetVideoFileSnapshot(string path, out long sizeBytes, out DateTime lastWriteUtc)
    {
        try
        {
            var info = new FileInfo(NormalizeVideoPath(path));
            if (info.Exists)
            {
                sizeBytes = info.Length;
                lastWriteUtc = info.LastWriteTimeUtc;
                return true;
            }
        }
        catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }

        sizeBytes = 0;
        lastWriteUtc = default;
        return false;
    }

    private static bool SameVideoPath(string left, string right)
    {
        return string.Equals(NormalizeVideoPath(left), NormalizeVideoPath(right), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeVideoPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (System.Exception swallowed2)
        {
            global::FreeVideoStudio.App.RuntimeLog.Swallowed(swallowed2);
            return path.Trim();
        }
    }

    private async Task LoadOutputDirectoryAsync()
    {
        _outputDirectory = GetDownloadsPath();
        UpdateOutputPathDisplay();

        try
        {
            var state = await new StateTransferStore(_paths).LoadAsync();
            if (state != null && state.TryGetPropertyValue("MergerOutputDirectory", out var node) && node != null)
            {
                string dir = node.ToString();
                if (Directory.Exists(dir))
                {
                    _outputDirectory = dir;
                    var btn = MenuOutputFolderCtl;
                    if (btn != null) btn.Header = $"Output Folder: {System.IO.Path.GetFileName(dir)}";
                    UpdateOutputPathDisplay();
                    return;
                }
            }
        }
        catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
    }

    private static string GetDownloadsPath()
    {
        string configured = Infrastructure.SettingsManager.Instance.MergerOutputDirectory;
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured)) return configured;

        string? downloads = FreeVideoStudio.Core.Infrastructure.KnownFolders.GetDownloads();
        if (!string.IsNullOrWhiteSpace(downloads)) return downloads!;

        string? videos = FreeVideoStudio.Core.Infrastructure.KnownFolders.GetVideos();
        if (!string.IsNullOrWhiteSpace(videos)) return videos!;

        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Directory.Exists(documents) ? documents : string.Empty;
    }

    private void SyncFromSavedSettings()
    {
        SyncScraperFromSettings();
        SyncOutputFolderFromSettings();
    }

    private void SyncOutputFolderFromSettings()
    {
        string next = GetDownloadsPath();
        if (string.IsNullOrWhiteSpace(next) || string.Equals(next, _outputDirectory, StringComparison.OrdinalIgnoreCase)) return;
        _outputDirectory = next;
        var btn = MenuOutputFolderCtl;
        if (btn != null) btn.Header = $"Output Folder: {System.IO.Path.GetFileName(next)}";
        UpdateOutputPathDisplay();
    }

    private async void OnChooseOutputFolder()
    {
        var topLevel = Avalonia.Controls.TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var options = new FolderPickerOpenOptions { Title = "Choose Output Folder for Merged Videos", AllowMultiple = false };
        if (!string.IsNullOrEmpty(_outputDirectory))
        {
            try { options.SuggestedStartLocation = await topLevel.StorageProvider.TryGetFolderFromPathAsync(new Uri(_outputDirectory)); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
        }

        var result = await topLevel.StorageProvider.OpenFolderPickerAsync(options);
        if (result != null && result.Count > 0)
        {
            string picked = result[0].Path.LocalPath;

            if (!FreeVideoStudio.Core.Infrastructure.KnownFolders.IsWritableDirectory(picked))
            {
                await ErrorReporter.ShowAsync(this, "Folder not usable",
                    "That folder cannot be written to, so it was not saved. Pick a different folder.",
                    $"Selected merger output folder is not writable: {picked}");
                return;
            }

            _outputDirectory = picked;

            try { await new StateTransferStore(_paths).UpdatePropertiesAsync(new System.Text.Json.Nodes.JsonObject { ["MergerOutputDirectory"] = _outputDirectory }); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
            await Infrastructure.SettingsManager.UpdateOrReportAsync(s => { s.MergerOutputDirectory = _outputDirectory; s.MainOutputDirectory = _outputDirectory; }, "Your output folder");

            var btn = MenuOutputFolderCtl;
            if (btn != null) btn.Header = $"Output Folder: {System.IO.Path.GetFileName(_outputDirectory)}";
            UpdateOutputPathDisplay();
        }
    }

    private async Task OnMergeClicked(Button mergeBtn)
    {
        if (VideoQueue.Count < 1)
        {
            UpdateQueueState();
            SetQueueStatus("Add at least one video before processing.", true);
            return;
        }

        if (_musicIsStale) { SetQueueStatus("⚠ Music setup is stale. Re-run Add Music before merging.", true); return; }

        string? resolvedOutputDir = await Infrastructure.OutputFolderResolver.ResolveAsync(
            this, Infrastructure.OutputFolderResolver.AppScope.Merger);
        if (resolvedOutputDir == null)
        {
            SetQueueStatus("Merge cancelled — no output folder was chosen.", true);
            return;
        }
        _outputDirectory = resolvedOutputDir;
        UpdateOutputPathDisplay();

        mergeBtn.IsEnabled = false;
        mergeBtn.Content = "MERGING...";
        SetQueueStatus("Merge in progress. Keep this window open.", false);

        if (_videoHost?.IpcClient != null)
            _videoHost.IpcClient.SetPropertyAsync("pause", "yes").Forget();

        await Task.Yield();

        try
        {
            _mergeCts = new System.Threading.CancellationTokenSource();
            var qs = this.FindControl<FreeVideoStudio.App.Controls.SpinningWheelSlider>("QualitySlider");
            int qualityPercent = qs != null ? (qs.Value + 1) * 5 : 100;

            var mergeQueueSnapshot = SnapshotVideoQueue();
            bool allPortrait = true;
            bool allLandscape = true;
            foreach (var path in mergeQueueSnapshot)
            {
                if (!System.IO.File.Exists(path)) continue;
                var prober = new FreeVideoStudio.Core.Media.MediaProber(_ffprobePath, path);
                var (w, h) = await prober.GetResolutionAsync();
                if (h > w) allLandscape = false;
                if (w > h) allPortrait = false;
            }

            var targetRatio = FreeVideoStudio.Core.Media.MergerWorker.TargetAspectRatio.Landscape16x9;

            if (allPortrait && !allLandscape) targetRatio = FreeVideoStudio.Core.Media.MergerWorker.TargetAspectRatio.Portrait9x16;
            else if (allLandscape && !allPortrait) targetRatio = FreeVideoStudio.Core.Media.MergerWorker.TargetAspectRatio.Landscape16x9;
            else
            {
                var dialog = new FreeVideoStudio.App.Controls.ConfirmDialogWindow();
                dialog.SetTitle("Mixed Aspect Ratios");
                dialog.SetMessage("Your queue contains a mix of portrait and landscape videos.\n\nChoose 'Portrait (9:16)' to aggressively crop the sides of landscape videos, or 'Landscape (16:9)' to add black padding.");
                dialog.SetButtonText("Portrait (9:16)", "Landscape (16:9)");
                await dialog.ShowDialog(this);
                targetRatio = dialog.Result ? FreeVideoStudio.Core.Media.MergerWorker.TargetAspectRatio.Portrait9x16 : FreeVideoStudio.Core.Media.MergerWorker.TargetAspectRatio.Landscape16x9;
            }
            _mergeCanvasForCorners = targetRatio == FreeVideoStudio.Core.Media.MergerWorker.TargetAspectRatio.Portrait9x16 ? (1080, 1920) : (1920, 1080);

            string mergerStrategy = FreeVideoStudio.Core.Media.ExportEncoderStrategy.Resolve(
                FreeVideoStudio.App.Infrastructure.SettingsManager.Instance.VideoEncoderOverride.ToString(),
                bootScanResult: null,
                ffmpegPath: FreeVideoStudio.Core.Infrastructure.BinaryPathResolver.Resolve("ffmpeg.exe", "backend", "binaries"));

            var worker = new FreeVideoStudio.Core.Media.MergerWorker { InputFiles = new List<string>(VideoQueue), OutputDirectory = _outputDirectory, OutputBaseName = FreeVideoStudio.Core.Media.OutputFileNaming.MergerBaseFor(Infrastructure.SettingsManager.Instance.MainOutputBaseName) , SpeedFactor = _baseSpeed, QualityPercent = qualityPercent, OutputRatio = targetRatio, AutoSpikeFlattening = FreeVideoStudio.App.Infrastructure.SettingsManager.Instance.Defaults.AutoSpikeFlattening, MatchClipLoudness = FreeVideoStudio.App.Infrastructure.SettingsManager.Instance.MergerMatchClipLoudness , HardwareStrategy = mergerStrategy };

            worker.ClipTrims = BuildClipTrimList();
            if (targetRatio == FreeVideoStudio.Core.Media.MergerWorker.TargetAspectRatio.Portrait9x16)
            {
                var coords = await FreeVideoStudio.Core.Media.VideoConfig.GetMobileCoordinatesAsync();
                var visibility = Infrastructure.MaskOverlayManager.DefaultVisibility(Infrastructure.SettingsManager.Instance.ActiveMaskOverlay);
                worker.CaptionHudRects = FreeVideoStudio.Core.Media.MobileFilterBuilder.HudCanvasRects(coords, visibility);
            }
            await EnsureTimelineReadyAsync();
            ApplyScraperToWorker(worker);
            _activeMergerWorker = worker;

            double currentMainVol = _musicResult?.VideoVolume ?? 1.0;

            if (_musicResult != null)
            {
                var bedTracks = _musicResult.ToBedTracks();

                if (bedTracks.Count > 0)
                {
                    double speedFactor = PlaybackSpeed.UsableOrNormal(_baseSpeed);
                    double timelineStartSec = MusicExportSec(_musicResult.TimelineStartSeconds, speedFactor);
                    double timelineEndSec = MusicExportSec(_musicResult.TimelineEndSeconds, speedFactor);
                    for (int i = 0; i < bedTracks.Count; i++)
                    {
                        if (bedTracks[i].KnownSec > 0) continue;
                        double probed = 0;
                        try { probed = await new MediaProber(FreeVideoStudio.Core.Infrastructure.BinaryPathResolver.Resolve("ffprobe.exe", "backend", "binaries"), bedTracks[i].Path).GetDurationAsync(); }
                        catch (Exception probeEx) { RuntimeLog.Swallowed(probeEx); }
                        bedTracks[i] = bedTracks[i] with { KnownSec = probed };
                    }
                    double bedSec = Math.Max(0.01, timelineEndSec - timelineStartSec);
                    foreach (var seg in MusicBedPlan.Build(bedTracks, bedSec, _musicResult.LoopMusic, 0.0))
                        worker.MusicTracks.Add(new MusicTrack(seg.Path, seg.FileOffsetSec, seg.DurationSec));
                    worker.MusicTracksArePlanned = true;

                    worker.MusicConfig = new System.Text.Json.Nodes.JsonObject
                    {
                        ["ducking_enabled"] = _musicResult.EnableDucking,
                        ["ducking_threshold"] = _musicResult.EnableDucking ? FreeVideoStudio.Core.Media.SidechainCompressNode.TunedThreshold : FreeVideoStudio.Core.Media.SidechainCompressNode.BypassThreshold,
                        ["ducking_ratio"] = _musicResult.EnableDucking ? FreeVideoStudio.Core.Media.SidechainCompressNode.TunedRatio : FreeVideoStudio.Core.Media.SidechainCompressNode.BypassRatio,
                        ["main_vol"] = currentMainVol,
                        ["music_vol"] = _musicResult.MusicVolume,
                        ["carving_enabled"] = _musicResult.EnableCarving,
                        ["ducking_strength"] = (double)Infrastructure.SettingsManager.Instance.Defaults.DuckingStrength,
                        ["carving_strength"] = (double)Infrastructure.SettingsManager.Instance.Defaults.CarvingStrength,
                        ["timeline_start_sec"] = timelineStartSec,
                        ["timeline_end_sec"] = Math.Max(timelineStartSec + 0.01, timelineEndSec),
                        ["loop_music"] = _musicResult.LoopMusic
                    };
                }
            }

            if (worker.MusicConfig == null)
            {
                worker.MusicConfig = new System.Text.Json.Nodes.JsonObject { ["main_vol"] = currentMainVol };
            }
            else
            {
                worker.MusicConfig["main_vol"] = currentMainVol;
            }

            OverlayLayerCtl?.StartOverlay();

            worker.ProgressUpdate += percent => Avalonia.Threading.Dispatcher.UIThread.Post(() => 
            {
                mergeBtn.Content = $"MERGING... {percent}%";
                OverlayLayerCtl?.UpdatePhase(1, "Merging Videos...", percent);
            });

            worker.Finished += async (success, msg) =>
            {
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    OverlayLayerCtl?.StopOverlay();
                    mergeBtn.IsEnabled = true;
                    mergeBtn.Content = "MERGE VIDEOS";
                    UpdateQueueState();
                    if (success)
                    {
                        SetQueueStatus("Merge completed successfully.", false);
                        MarkMergeFinishedClean();
                        string? attribution = FreeVideoStudio.App.Infrastructure.MusicAttributionHelper.ResolveAttribution(
                            _musicResult?.MusicFilePaths != null && _musicResult.MusicFilePaths.Count > 0
                                ? _musicResult.MusicFilePaths
                                : (_musicResult?.MusicFilePath != null ? new[] { _musicResult.MusicFilePath } : null));

                        var dlg = new FreeVideoStudio.App.Controls.FinishedDialogWindow();
                        dlg.SetOutputPath(msg);
                        if (!string.IsNullOrEmpty(attribution)) dlg.SetAttributionText(attribution);
                        await dlg.ShowDialog(this);
                        if (dlg.DialogResult == 1)
                        {
                            NavigationResult = new Services.ToolNavigationResult(
                                "Video Merger", ReturnedToOwner: false, SelectedClipPath: null, ExitApplication: true);
                            Close();
                        }
                    }
                    else if (worker.WasCanceled)
                    {
                        SetQueueStatus("Merge cancelled.", false);
                    }
                    else
                    {
                        SetQueueStatus("Merge failed. See the error dialog for details.", true);
                        if (worker.LastFailure != null)
                        {
                            await ErrorReporter.ShowAsync(this, worker.LastFailure);
                        }
                        else
                        {
                            await ErrorReporter.ShowAsync(this, "Merge failed",
                                "The videos could not be merged, so no file was written.",
                                worker.FailureDetail ?? msg);
                        }
                    }
                });
            };

            await Task.Run(() => worker.RunAsync(_mergeCts.Token), _mergeCts.Token);
        }
        catch (OperationCanceledException swallowed)
        {
            OverlayLayerCtl?.StopOverlay();
            mergeBtn.IsEnabled = true;
            mergeBtn.Content = "MERGE VIDEOS";
            UpdateQueueState();
            SetQueueStatus("Merge cancelled.", false);
            global::FreeVideoStudio.App.RuntimeLog.Swallowed(swallowed);
        }
        catch (Exception ex)
        {
            OverlayLayerCtl?.StopOverlay();
            mergeBtn.IsEnabled = true;
            mergeBtn.Content = "MERGE VIDEOS";
            UpdateQueueState();
            SetQueueStatus("Merge error. See the error dialog for details.", true);

            var failure = FreeVideoStudio.Core.Media.FfmpegErrorClassifier.ClassifyException(ex,
            FreeVideoStudio.Core.Media.ExportStage.Preflight,
            new FreeVideoStudio.Core.Media.ExportAttemptIdentity { AttemptIndex = 1, Operation = "MergeSetup", Description = "Merge preparation" });
            await ErrorReporter.ShowAsync(this, failure);
            global::FreeVideoStudio.App.RuntimeLog.Swallowed(ex);
        }
        finally
        {
            _activeMergerWorker?.Dispose();
            _activeMergerWorker = null;
            _mergeCts?.Dispose();
            _mergeCts = null;
        }
    }

    private void UpdateQueueState()
    {
        var videoList = VideoListCtl;
        int selectedIndex = videoList?.SelectedIndex ?? -1;
        int count = VideoQueue.Count;

        var mergeBtn = this.FindControl<Button>("MergeButton");
        if (mergeBtn != null)
        {
            mergeBtn.IsEnabled = count >= 1;
            ToolTip.SetTip(mergeBtn, count >= 1 ? "Merge/Process all listed videos" : "Add at least one video to enable processing");
        }

        var addMusicBtn = AddMusicButtonCtl;
        if (addMusicBtn != null)
        {
            var txt = this.FindControl<TextBlock>("AddMusicText");
            bool canAddMusic = count >= 1;
            addMusicBtn.IsEnabled = canAddMusic;
            if (!canAddMusic)
            {
                _musicResult = null;
                _musicIsStale = false;
                _musicQueueSignature = "";
                addMusicBtn.Classes.Clear();
                addMusicBtn.Classes.Add("Primary");
                if (txt != null) txt.Text = "ADD MUSIC";
                ToolTip.SetTip(addMusicBtn, "Add at least one video before adding music");
            }
            else if (_musicIsStale)
            {
                addMusicBtn.Classes.Clear();
                addMusicBtn.Classes.Add("Danger");
                if (txt != null) txt.Text = " ⚠ CHECK MUSIC AGAIN ";
                ToolTip.SetTip(addMusicBtn, "You changed the videos after adding music. Click to check where your songs play now — your songs are kept.");
            }
            else if (_musicResult != null)
            {
                addMusicBtn.Classes.Clear();
                addMusicBtn.Classes.Add("Primary");
                if (txt != null) txt.Text = $" {DescribeMusicForButton(_musicResult)} · EDIT ";
                ToolTip.SetTip(addMusicBtn, MusicButtonTooltip(_musicResult));
            }
            else
            {
                addMusicBtn.Classes.Clear();
                addMusicBtn.Classes.Add("Primary");
                if (txt != null) txt.Text = "ADD MUSIC";
                ToolTip.SetTip(addMusicBtn, "Add background music to the merged video");
            }
        }

        var selectedIndices = SelectedQueueIndices();
        var removeBtn = this.FindControl<Button>("RemoveVideoButton");
        if (removeBtn != null) removeBtn.IsEnabled = selectedIndices.Count > 0;
        var moveUpBtn = this.FindControl<Button>("MoveUpButton");
        if (moveUpBtn != null) moveUpBtn.IsEnabled = QueueRowOps.CanMove(selectedIndices, count, -1);
        var moveDownBtn = this.FindControl<Button>("MoveDownButton");
        if (moveDownBtn != null) moveDownBtn.IsEnabled = QueueRowOps.CanMove(selectedIndices, count, 1);

        var emptyText = this.FindControl<TextBlock>("EmptyQueueText");
        if (emptyText != null) emptyText.IsVisible = count == 0;

        if (_musicIsStale) { SetQueueStatus("⚠ Music setup is stale — queue changed. Re-run Add Music before merging.", true); }
        else if (count == 0) SetQueueStatus("Waiting for videos.", false);
        else if (count == 1) SetQueueStatus("Ready to process 1 video.", false);
        else SetQueueStatus($"Ready to merge {count} videos.", false);
        UpdateNormalizeInfo();
        UpdateOutputPathDisplay();
        UpdatePreviewAvailable();
    }

    private void SetQueueStatus(string message, bool isError)
    {
        var status = this.FindControl<TextBlock>("QueueStatusText");
        if (status != null)
        {
            status.Text = message;
            status.Foreground = Infrastructure.ThemeResources.Brush(
                                    status,
                                    isError ? "AppDangerBrush" : "AppTextMutedBrush",
                                    new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(isError ? "#dc2626" : "#b6c2d0")));
        }

        Controls.FloatingNotice.Show(this, message,
            isError ? Controls.NoticeKind.Error : Controls.NoticeKind.Info);
    }

    private void AttachTitleBarDrag()
    {
        var titleBar = this.FindControl<Avalonia.Controls.Border>("TitleBarBorder");
        if (titleBar != null)
        {
            titleBar.IsHitTestVisible = true;
            titleBar.DoubleTapped += (s, e) =>
            {
                this.WindowState = this.WindowState == Avalonia.Controls.WindowState.Maximized ? Avalonia.Controls.WindowState.Normal : Avalonia.Controls.WindowState.Maximized;
                e.Handled = true;
            };
            titleBar.PointerPressed += (s, e) =>
            {
                if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount < 2) { try { BeginMoveDrag(e); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); } }
            };
        }
    }

    private void MergerKeyDownHandler(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (FreeVideoStudio.App.Controls.PhaseOverlayControl.FightInputActive) return;

        if (Avalonia.Controls.TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Avalonia.Controls.TextBox or Avalonia.Controls.NumericUpDown) return;
        var fEl = Avalonia.Controls.TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (fEl is Avalonia.Controls.Button sb && sb.Name == "SpeakerHitBox" && e.Key == Avalonia.Input.Key.Space) return;

        if (e.Key == Avalonia.Input.Key.Space)
        {
            TakeManualControl();
            if (_videoHost?.IpcClient != null) _videoHost.IpcClient.SetPropertyAsync("pause", _videoHost.IpcClient.IsPaused ? "no" : "yes").Forget();
            e.Handled = true;
        }
        else if (e.Key == Avalonia.Input.Key.Left) { TakeManualControl(); _ = SeekPreview(Math.Max(0, PreviewPositionSec() - Infrastructure.PreviewKeySeek.StepSeconds)); e.Handled = true; }
        else if (e.Key == Avalonia.Input.Key.Right) { TakeManualControl(); _ = SeekPreview(PreviewPositionSec() + Infrastructure.PreviewKeySeek.StepSeconds); e.Handled = true; }
        else if (e.Key == Avalonia.Input.Key.Up) { MoveVideo(-1); e.Handled = true; }
        else if (e.Key == Avalonia.Input.Key.Down) { MoveVideo(1); e.Handled = true; }
    }

    private void InitializeComponent() { AvaloniaXamlLoader.Load(this); }

    private bool _previewMuted = true;

    private string? _pendingMiddleSeekPath;

    private int _middleSeekTicksLeft;

    private const int MiddleSeekTickBudget = 40;

    private bool _autoAdvanceArmed;

    private int _autoAdvanceGraceTicks;

    private const int AutoAdvanceGraceTickCount = 8;

    private readonly Dictionary<string, double> _clipDurations = new(StringComparer.OrdinalIgnoreCase);

    private void StartAutoPreview(string path)
    {
        if (StartMergedPreview(path)) return;
        var ipc = _videoHost?.IpcClient;
        if (ipc == null || string.IsNullOrWhiteSpace(path)) return;

        _isTimelineDrawn = false;
        this.FindControl<Avalonia.Controls.Canvas>("TimelineScaleCanvas")?.Children.Clear();

        ipc.SetPropertyAsync("mute", _previewMuted ? "yes" : "no").Forget();

        double? startAt = null;
        if (_clipDurations.TryGetValue(path, out double known) && known > 1.0)
        {
            startAt = known / 2.0;
            _pendingMiddleSeekPath = null;
            _middleSeekTicksLeft = 0;
        }
        else
        {
            _pendingMiddleSeekPath = path;
            _middleSeekTicksLeft = MiddleSeekTickBudget;
        }

        _autoAdvanceArmed = true;
        _autoAdvanceGraceTicks = AutoAdvanceGraceTickCount;
        ipc.LoadFileAsync(path, startAt).Forget();
        ipc.SetPropertyAsync("pause", "no").Forget();
    }

    private void TakeManualControl()
    {
        if (!_previewMuted) return;

        _previewMuted = false;
        _videoHost?.IpcClient?.SetPropertyAsync("mute", "no").Forget();
        RuntimeLog.Info("MERGER", "User took manual control of the preview — sound on for the rest of the session.");
        Controls.FloatingNotice.Show(this, "Sound on.", Controls.NoticeKind.Info);
    }

    private void AdvanceToNextClip()
    {
        _autoAdvanceArmed = false;

        var list = VideoListCtl;
        if (list == null) return;

        int index = list.SelectedIndex;
        if (index < 0 || index >= VideoQueue.Count - 1)
        {
            RuntimeLog.Info("MERGER", "Auto-preview reached the last clip in the queue.");
            return;
        }

        RuntimeLog.Debug("MERGER", $"Auto-preview advancing to clip {index + 2} of {VideoQueue.Count}.");
        list.SelectedIndex = index + 1;
    }

    private void PlaybackTimer_Tick(object? sender, EventArgs e)
    {
        if (!_previewGate.IsPlaybackAllowed || _videoHost?.IpcClient == null) return;
        if (TickMergedPlayback()) return;

        if (_pendingMiddleSeekPath != null)
        {
            double knownDuration = _videoHost.IpcClient.Duration;
            if (knownDuration > 1.0)
            {
                _clipDurations[_pendingMiddleSeekPath] = knownDuration;
                _pendingMiddleSeekPath = null;
                _middleSeekTicksLeft = 0;
                _ = SeekInternal(knownDuration / 2.0);
            }
            else if (--_middleSeekTicksLeft <= 0)
            {
                RuntimeLog.Debug("MERGER", $"No duration from mpv for '{System.IO.Path.GetFileName(_pendingMiddleSeekPath)}'; leaving the preview at the start.");
                _pendingMiddleSeekPath = null;
            }
        }

        if (_autoAdvanceGraceTicks > 0) _autoAdvanceGraceTicks--;

        if (_autoAdvanceArmed && _autoAdvanceGraceTicks == 0 && _pendingMiddleSeekPath == null && _videoHost.IpcClient.IsEof)
        {
            AdvanceToNextClip();
        }

        var playIcon = this.FindControl<Avalonia.Controls.Shapes.Path>("PlayIcon");
        var pauseIcon = this.FindControl<Avalonia.Controls.Shapes.Path>("PauseIcon");
        if (playIcon != null && pauseIcon != null)
        {
            playIcon.IsVisible = _videoHost.IpcClient.IsPaused;
            pauseIcon.IsVisible = !_videoHost.IpcClient.IsPaused;
        }

        double time = _videoHost.IpcClient.CurrentTime;
        double dur = _videoHost.IpcClient.Duration;
        double displayTime = dur > 0 ? Math.Clamp(time, 0, dur) : Math.Max(0, time);

        var timeElapsed = this.FindControl<TextBlock>("TimeElapsed");
        if (timeElapsed != null)
            timeElapsed.Text = dur >= 3600 || displayTime >= 3600 ? TimeSpan.FromSeconds(displayTime).ToString("hh\\:mm\\:ss") : TimeSpan.FromSeconds(displayTime).ToString("mm\\:ss");

        var timeRemaining = this.FindControl<TextBlock>("TimeRemaining");
        if (timeRemaining != null)
        {
            double remaining = Math.Max(0, dur - displayTime);
            timeRemaining.Text = "-" + (dur >= 3600 || remaining >= 3600 ? TimeSpan.FromSeconds(remaining).ToString("hh\\:mm\\:ss") : TimeSpan.FromSeconds(remaining).ToString("mm\\:ss"));
        }

        var timelineSlider = this.FindControl<Slider>("TimelineSlider");
        if (timelineSlider != null && dur > 0)
        {
            _isTimerUpdatingSlider = true;
            timelineSlider.Value = Math.Clamp((time / dur) * 100.0, 0.0, 100.0);
            _isTimerUpdatingSlider = false;
        }

        var canvas = this.FindControl<Avalonia.Controls.Canvas>("TimelineMarkersCanvas");
        var scaleCanvas = this.FindControl<Avalonia.Controls.Canvas>("TimelineScaleCanvas");
        if (canvas != null && dur > 0 && !_isTimelineDrawn)
        {
            DrawTimelineScale(scaleCanvas, canvas.Bounds.Width, dur);
            _isTimelineDrawn = true;
        }
    }

    private async Task SeekInternal(double time)
    {
        if (_isSeeking) { _nextSeekTarget = time; return; }
        _isSeeking = true;
        if (_videoHost?.IpcClient != null) await _videoHost.IpcClient.SendCommandAsync("seek", time, "absolute");
    }

    private async Task ReturnToMainAppAsync()
    {
        _recovery.ReleaseLockOnly();

        if (Services.ToolNavigator.OpenedInProcess)
        {
            NavigationResult = new Services.ToolNavigationResult(
                "Video Merger", ReturnedToOwner: true, SelectedClipPath: null);
            RuntimeLog.Info("MERGER", "Opened in-process — closing to reveal the editor (TOOLNAV_04).");
            Close();
            return;
        }

        try
        {
            var store = new FreeVideoStudio.Core.Ipc.StateTransferStore(_paths);
            bool delivered = await store.SendHandoffAsync(new FreeVideoStudio.Core.Ipc.HandoffPayload
            {
                SourceProcess = "VideoMerger",
                TargetProcess = "MainWindow"
            });
            if (!delivered)
                RuntimeLog.Fail("IPC", "Merger return handoff was not acknowledged by the session-state owner (UIIPC_01).");
        }
        catch (System.Exception ex) { RuntimeLog.WarnThrottled("IPC", $"Merger return handoff: {ex.Message}"); }

        var shutdown = await ShutdownVideoPipelineAsync();
        if (!shutdown.Succeeded)
            RuntimeLog.Fail("MERGER", $"Video preview did not shut down cleanly ({shutdown.Reason}); the process exit will reclaim it.");

        string exePath = Environment.ProcessPath ?? "FreeVideoStudio.exe";
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exePath, "run-ui") { UseShellExecute = false });
        if (p != null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    for (int i = 0; i < 40; i++)
                    {
                        if (p.HasExited) break;
                        p.Refresh();
                        if (p.MainWindowHandle != IntPtr.Zero) break;
                        await Task.Delay(50);
                    }
                }
                catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
                Environment.Exit(0);
            });
        }
        else Environment.Exit(0);
    }

    public void OnSuccessAction(string action)
    {
        if (action == "whatsapp") Process.Start(new ProcessStartInfo("whatsapp://send?text=CheckOutThisVideo") { UseShellExecute = true });
        else if (action == "folder") Process.Start(new ProcessStartInfo("explorer.exe", _outputDirectory ?? ".") { CreateNoWindow = true });
        NavigationResult = new Services.ToolNavigationResult(
            "Video Merger", ReturnedToOwner: false, SelectedClipPath: null, ExitApplication: true);
        Close();
    }

    private bool _videoPipelineShutDown;

    private bool _closePromptOpen;

    protected override async void OnClosing(Avalonia.Controls.WindowClosingEventArgs e)
    {
        if (!_isSafeToClose && _mergeCts != null && !_mergeCts.IsCancellationRequested)
        {
            e.Cancel = true;
            if (_closePromptOpen) return;
            _closePromptOpen = true;
            bool stop;
            try
            {
                stop = await Controls.ConfirmDialogWindow.AskAsync(this,
                    "Your clips are still being joined. If you close now, the merge stops and the video will not be finished.",
                    "Stop the merge?", "Stop and close", "Keep merging", destructive: true);
            }
            finally { _closePromptOpen = false; }
            if (!stop)
            {
                RuntimeLog.Info("MERGER", "Close cancelled — the user chose to let the running merge finish.");
                return;
            }
            RuntimeLog.Info("MERGER", "Close confirmed during a merge; cancelling it.");
            try { _mergeCts?.Cancel(); _activeMergerWorker?.Cancel(); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
            Avalonia.Threading.Dispatcher.UIThread.Post(Close);
            return;
        }

        _mergerSizeWorker?.Dispose();
        CancelPreviewInitialization();
        _previewGate.MarkStopped();
        try { _playbackTimer?.Stop(); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
        if (_isSafeToClose) { base.OnClosing(e); return; }
        e.Cancel = true;
        if (_mergerSizeWorker != null)
            await Task.WhenAny(_mergerSizeWorker.Completion, Task.Delay(1000));
        try { await WindowBoundsHelper.SaveBoundsAsync(this, "VideoMergerBounds"); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
        this.Hide();
        try
        {
            if (_videoHost?.IpcClient != null)
            {
                var stopTask = _videoHost.IpcClient.SendCommandAsync("stop");
                var timeoutTask = Task.Delay(500);
                await Task.WhenAny(stopTask, timeoutTask);
            }
            var stopShutdown = await ShutdownVideoPipelineAsync();
            if (!stopShutdown.Succeeded) RuntimeLog.Fail("MERGER", $"Video preview did not shut down cleanly ({stopShutdown.Reason}).");
        }
        catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
        finally { _isSafeToClose = true; this.Close(); }
    }

    private List<FreeVideoStudio.Core.Media.MergerWorker.ClipTrim> BuildClipTrimList()
    {
        var list = new List<FreeVideoStudio.Core.Media.MergerWorker.ClipTrim>(VideoQueue.Count);
        for (int i = 0; i < VideoQueue.Count; i++)
        {
            list.Add(new FreeVideoStudio.Core.Media.MergerWorker.ClipTrim(0, 0));
        }
        return list;
    }

    private void WireQueueContextMenu()
    {
        var list = VideoListCtl;
        if (list?.ContextFlyout is not Flyout flyout || flyout.Content is not Control content) return;

        int wired = 0;
        foreach (Button button in content.GetLogicalDescendants().OfType<Button>())
        {
            switch (button.Name)
            {
                case "CtxMoveUpButton":
                    button.Click += (s, e) => { var ids = TakeContextMenuIds(); CloseQueueContextFlyout(); MoveQueueClips(ids, -1); };
                    wired++;
                    break;
                case "CtxMoveDownButton":
                    button.Click += (s, e) => { var ids = TakeContextMenuIds(); CloseQueueContextFlyout(); MoveQueueClips(ids, 1); };
                    wired++;
                    break;
                case "CtxRemoveButton":
                    button.Click += (s, e) => { var ids = TakeContextMenuIds(); CloseQueueContextFlyout(); RequestRemoveClipsAsync(ids).Forget(); };
                    wired++;
                    break;
            }
        }

        if (wired != 3)
        {
            RuntimeLog.Fail("Merger", $"Queue context menu wired {wired}/3 actions — check the button names in VideoMergerWindow.axaml.");
        }
    }

    private void CloseQueueContextFlyout()
    {
        var list = VideoListCtl;
        list?.ContextFlyout?.Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        _freezeSound.Dispose();
        if (_mergedCleanSinceLastEdit) WipeFinishedMergeForExit();
        else CaptureEdlNow(flush: true);

        _mergerSizeWorker?.Dispose();
        ShutdownMergerMusicPreview();
        _mergerNarration?.Dispose();
        Controls.CoachOverlay.Cancel(this);
        Controls.FloatingNotice.Clear(this);
        TeardownMergerCornerMemes();
        _recovery.ReleaseLockOnly();
        base.OnClosed(e);
    }

    private Avalonia.Point? _videoDragStartPoint;
    private bool _isVideoDragging;
    private bool _isRubberbanding;
    private bool _dragItemWasSelected;
    private ListBoxItem? _dragStartItem;
    private List<int>? _dragInitialSelection;

    private void VideoList_PointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        var list = VideoListCtl;
        if (list == null) return;

        var point = e.GetCurrentPoint(list);
        var item = (e.Source as Avalonia.Controls.Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        int clickedIndex = item != null ? list.IndexFromContainer(item) : -1;

        if (point.Properties.IsLeftButtonPressed)
        {
            _videoDragStartPoint = point.Position;
            _dragStartItem = item;
            _dragItemWasSelected = clickedIndex >= 0 && SelectedQueueIndices().Contains(clickedIndex);
            _dragInitialSelection = SelectedQueueIndices();
            return;
        }

        if (!point.Properties.IsRightButtonPressed) return;

        if (clickedIndex < 0 || clickedIndex >= VideoQueue.Count) return;

        if (!SelectedQueueIndices().Contains(clickedIndex))
        {
            SelectQueueRow(clickedIndex, preview: false);
        }
        OnQueueContextMenuOpened();
    }

    private async void VideoList_PointerMoved(object? sender, Avalonia.Input.PointerEventArgs e)
    {
        var videoList = VideoListCtl;
        if (videoList == null || !_videoDragStartPoint.HasValue || _isVideoDragging) return;

        var point = e.GetCurrentPoint(videoList);
        var diff = point.Position - _videoDragStartPoint.Value;
        double dist = Math.Max(Math.Abs(diff.X), Math.Abs(diff.Y));

        if (!_isRubberbanding && dist > 5)
        {
            if (_dragItemWasSelected && e.KeyModifiers == Avalonia.Input.KeyModifiers.None && _dragStartItem != null)
            {
                int fromIndex = videoList.IndexFromContainer(_dragStartItem);
                if (fromIndex >= 0 && fromIndex < VideoQueue.Count)
                {
                    _clipIds.EnsureCount(VideoQueue.Count);
                    Guid clipId = _clipIds.Ids[fromIndex];

                    _isVideoDragging = true;
                    _dragStartItem.Opacity = 0.3;

                    var dragData = new Avalonia.Input.DataTransfer();
                    dragData.Add(Avalonia.Input.DataTransferItem.Create(VideoItemFormat, clipId.ToString()));
                    await Avalonia.Input.DragDrop.DoDragDropAsync(e, dragData, Avalonia.Input.DragDropEffects.Move);
                    _videoDragStartPoint = null;
                    _isVideoDragging = false;
                    _dragStartItem.Opacity = 1.0;
                    return;
                }
            }

            _isRubberbanding = true;
            e.Pointer.Capture(videoList);
        }

        if (_isRubberbanding)
        {
            double rx = Math.Min(_videoDragStartPoint.Value.X, point.Position.X);
            double ry = Math.Min(_videoDragStartPoint.Value.Y, point.Position.Y);
            double rw = Math.Max(1, Math.Abs(point.Position.X - _videoDragStartPoint.Value.X));
            double rh = Math.Max(1, Math.Abs(point.Position.Y - _videoDragStartPoint.Value.Y));

            var rubberband = this.FindNameScope()?.Find("VideoListRubberband") as Avalonia.Controls.Shapes.Rectangle;
            if (rubberband != null)
            {
                Avalonia.Controls.Canvas.SetLeft(rubberband, rx);
                Avalonia.Controls.Canvas.SetTop(rubberband, ry);
                rubberband.Width = rw;
                rubberband.Height = rh;
                rubberband.IsVisible = true;
            }

            var marqueeRect = new Avalonia.Rect(rx, ry, rw, rh);
            var intersected = new HashSet<int>();
            if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) && _dragInitialSelection != null)
            {
                foreach (int idx in _dragInitialSelection) intersected.Add(idx);
            }

            for (int i = 0; i < VideoQueue.Count; i++)
            {
                var container = videoList.ContainerFromIndex(i) as ListBoxItem;
                if (container != null && container.IsVisible)
                {
                    var topLeft = container.TranslatePoint(new Avalonia.Point(0, 0), videoList);
                    if (topLeft.HasValue)
                    {
                        var itemRect = new Avalonia.Rect(topLeft.Value.X, topLeft.Value.Y, container.Bounds.Width, container.Bounds.Height);
                        if (marqueeRect.Intersects(itemRect))
                        {
                            intersected.Add(i);
                        }
                    }
                }
            }

            SelectQueueRows(intersected.OrderBy(x => x).ToList(), preview: false, scrollIntoView: false);
            e.Handled = true;
        }
    }

    private void VideoList_PointerReleased(object? sender, Avalonia.Input.PointerReleasedEventArgs e)
    {
        if (_isRubberbanding)
        {
            _isRubberbanding = false;
            e.Pointer.Capture(null);
            var rubberband = this.FindNameScope()?.Find("VideoListRubberband") as Avalonia.Controls.Shapes.Rectangle;
            if (rubberband != null) rubberband.IsVisible = false;
            e.Handled = true;
        }
        else if (_videoDragStartPoint.HasValue && _dragStartItem == null)
        {
            var point = e.GetCurrentPoint(VideoListCtl);
            var diff = point.Position - _videoDragStartPoint.Value;
            if (Math.Max(Math.Abs(diff.X), Math.Abs(diff.Y)) <= 5)
            {
                SelectQueueRows(Array.Empty<int>(), preview: false);
            }
        }

        _videoDragStartPoint = null;
        _dragItemWasSelected = false;
        _dragStartItem = null;
        _dragInitialSelection = null;
    }

    private void VideoList_PointerCaptureLost(object? sender, Avalonia.Input.PointerCaptureLostEventArgs e)
    {
        if (_isRubberbanding)
        {
            _isRubberbanding = false;
            var rubberband = this.FindNameScope()?.Find("VideoListRubberband") as Avalonia.Controls.Shapes.Rectangle;
            if (rubberband != null) rubberband.IsVisible = false;
        }
        _videoDragStartPoint = null;
        _dragItemWasSelected = false;
        _dragStartItem = null;
        _dragInitialSelection = null;
    }

    private void VideoList_DragOver(object? sender, Avalonia.Input.DragEventArgs e)
    {
        if (e.DataTransfer.Contains(VideoItemFormat)) { e.DragEffects = Avalonia.Input.DragDropEffects.Move; SetVideoListDragState(true); ShowDropIndicator(e); }
        else if (e.DataTransfer.Contains(Avalonia.Input.DataFormat.File))
        {
            e.DragEffects = Avalonia.Input.DragDropEffects.Copy;
            SetVideoListDragState(true);
            HideDropIndicator();
        }
        else { e.DragEffects = Avalonia.Input.DragDropEffects.None; SetVideoListDragState(false); HideDropIndicator(); }
    }

    private void VideoList_DragLeave(object? sender, Avalonia.Input.DragEventArgs e) { SetVideoListDragState(false); HideDropIndicator(); }

    private void VideoList_Drop(object? sender, Avalonia.Input.DragEventArgs e)
    {
        SetVideoListDragState(false);
        HideDropIndicator();
        if (e.DataTransfer.Contains(VideoItemFormat))
        {
            string? payload = e.DataTransfer.TryGetValue(VideoItemFormat);
            if (payload == null) return;

            int oldIndex = -1;
            if (Guid.TryParse(payload, out Guid dragClipId))
            {
                _clipIds.EnsureCount(VideoQueue.Count);
                oldIndex = _clipIds.IndexOf(dragClipId);
            }
            else
            {
                oldIndex = VideoQueue.IndexOf(payload);
            }

            if (oldIndex < 0) return;

            int targetIndex = ComputeDropIndex(e);
            if (targetIndex >= 0 && targetIndex != oldIndex)
            {
                if (targetIndex > oldIndex) targetIndex--;
                targetIndex = Math.Clamp(targetIndex, 0, VideoQueue.Count - 1);
                if (targetIndex != oldIndex)
                {
                    VideoQueue.Move(oldIndex, targetIndex);
                    SelectQueueRow(targetIndex, preview: false);
                    RedrawTimelineSelection();
                }
            }
            var videoList = VideoListCtl;
            if (videoList != null) foreach (var container in videoList.GetRealizedContainers().Cast<ListBoxItem>()) container.Opacity = 1.0;
        }
        else
        {
            var dropped = e.DataTransfer.TryGetFiles();
            if (dropped != null)
            {
                AddExternalVideosAsync(dropped.Select(f => f.Path.LocalPath).ToArray()).Forget();
            }
        }
    }

    private async Task AddExternalVideosAsync(string[] paths)
    {
        await _externalDropGate.WaitAsync();
        try
        {
            await AddExternalVideosCoreAsync(paths);
        }
        finally
        {
            _externalDropGate.Release();
        }
    }

    private async Task AddExternalVideosCoreAsync(string[] paths)
    {
        int addedCount = 0;
        int skippedCount = 0;
        int unsupportedCount = 0;

        foreach (var rawPath in paths)
        {
            string ext = System.IO.Path.GetExtension(rawPath).ToLowerInvariant();
            if (ext is not (".mp4" or ".mkv" or ".avi" or ".mov"))
            {
                unsupportedCount++;
                continue;
            }

            string path = NormalizeVideoPath(rawPath);
            if (!await ShouldAddVideoToQueueAsync(path))
            {
                skippedCount++;
                continue;
            }

            VideoQueue.Add(path);
            addedCount++;
        }

        if (addedCount > 0)
        {
            var vl = VideoListCtl;
            if (vl != null && vl.SelectedIndex < 0 && VideoQueue.Count > 0) vl.SelectedIndex = 0;
        }

        string status = addedCount == 0 && skippedCount == 0 && unsupportedCount > 0
            ? "Drop MP4, MKV, AVI, or MOV files."
            : skippedCount > 0 || unsupportedCount > 0
                ? $"{addedCount} video file(s) added. {skippedCount + unsupportedCount} file(s) skipped."
                : $"{addedCount} video file(s) added.";
        SetQueueStatus(status, addedCount == 0);
        RuntimeLog.Info("UI", $"Added {addedCount} external video file(s) via drag & drop.");
    }

    private int ComputeDropIndex(Avalonia.Input.DragEventArgs e)
    {
        var videoList = VideoListCtl;
        if (videoList == null || VideoQueue.Count == 0) return 0;
        var pos = e.GetPosition(videoList);
        var containers = videoList.GetRealizedContainers()
            .Cast<ListBoxItem>()
            .Select(c => (Item: c, Index: videoList.IndexFromContainer(c)))
            .Where(x => x.Index >= 0)
            .OrderBy(x => x.Index)
            .ToList();

        for (int idx = 0; idx < containers.Count; idx++)
        {
            var bounds = containers[idx].Item.Bounds;
            if (pos.X >= bounds.Left && pos.X <= bounds.Right &&
                pos.Y >= bounds.Top && pos.Y <= bounds.Bottom)
            {
                double midY = bounds.Top + bounds.Height / 2.0;
                return pos.Y < midY ? containers[idx].Index : containers[idx].Index + 1;
            }
        }
        if (containers.Count > 0)
        {
            var lastBounds = containers[^1].Item.Bounds;
            if (pos.Y > lastBounds.Bottom) return VideoQueue.Count;
        }
        return 0;
    }

    private void ShowDropIndicator(Avalonia.Input.DragEventArgs e)
    {
        var indicator = this.FindControl<Border>("DropIndicator");
        var videoList = VideoListCtl;
        if (indicator == null || videoList == null || VideoQueue.Count == 0) return;
        int targetIndex = ComputeDropIndex(e);
        var containers = videoList.GetRealizedContainers().Cast<ListBoxItem>().ToList();
        if (containers.Count == 0) return;
        double y = 0;
        if (targetIndex >= VideoQueue.Count)
        {
            int lastIdx = VideoQueue.Count - 1;
            var last = (ListBoxItem?)videoList.ContainerFromIndex(lastIdx)
                       ?? containers.LastOrDefault(c => videoList.IndexFromContainer(c) == lastIdx);
            if (last != null) y = last.Bounds.Bottom;
        }
        else
        {
            var target = (ListBoxItem?)videoList.ContainerFromIndex(targetIndex)
                         ?? containers.FirstOrDefault(c => videoList.IndexFromContainer(c) == targetIndex);
            if (target != null) y = target.Bounds.Top;
        }
        indicator.IsVisible = true;
        indicator.Margin = new Avalonia.Thickness(4, y - 1.5, 4, 0);
        indicator.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
    }

    private void HideDropIndicator() { var indicator = this.FindControl<Border>("DropIndicator"); if (indicator != null) indicator.IsVisible = false; }

    private void SetVideoListDragState(bool active)
    {
        var frame = this.FindControl<Border>("VideoListFrame");
        if (frame == null) return;
        frame.Background = active
            ? Infrastructure.ThemeResources.Brush(frame, "AppPanelBrush", new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#334155")))
            : Infrastructure.ThemeResources.Brush(frame, "AppSurfaceBrush", new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#1e293b")));
        frame.BorderBrush = active
            ? Infrastructure.ThemeResources.Brush(frame, "AppFocusInnerBrush", new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#38bdf8")))
            : Infrastructure.ThemeResources.Brush(frame, "AppBorderBrush", new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#475569")));
}

    private PreviewDetachController? _previewDetach;

    private void WirePreviewDetach()
    {
        var btn = this.FindControl<Button>("MergerDetachPreviewBtn");
        if (btn == null) return;

        _previewDetach = new PreviewDetachController(
            this,
            PreviewDetachController.MergerKey,
            "Preview Monitor — Video Merger",
            () => _videoHost);

        _previewDetach.StateChanged += detached =>
        {
            var watermark = this.FindControl<Avalonia.Controls.Border>("MergerPreviewDetachedWatermark");
            if (watermark != null) watermark.IsVisible = detached;
            _previewDetach!.SyncButton(btn);
        };

        _previewDetach.DetachUnavailable += why => RuntimeLog.Info("UI", why);

        btn.Click += (_, _) => _previewDetach.Toggle();
        _previewDetach.SyncButton(btn);
    }
}
