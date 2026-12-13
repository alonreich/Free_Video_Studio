using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.Core.Media;

public class MpvIpcClient : IDisposable
{
    private nint _mpvHandle;
    private Thread? _eventLoopThread;
    private CancellationTokenSource? _cts;
    private bool _ownsHandle;
    private volatile bool _disposed;
    private readonly object _nativeReadGate = new();
    private readonly MpvCommandQueue _commands;

    private volatile bool _isPaused;
    private volatile bool _isEof;

    private static int _playingClientCount;
    private bool _countedAsPlaying;
    private readonly object _playbackGate = new();

    private ulong _timePosObsId;
    private ulong _pauseObsId;
    private ulong _durationObsId;
    private ulong _eofObsId;
    private ulong _fpsObsId;
    private ulong _channelsObsId;
    private ulong _outChannelsObsId;
    private ulong _widthObsId;
    private ulong _heightObsId;
    private int _sourceChannels;
    private int _outputChannels;
    private string _appAudioFilter = "";
    private string _aid = "auto";

    public static int GlobalMasterVolume { get; private set; } = 100;
    public static bool GlobalMuted { get; private set; }
    public static bool MasterAppliedBySystem { get; private set; }

    public static event Action<int>? GlobalMasterVolumeChanged;

    public static void SetGlobalMasterVolume(int volume)
    {
        GlobalMasterVolume = Math.Clamp(volume, 0, 100);
        GlobalMasterVolumeChanged?.Invoke(GlobalMasterVolume);
    }

    public static void SetGlobalMuted(bool muted)
    {
        if (GlobalMuted == muted) return;
        GlobalMuted = muted;
        GlobalMasterVolumeChanged?.Invoke(GlobalMasterVolume);
    }

    public static void SetMasterAppliedBySystem(bool bySystem)
    {
        if (MasterAppliedBySystem == bySystem) return;
        MasterAppliedBySystem = bySystem;
        GlobalMasterVolumeChanged?.Invoke(GlobalMasterVolume);
    }

    public static double PerceptualGain(double percent)
    {
        double p = Math.Clamp(double.IsFinite(percent) ? percent : 0.0, 0.0, 100.0) / 100.0;
        return p * p * p;
    }

    public static double PositionForGain(double gain) =>
        100.0 * Math.Cbrt(Math.Clamp(double.IsFinite(gain) ? gain : 0.0, 0.0, 1.0));

    public static double MasterLinearGain =>
        GlobalMuted ? 0.0 : MasterAppliedBySystem ? 1.0 : PerceptualGain(GlobalMasterVolume);

    public static double PlayerMpvVolume(double balanceLinear = 1.0)
    {
        if (GlobalMuted) return 0.0;
        double master = MasterAppliedBySystem ? 100.0 : Math.Clamp(GlobalMasterVolume, 0, 100);
        double b = Math.Max(0.0, double.IsFinite(balanceLinear) ? balanceLinear : 0.0);
        return Math.Min(100.0, master * Math.Cbrt(b));
    }

    public double CurrentTime { get; private set; }
    public double Duration { get; private set; }
    private readonly object _seekGate = new();
    private volatile bool _seekInProgress;
    private bool _seekObserved;
    private string? _pendingSeekCommand;
    private ulong _activeSeekId;
    private long _activeSeekSession;
    private bool _activeSeekAccepted, _seekRestartObserved;
    private ulong _probeSeekId;
    private long _seekStartedAt, _commandStartedAt;
    private ulong _commandId;
    private long _session;
    private volatile bool _mediaReady;
    private bool _mediaLoading, _loadStarted;
    private long _loadAcceptedAt;
    internal const string SeekHoldTag = "SEEKHOLD_01";
    private ulong _pauseRequestId;
    private bool _observedPause;
    private volatile bool _requiresReload;
    private ulong _nextProbeId = 1UL << 63;
    private ulong _seekStateReply, _seekPositionReply;
    private const ulong RecoveryStopReply = ulong.MaxValue;
    internal static readonly TimeSpan NativeWorkTimeout = TimeSpan.FromSeconds(10);
    public event Action<string>? PlaybackFaulted;

    public bool IsSeeking => _seekInProgress;
    public bool IsMediaReady => _mediaReady || IsSimulatedForTesting;
    private bool HoldsSeeksForLoad => _mediaLoading && Stopwatch.GetElapsedTime(_loadAcceptedAt) < NativeWorkTimeout;
    public bool IsPaused { get => _isPaused; private set => _isPaused = value; }
    public bool IsEof { get => _isEof; private set => _isEof = value; }

    internal bool IsSimulatedForTesting { get; set; }

    internal void SetStateForTesting(double currentTime, double duration, bool isPaused, bool isEof)
    {
        IsSimulatedForTesting = true;
        CurrentTime = Math.Max(0, currentTime);
        Duration = Math.Max(0, duration);
        IsPaused = isPaused;
        IsEof = isEof;
    }

    public static bool AnyPlaybackActive => Volatile.Read(ref _playingClientCount) > 0;

    private void UpdatePlaybackContribution()
    {
        lock (_playbackGate)
        {
            bool playing = !_disposed && _mpvHandle != nint.Zero
                           && Duration > 0 && !IsPaused && !IsEof;
            if (playing == _countedAsPlaying) return;
            _countedAsPlaying = playing;
            if (playing) Interlocked.Increment(ref _playingClientCount);
            else Interlocked.Decrement(ref _playingClientCount);
        }
    }
    public int VideoWidth { get; private set; }
    public int VideoHeight { get; private set; }

    public double VideoFps { get; private set; }

    public event Action<double>? TimePosChanged;

    public event Action? SeekCompleted;

    public event Action<bool>? PauseChanged;

    private readonly Action<string>? _logMessage;
    public MpvIpcClient(nint mpvHandle) : this(mpvHandle, null) { }
    public MpvIpcClient(nint mpvHandle, Action<string>? logMessage) : this()
    {
        _logMessage = logMessage;
        if (logMessage != null) MpvWrapper.mpv_request_log_messages(mpvHandle, "v");
        _mpvHandle = mpvHandle;
        _ownsHandle = false;
        StartEventLoop();
    }

    public MpvIpcClient()
    {
        _commands = new MpvCommandQueue(OnCommandFinished);
        _mpvHandle = nint.Zero;
        _ownsHandle = false;
    }

    internal string? AudioOnlyOutput { private get; init; }

    public Task StartAudioOnlyAsync(string mpvPath)
    {
        _mpvHandle = MpvWrapper.mpv_create();
        if (_mpvHandle == nint.Zero)
            throw new InvalidOperationException(
                "Failed to create mpv handle for audio-only mode. " +
                "Ensure libmpv-2.dll is available on the search path.");

        _ownsHandle = true;

        try
        {
            MpvWrapper.mpv_set_option_string(_mpvHandle, "vo", "null");

            MpvWrapper.mpv_set_option_string(_mpvHandle, "vid", "no");

            if (AudioOnlyOutput != null && MpvWrapper.mpv_set_option_string(_mpvHandle, "ao", AudioOnlyOutput) < 0)
                throw new InvalidOperationException($"Could not select audio output '{AudioOnlyOutput}'.");

            MpvWrapper.mpv_set_option_string(_mpvHandle, "terminal", "no");

            MpvWrapper.mpv_set_option_string(_mpvHandle, "idle", "yes");
            MpvWrapper.mpv_set_option_string(_mpvHandle, "ytdl", "no");
            MpvWrapper.mpv_set_option_string(_mpvHandle, "volume", PlayerMpvVolume().ToString(CultureInfo.InvariantCulture));

            int err = MpvWrapper.mpv_initialize(_mpvHandle);
            if (err < 0)
                throw new InvalidOperationException(
                    $"mpv_initialize failed with error code {err} (audio-only mode).");

            StartEventLoop();
            return Task.CompletedTask;
        }
        catch
        {
            MpvWrapper.SafeDestroy(ref _mpvHandle);
            _ownsHandle = false;
            throw;
        }
    }

    private void StartEventLoop()
    {
        if (_mpvHandle == nint.Zero) return;

        _cts = new CancellationTokenSource();

        _timePosObsId = MpvWrapper.ObserveProperty(_mpvHandle, "time-pos", MpvWrapper.MpvFormat.Double);
        _pauseObsId   = MpvWrapper.ObserveProperty(_mpvHandle, "pause",     MpvWrapper.MpvFormat.Double);
        _durationObsId = MpvWrapper.ObserveProperty(_mpvHandle, "duration",  MpvWrapper.MpvFormat.Double);
        _eofObsId     = MpvWrapper.ObserveProperty(_mpvHandle, "eof-reached", MpvWrapper.MpvFormat.Double);
        _fpsObsId     = MpvWrapper.ObserveProperty(_mpvHandle, "container-fps", MpvWrapper.MpvFormat.Double);
        _channelsObsId = MpvWrapper.ObserveProperty(_mpvHandle, "audio-params/channel-count", MpvWrapper.MpvFormat.Double);
        _outChannelsObsId = MpvWrapper.ObserveProperty(_mpvHandle, "audio-out-params/channel-count", MpvWrapper.MpvFormat.Double);
        _widthObsId = MpvWrapper.ObserveProperty(_mpvHandle, "width", MpvWrapper.MpvFormat.Double);
        _heightObsId = MpvWrapper.ObserveProperty(_mpvHandle, "height", MpvWrapper.MpvFormat.Double);
        MpvWrapper.mpv_hook_add(_mpvHandle, 0, PreloadedHook, 0);

        _eventLoopThread = new Thread(EventLoopWorker)
        {
            Name = "MpvEventLoop",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _eventLoopThread.Start(_cts.Token);
    }

    private void EventLoopWorker(object? obj)
    {
        var token = (CancellationToken)obj!;

        try
        {
            while (!token.IsCancellationRequested && _mpvHandle != nint.Zero && !_disposed)
            {
                try
                {
                    PumpCommand();
                    CheckNativeWorkTimeout();
                    MpvWrapper.MpvEvent ev = MpvWrapper.WaitEvent(_mpvHandle, 0.02);

                    if (token.IsCancellationRequested || _disposed) break;

                    switch (ev.EventId)
                    {
                        case MpvWrapper.MpvEventId.LogMessage:
                            if (ev.Data != nint.Zero) _logMessage?.Invoke(MpvWrapper.ReadLogMessage(ev.Data));
                            break;
                        case MpvWrapper.MpvEventId.PropertyChange:
                            HandlePropertyChange(ev);
                            break;
                        case MpvWrapper.MpvEventId.Hook:
                            HandleHook(ev);
                            break;

                        case MpvWrapper.MpvEventId.Seek:
                            lock (_seekGate)
                            {
                                if (_activeSeekId != 0 && _activeSeekSession == _session)
                                    _seekObserved = true;
                            }
                            break;

                        case MpvWrapper.MpvEventId.PlaybackRestart:
                            lock (_seekGate) _seekRestartObserved = _activeSeekId != 0;
                            ProbeSeekCompletion();
                            break;

                        case MpvWrapper.MpvEventId.CommandReply:
                        case MpvWrapper.MpvEventId.GetPropertyReply:
                            HandleReply(ev);
                            break;

                        case MpvWrapper.MpvEventId.StartFile:
                            _mediaReady = false;
                            _loadStarted = true;
                            break;
                        case MpvWrapper.MpvEventId.FileLoaded:
                            _mediaReady = true;
                            _mediaLoading = false;
                            break;
                        case MpvWrapper.MpvEventId.EndFile:
                            if (_mediaReady) CompleteSeek(cancelled: true);
                            _mediaReady = false;
                            if (_loadStarted) _mediaLoading = false;
                            break;

                        case MpvWrapper.MpvEventId.Shutdown:
                            return;
                    }

                    ProbeSeekCompletion();
                }
                catch (Exception swallowed2)
                {
                    global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Swallowed(swallowed2);
                }
            }
        }
        finally
        {
            _commands.Close(_disposed ? MpvCommandStatus.Disposed : MpvCommandStatus.Unavailable);
            CompleteSeek(cancelled: true);
            _eventLoopExited = true;
        }
    }

    private void PumpCommand()
    {
        MpvCommandQueue.Request? request;
        lock (_seekGate)
        {
            if (_disposed || _requiresReload) return;
            request = _commands.Take(_activeSeekId != 0 || HoldsSeeksForLoad);
            if (request == null) return;
            _commandId = request.Id;
            _commandStartedAt = Stopwatch.GetTimestamp();
            if (request.IsSeek)
            {
                _activeSeekId = request.Id;
                _activeSeekSession = request.Session;
                _seekStartedAt = _commandStartedAt;
                _seekObserved = _seekRestartObserved = _activeSeekAccepted = false;
                _probeSeekId = 0;
            }
        }
        int error = request.ReadProperty is { } property
            ? MpvWrapper.mpv_get_property_async(_mpvHandle, request.Id, property, MpvWrapper.MpvFormat.String)
            : MpvWrapper.CommandAsync(_mpvHandle, request.Id, WithComposedAf(request.Arguments));
        if (error < 0) _commands.Complete(request.Id, new(MpvCommandStatus.Rejected, error));
    }

    private void HandleReply(MpvWrapper.MpvEvent ev)
    {
        string? value = null;
        if (ev.EventId == MpvWrapper.MpvEventId.GetPropertyReply && ev.Error >= 0)
        {
            var property = MpvWrapper.ReadEventProperty(ev);
            if (property.Format == MpvWrapper.MpvFormat.String && property.Data != 0)
                value = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(property.Data));
        }
        if (ev.ReplyUserdata == RecoveryStopReply)
        {
            if (ev.Error >= 0) CompleteSeek(cancelled: true);
            else CoreLogger.Fail("MPV", $"Recovery stop rejected ({ev.Error}); player must be recreated.");
            return;
        }
        if (ev.ReplyUserdata >= (1UL << 63))
        {
            lock (_seekGate)
            {
                if (ev.ReplyUserdata != _seekStateReply && ev.ReplyUserdata != _seekPositionReply) return;
                if (_probeSeekId == 0 || _probeSeekId != _activeSeekId || _activeSeekSession != _session)
                { _probeSeekId = 0; return; }
                if (ev.ReplyUserdata == _seekStateReply && ev.Error >= 0 && value == "no")
                {
                    _seekPositionReply = ++_nextProbeId;
                    int error = MpvWrapper.mpv_get_property_async(_mpvHandle, _seekPositionReply, "time-pos", MpvWrapper.MpvFormat.String);
                    if (error < 0) _probeSeekId = 0;
                    return;
                }
                if (ev.ReplyUserdata != _seekPositionReply || ev.Error < 0 ||
                    !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double position))
                { _probeSeekId = 0; return; }
                CurrentTime = Math.Max(0, position);
            }
            CompleteSeek(cancelled: false);
            return;
        }
        _commands.Complete(ev.ReplyUserdata,
            new(ev.Error < 0 ? MpvCommandStatus.Rejected : MpvCommandStatus.Accepted, ev.Error, value));
    }

    private void ProbeSeekCompletion()
    {
        lock (_seekGate)
        {
            if (_requiresReload || _disposed || _activeSeekId == 0 || _probeSeekId != 0 ||
                !_activeSeekAccepted || !_seekObserved || !_seekRestartObserved || _activeSeekSession != _session) return;
            _probeSeekId = _activeSeekId;
            _seekStateReply = ++_nextProbeId;
            if (MpvWrapper.mpv_get_property_async(_mpvHandle, _seekStateReply, "seeking", MpvWrapper.MpvFormat.String) < 0)
                _probeSeekId = 0;
        }
    }

    private void OnCommandFinished(MpvCommandQueue.Request request, MpvCommandResult result)
    {
        bool cancelSeek = false;
        lock (_seekGate)
        {
            if (_commandId == request.Id) _commandId = 0;
            if (request.Id == _pauseRequestId)
            {
                _pauseRequestId = 0;
                if (!result.Succeeded) IsPaused = _observedPause;
            }
            if (request.IsSeek && request.Id == _activeSeekId)
            {
                _activeSeekAccepted = result.Succeeded;
                cancelSeek = result.Status == MpvCommandStatus.Rejected;
            }
            if (result.Succeeded && request.Arguments[0] is "stop" or "loadfile")
            {
                cancelSeek = true;
                _mediaReady = false;
                _mediaLoading = request.Arguments[0] == "loadfile";
                _loadStarted = false;
                _loadAcceptedAt = Stopwatch.GetTimestamp();
                if (request.Arguments[0] == "stop") Duration = 0;
            }
            if (_activeSeekId == 0) _seekInProgress = _commands.HasSeeks;
        }
        if (cancelSeek) CompleteSeek(cancelled: true);
        if (result.Status is MpvCommandStatus.Rejected or MpvCommandStatus.QueueFull)
        {
            string detail = DescribeFailure(request.Arguments, result, _ownsHandle, _mediaReady, _mediaLoading);
            if (IsUnavailableRead(request.ReadProperty, result, _mediaReady)) CoreLogger.Debug("MPV", detail);
            else CoreLogger.Warn("MPV", detail);
        }
        UpdatePlaybackContribution();
    }

    internal static bool IsUnavailableRead(string? readProperty, MpvCommandResult result, bool mediaReady)
        => readProperty != null && !mediaReady && result.Status == MpvCommandStatus.Rejected && result.NativeError == PropertyUnavailable;

    private const int PropertyUnavailable = -10;
    private const int CommandFailed = -12;

    internal static string DescribeFailure(IReadOnlyList<string> arguments, MpvCommandResult result, bool soundOnly, bool mediaReady, bool mediaLoading)
    {
        string what = arguments[0] switch
        {
            "get" or "set" when arguments.Count > 1 => $"{arguments[0]} {arguments[1]}",
            "seek" => string.Join(' ', arguments),
            _ => arguments[0],
        };
        string why = result.NativeError switch
        {
            PropertyUnavailable => ", value not available",
            CommandFailed => ", command failed",
            _ => string.Empty,
        };
        string state = mediaReady ? "file open" : mediaLoading ? "file still opening" : "no file open";
        return $"{what}: {result.Status} ({result.NativeError}{why}); {(soundOnly ? "sound" : "video")} player, {state}.";
    }

    private void CheckNativeWorkTimeout()
    {
        lock (_seekGate)
        {
            if (_requiresReload || _disposed) return;
            bool overdue = (_commandId != 0 && Stopwatch.GetElapsedTime(_commandStartedAt) > NativeWorkTimeout) ||
                (_activeSeekId != 0 && Stopwatch.GetElapsedTime(_seekStartedAt) > NativeWorkTimeout);
            if (!overdue) return;
            _requiresReload = true;
            _commands.Close(MpvCommandStatus.TimedOut);
        }
        int error = MpvWrapper.CommandAsync(_mpvHandle, RecoveryStopReply, ["stop"]);
        string message = "Preview command/seek timed out; stopping the player. Reopen the preview to recover.";
        CoreLogger.Fail("MPV", message + (error < 0 ? $" Stop rejected ({error})." : ""));
        PlaybackFaulted?.Invoke(message);
    }

    private void CompleteSeek(bool cancelled)
    {
        bool notify;
        lock (_seekGate)
        {
            if (!cancelled && (_activeSeekSession != _session || !_activeSeekAccepted || !_seekObserved)) return;
            bool wasSeeking = _seekInProgress;
            _activeSeekId = _probeSeekId = 0;
            _seekObserved = _seekRestartObserved = _activeSeekAccepted = false;
            _seekInProgress = _commands.HasSeeks;
            if (!_seekInProgress) _pendingSeekCommand = null;
            notify = wasSeeking && !_seekInProgress;
        }
        if (notify) SeekCompleted?.Invoke();
    }

    private void HandlePropertyChange(MpvWrapper.MpvEvent ev)
    {
        MpvWrapper.MpvEventProperty prop = MpvWrapper.ReadEventProperty(ev);
        string? name = MpvWrapper.GetEventPropertyName(prop);
        if (name == null) return;

        double value = MpvWrapper.ReadEventPropertyDouble(prop);

        switch (name)
        {
            case "time-pos":
                double time = value >= 0 ? value : 0;
                if (Math.Abs(time - CurrentTime) > 0.001)
                {
                    CurrentTime = time;
                    TimePosChanged?.Invoke(time);
                }
                break;

            case "pause":
                bool paused = value > 0.5;
                _observedPause = paused;
                if (_pauseRequestId != 0) break;
                if (paused != IsPaused)
                {
                    IsPaused = paused;
                    PauseChanged?.Invoke(paused);
                }
                UpdatePlaybackContribution();
                break;

            case "duration":
                Duration = value > 0 ? value : 0;
                UpdatePlaybackContribution();
                break;

            case "eof-reached":
                IsEof = value > 0.5 && !_seekInProgress && _pauseRequestId == 0;
                UpdatePlaybackContribution();
                break;

            case "container-fps":
                if (value > 1.0 && value < 1000.0) VideoFps = value;
                break;

            case "width":
                if (value >= 1) VideoWidth = (int)Math.Round(value);
                break;

            case "height":
                if (value >= 1) VideoHeight = (int)Math.Round(value);
                break;

            case "audio-params/channel-count":
                OnSourceChannels((int)Math.Round(value));
                break;

            case "audio-out-params/channel-count":
                OnOutputChannels((int)Math.Round(value));
                break;
        }
    }

    public string? GetPropertyString(string name)
    {
        using var blocking = BlockingCallTracker.Enter($"mpv get_property_string({name})");
        lock (_nativeReadGate)
        {
            if (_disposed || _mpvHandle == nint.Zero) return null;
            return MpvWrapper.GetPropertyString(_mpvHandle, name);
        }
    }

    public async Task<string?> ReadPropertyAsync(string name)
    {
        var result = await GetPropertyStringAsync(name).ConfigureAwait(false);
        return result.Succeeded ? result.Value : null;
    }

    public Task<MpvCommandResult> GetPropertyStringAsync(string name) =>
        Enqueue(["get", name], readProperty: name);

    public Task<MpvCommandResult> SendCommandAsync(params object[] args)
    {
        if (args.Length == 0) return Task.FromResult(new MpvCommandResult(MpvCommandStatus.Rejected));
        string[] argv = args.Select(a => a is IFormattable f
            ? f.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty : a?.ToString() ?? string.Empty).ToArray();
        return Enqueue(argv);
    }

    private Task<MpvCommandResult> Enqueue(string[] args, string? readProperty = null)
    {
        lock (_seekGate)
        {
            if (_disposed || _requiresReload)
                return Task.FromResult(new MpvCommandResult(_disposed ? MpvCommandStatus.Disposed : MpvCommandStatus.Unavailable));

            if (_mpvHandle == 0)
            {
                if (IsSimulatedForTesting)
                {
                    if (args.Length > 2 && args[0] == "set" && args[1] == "pause")
                    {
                        IsPaused = args[2] == "yes";
                        if (!IsPaused) IsEof = false;
                    }
                    else if (args.Length > 1 && args[0] == "seek" && double.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double target))
                    {
                        CurrentTime = Math.Max(0, target);
                        IsEof = false;
                    }
                    return Task.FromResult(new MpvCommandResult(MpvCommandStatus.Accepted));
                }
                return Task.FromResult(new MpvCommandResult(MpvCommandStatus.Unavailable));
            }

            bool seek = readProperty == null && args[0] == "seek";
            bool absolute = seek && args.Length > 2 && args[2].Contains("absolute", StringComparison.Ordinal);
            string key = string.Join("\0", args);
            if (absolute && _seekInProgress && _pendingSeekCommand == key)
                return Task.FromResult(new MpvCommandResult(MpvCommandStatus.Accepted));
            if (readProperty == null && args[0] is "stop" or "loadfile")
            {
                ++_session;
                _commands.CancelPendingSeeks();
            }
            var request = _commands.Enqueue(new MpvCommandQueue.Request
            {
                Arguments = args, ReadProperty = readProperty, Session = _session,
                CoalesceKey = absolute ? "absolute-seek" : args[0] == "set" && args.Length > 2 ? "set:" + args[1] : null
            });
            if (request.Admitted)
            {
                if (seek)
                {
                    _pendingSeekCommand = key;
                    _seekInProgress = true;
                    IsEof = false;
                }
                if (args[0] == "set" && args.Length > 2 && args[1] == "pause")
                {
                    _pauseRequestId = request.Id;
                    IsPaused = args[2] == "yes";
                    if (!IsPaused) IsEof = false;
                }
            }
            return request.Task;
        }
    }

    public int SourceChannels => _sourceChannels;

    public int OutputChannels => _outputChannels;

    public const string PreloadedHook = "on_preloaded";

    private static readonly string ComposedAfMarker = new('', 1);

    public string AppliedAudioFilter
    {
        get { lock (_seekGate) return ComposedAf(); }
    }

    private string ComposedAf() => AudioLayout.JoinAf(AudioLayout.MpvAf(_sourceChannels, _outputChannels), _appAudioFilter);

    private string[] WithComposedAf(string[] args)
    {
        if (args.Length != 3 || !ReferenceEquals(args[2], ComposedAfMarker)) return args;
        lock (_seekGate) return [args[0], args[1], ComposedAf()];
    }

    private bool TakeSourceChannels(int channels)
    {
        if (channels <= 0) return false;
        bool before = AudioLayout.WantsMonoUpmix(_sourceChannels, _outputChannels);
        _sourceChannels = channels;
        return before != AudioLayout.WantsMonoUpmix(_sourceChannels, _outputChannels);
    }

    private bool TakeOutputChannels(int channels)
    {
        if (channels <= 0) return false;
        bool before = AudioLayout.WantsMonoUpmix(_sourceChannels, _outputChannels);
        _outputChannels = channels;
        return before != AudioLayout.WantsMonoUpmix(_sourceChannels, _outputChannels);
    }

    private void OnOutputChannels(int channels)
    {
        lock (_seekGate)
        {
            if (TakeOutputChannels(channels)) Enqueue(["set", "af", ComposedAfMarker]).Forget();
        }
    }

    private void OnSourceChannels(int channels)
    {
        lock (_seekGate)
        {
            if (TakeSourceChannels(channels)) Enqueue(["set", "af", ComposedAfMarker]).Forget();
        }
    }

    private void HandleHook(MpvWrapper.MpvEvent ev)
    {
        if (ev.Data == nint.Zero) return;
        var hook = Marshal.PtrToStructure<MpvWrapper.MpvEventHook>(ev.Data);
        try
        {
            int channels = AudioLayout.ChannelsOfTrackToPlay(
                MpvWrapper.GetPropertyString(_mpvHandle, "track-list"), MpvWrapper.GetPropertyString(_mpvHandle, "aid"));
            bool monoOutput = AudioLayout.IsMonoOutputOption(MpvWrapper.GetPropertyString(_mpvHandle, "audio-channels"));
            string? af = null;
            lock (_seekGate)
            {
                bool changed = monoOutput && TakeOutputChannels(1);
                if (TakeSourceChannels(channels) | changed) af = ComposedAf();
            }
            if (af != null) MpvWrapper.mpv_set_property_string(_mpvHandle, "af", af);
        }
        catch (Exception ex) { CoreLogger.Swallowed(ex); }
        finally
        {
            MpvWrapper.mpv_hook_continue(_mpvHandle, hook.Id);
        }
    }

    public Task<MpvCommandResult> SetPropertyAsync(string name, string value)
    {
        lock (_seekGate)
        {
            if (name == "aid") _aid = value ?? "auto";
            if (name == "af")
            {
                _appAudioFilter = value ?? "";
                return Enqueue(["set", "af", ComposedAfMarker]);
            }
            if (name == "pause" && value == "no" && IsEof && !_seekInProgress && (Duration <= 0 || CurrentTime >= Duration - 0.05))
                SendCommandAsync("seek", 0, "absolute").Forget();
            return Enqueue(["set", name, value!]);
        }
    }

    public Task ApplyPreviewGainAsync(double balanceLinear = 1.0) =>
        SetPropertyDoubleAsync("volume", PlayerMpvVolume(balanceLinear));

    public Task<MpvCommandResult> SetPropertyDoubleAsync(string name, double value) =>
        SetPropertyAsync(name, value.ToString("R", CultureInfo.InvariantCulture));

    public Task<MpvCommandResult> LoadFileAsync(string path, double? startTime = null) =>
        LoadFileFromAsync(path, (startTime ?? 0).ToString("R", CultureInfo.InvariantCulture));

    public Task<MpvCommandResult> LoadFileFromAsync(string path, string mpvStart)
    {
        lock (_seekGate)
        {
            Task<MpvCommandResult> start = SetPropertyAsync("start", mpvStart);
            string aid = AudioTrackChoice.MpvAid(path);
            if (aid != _aid) start = LoadResultAsync(start, SetPropertyAsync("aid", aid));
            Task<MpvCommandResult> load = SendCommandAsync("loadfile", path);
            Task<MpvCommandResult> play = SetPropertyAsync("pause", "no");
            return LoadResultAsync(start, load, play);
        }
    }

    private static async Task<MpvCommandResult> LoadResultAsync(params Task<MpvCommandResult>[] operations)
    {
        MpvCommandResult result = new(MpvCommandStatus.Accepted);
        foreach (var task in operations)
        {
            var next = await task.ConfigureAwait(false);
            if (!next.Succeeded && result.Succeeded) result = next;
        }
        return result;
    }

    public Task<MpvCommandResult> AddSubtitlesAsync(string path, bool select = true) =>
        SendCommandAsync("sub-add", path, select ? "select" : "auto");
    public Task<MpvCommandResult> RemoveSubtitlesAsync() => SendCommandAsync("sub-remove");

    private volatile bool _eventLoopExited;
    public bool IsHandleAbandoned { get; private set; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _commands.Close(MpvCommandStatus.Disposed);

        UpdatePlaybackContribution();

        if (_cts != null)
        {
            try { _cts.Cancel(); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }

            if (_mpvHandle != nint.Zero)
            {
                try { MpvWrapper.mpv_wakeup(_mpvHandle); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }
            }
        }

        if (_ownsHandle && SynchronizationContext.Current != null)
        {
            new Thread(ReleaseNative) { IsBackground = true, Name = "mpv-teardown" }.Start();
            return;
        }
        ReleaseNative();
    }

    private void ReleaseNative()
    {
        using var blocking = BlockingCallTracker.Enter("mpv player teardown");
        bool loopStopped = true;
        if (_cts != null)
        {
            if (_eventLoopThread != null)
            {
                try { loopStopped = _eventLoopThread.Join(TimeSpan.FromSeconds(3)); }
                catch (System.Exception swallowed)
                {
                    loopStopped = false;
                    global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Swallowed(swallowed);
                }
                _eventLoopThread = null;
            }

            try { _cts.Dispose(); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }
            _cts = null;
        }

        bool loopAccountedFor = loopStopped || _eventLoopExited;

        if (!loopAccountedFor)
        {
            CoreLogger.Fail("MPV",
                "The mpv event loop did not stop in time — abandoning the player handle instead of destroying it underneath a live thread.");
            IsHandleAbandoned = true;
            _mpvHandle = nint.Zero;
            return;
        }

        if (_mpvHandle != nint.Zero)
        {
            MpvWrapper.UnobserveProperty(_mpvHandle, _timePosObsId);
            MpvWrapper.UnobserveProperty(_mpvHandle, _pauseObsId);
            MpvWrapper.UnobserveProperty(_mpvHandle, _durationObsId);
            MpvWrapper.UnobserveProperty(_mpvHandle, _eofObsId);
            MpvWrapper.UnobserveProperty(_mpvHandle, _fpsObsId);
            MpvWrapper.UnobserveProperty(_mpvHandle, _channelsObsId);
            MpvWrapper.UnobserveProperty(_mpvHandle, _outChannelsObsId);
            MpvWrapper.UnobserveProperty(_mpvHandle, _widthObsId);
            MpvWrapper.UnobserveProperty(_mpvHandle, _heightObsId);
        }

        lock (_nativeReadGate)
        {
            if (_ownsHandle && _mpvHandle != nint.Zero) MpvWrapper.SafeDestroy(ref _mpvHandle);
            _mpvHandle = nint.Zero;
        }
    }
}
