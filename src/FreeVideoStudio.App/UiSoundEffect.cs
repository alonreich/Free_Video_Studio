using System;
using System.IO;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FreeVideoStudio.App;

public enum UiCue
{
    Click,
    Mark,
    Open,
    Close,
    Process,
    Error,
    Undo,
    Redo,
    Snap,
    ExportStart,
    Drop,
    Warning
}

public enum UiSoundStyle
{
    Current,
    Soft,
    Crisp
}

public static class UiSoundEffect
{
    public const string CueTag = "UISOUNDCUES_01";

    private const int CueCount = 12;

    private const int StyleCount = 3;

    private static readonly string[] CueFiles =
    {
        "click", "mark", "open", "close", "process", "error", "undo", "redo", "snap", "export", "drop", "warning"
    };

    public static readonly (UiCue Cue, string Label, string When)[] Catalog =
    {
        (UiCue.Click, "Click", "Any button you press."),
        (UiCue.Mark, "Mark", "MARK START / MARK END, with the mouse or the keyboard."),
        (UiCue.Open, "Open", "Opening a tool such as the Speed Editor or the Video Merger."),
        (UiCue.Close, "Close", "Closing a tool or confirming a choice."),
        (UiCue.Undo, "Undo", "Ctrl+Z."),
        (UiCue.Redo, "Redo", "Ctrl+Y or Ctrl+Shift+Z."),
        (UiCue.Snap, "Snap", "A marker or block snapping onto the timeline."),
        (UiCue.Drop, "Drop", "A video dropped on the window is accepted."),
        (UiCue.ExportStart, "Export started", "The export begins."),
        (UiCue.Process, "Export finished", "The finished-video window opens."),
        (UiCue.Warning, "Notice", "A short warning such as \"Load a video first\"."),
        (UiCue.Error, "Error", "Something failed."),
    };

    public static string ResourceName(UiCue cue, UiSoundStyle style) => style switch
    {
        UiSoundStyle.Soft => $"UiSound.soft.{CueFiles[(int)cue]}.wav",
        UiSoundStyle.Crisp => $"UiSound.crisp.{CueFiles[(int)cue]}.wav",
        _ => $"UiSound.{CueFiles[(int)cue]}.wav",
    };

    public static UiSoundStyle ParseStyle(string? name) =>
        Enum.TryParse(name, ignoreCase: true, out UiSoundStyle style) && Enum.IsDefined(style) ? style : UiSoundStyle.Current;

    private const double NoticeThrottleMs = 1500;

    private static double MinimumThrottleMs(int cue) => (UiCue)cue is UiCue.Warning or UiCue.Error ? NoticeThrottleMs : MinThrottleMs;

    private const double MinThrottleMs = 80;

    private const double MaxThrottleMs = 350;

    private const int MaxConcurrentVoices = 4;

    private static readonly long[] _lastPlayTicks = new long[CueCount];
    private static readonly double[] _throttleMs = new double[CueCount];
    private static readonly CachedSound?[,] _sounds = new CachedSound?[StyleCount, CueCount];

    private static int _activeVoices;

    private static readonly object _engineLock = new();
    private static WaveOut? _output;
    private static MixingSampleProvider? _mixer;
    private static readonly DeviceRetryGate _deviceGate = new();
    private static bool _shutdown;

    private static readonly WaveFormat MixFormat = WaveFormat.CreateIeeeFloatWaveFormat(44100, 1);

    private static int _suppressionDepth;

    public static IDisposable Suppress()
    {
        Interlocked.Increment(ref _suppressionDepth);
        return new SuppressionScope();
    }

    private sealed class SuppressionScope : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref _suppressionDepth);
            }
        }
    }

    public static void PlayMark() => Play(UiCue.Mark);

    public static void PlayProcess() => Play(UiCue.Process);

    public static void PlayError() => Play(UiCue.Error);

    public const string PreviewTag = "SETCLICKPREVIEW_01";

    public static void PlayPreview(int volumePercent, UiSoundStyle style = UiSoundStyle.Current)
    {
        int v = Math.Clamp(volumePercent, 0, 100);
        if (v == 0) return;
        Play(UiCue.Click, OutputGain(v), style);
    }

    public const int CuePreviewFallbackPercent = 70;

    public static void PlayCuePreview(UiCue cue, UiSoundStyle style, int volumePercent)
    {
        int v = Math.Clamp(volumePercent, 0, 100);
        Play(cue, OutputGain(v > 0 ? v : CuePreviewFallbackPercent), style);
    }

    public static void PlayUndo() => Play(UiCue.Undo);

    public static void PlayRedo() => Play(UiCue.Redo);

    public static void PlaySnap() => Play(UiCue.Snap);

    public static void PlayExportStart() => Play(UiCue.ExportStart);

    public static void PlayDrop() => Play(UiCue.Drop);

    public static void PlayWarning() => Play(UiCue.Warning);

    public const string LevelTag = "UISOUNDLEVEL_01";

    public const double TargetShortTermDbfs = -29.0;

    public const double PeakCeilingDbfs = -12.0;

    public const double ShortTermWindowSec = 0.1;

    internal static float SliderGain(int percent)
    {
        double p = Math.Clamp(percent, 0, 100) / 100.0;
        return (float)(p * p * p);
    }

    internal static float OutputGain(int percent) =>
        (float)(SliderGain(percent) * FreeVideoStudio.Core.Media.MpvIpcClient.MasterLinearGain);

    internal static (double ShortTermDbfs, double PeakDbfs) Measure(float[] samples, int sampleRate, int channels)
    {
        if (samples.Length == 0) return (double.NegativeInfinity, double.NegativeInfinity);
        int window = Math.Max(1, (int)(sampleRate * Math.Max(1, channels) * ShortTermWindowSec));
        int step = Math.Max(1, window / 10);
        double peak = 0, loudest = 0;
        foreach (float s in samples) peak = Math.Max(peak, Math.Abs(s));
        for (int start = 0; start == 0 || start + window <= samples.Length; start += step)
        {
            int end = Math.Min(samples.Length, start + window);
            double sum = 0;
            for (int k = start; k < end; k++) sum += samples[k] * (double)samples[k];
            loudest = Math.Max(loudest, sum / Math.Max(1, end - start));
            if (end == samples.Length) break;
        }
        return (10 * Math.Log10(Math.Max(1e-20, loudest)), 20 * Math.Log10(Math.Max(1e-10, peak)));
    }

    internal static double NormalizationGain(float[] samples, int sampleRate, int channels)
    {
        var (shortTerm, peak) = Measure(samples, sampleRate, channels);
        if (!double.IsFinite(shortTerm) || !double.IsFinite(peak) || peak < -90) return 1.0;
        double gainDb = TargetShortTermDbfs - shortTerm;
        if (peak + gainDb > PeakCeilingDbfs) gainDb = PeakCeilingDbfs - peak;
        return Math.Pow(10, gainDb / 20.0);
    }

    internal static (double ShortTermDbfs, double PeakDbfs)? CueLevel(UiCue cue, UiSoundStyle style = UiSoundStyle.Current)
    {
        var sound = _sounds[(int)style, (int)cue] ?? LoadCue((int)cue, style);
        return sound == null ? null : Measure(sound.AudioData, sound.WaveFormat.SampleRate, sound.WaveFormat.Channels);
    }

    internal static bool SilencedForTests { get; set; }

    public static void Play(UiCue cue) => Play(cue, null, null);

    private static void Play(UiCue cue, float? gainOverride, UiSoundStyle? styleOverride)
    {
        int i = (int)cue;
        if (i < 0 || i >= CueCount) return;
        if (SilencedForTests) return;
        if (_shutdown || !_deviceGate.CanTry(Environment.TickCount64)) return;
        if (Volatile.Read(ref _suppressionDepth) > 0) return;
        if (FreeVideoStudio.Core.Media.MpvIpcClient.GlobalMuted) return;
        if (Volatile.Read(ref _activeVoices) >= MaxConcurrentVoices) return;

        float gain;
        UiSoundStyle style = styleOverride ?? UiSoundStyle.Current;
        if (gainOverride is { } forced) gain = forced;
        else if (!TryReadSettings(out gain, out style)) return;
        if (gain <= 0f) return;

        long now = DateTime.UtcNow.Ticks;
        double windowMs = Math.Max(_throttleMs[i] > 0 ? _throttleMs[i] : MinThrottleMs, MinimumThrottleMs(i));
        long windowTicks = (long)(windowMs * TimeSpan.TicksPerMillisecond);

        long previous = Interlocked.Read(ref _lastPlayTicks[i]);
        if (previous != 0 && now - previous < windowTicks) return;
        if (Interlocked.CompareExchange(ref _lastPlayTicks[i], now, previous) != previous) return;

        Interlocked.Increment(ref _activeVoices);
        try
        {
            ThreadPool.UnsafeQueueUserWorkItem(new WaitCallback(static state =>
            {
                var s = (WorkItem)state!;
                PlayOnWorker(s.CueIndex, s.Gain, s.Style);
            }), new WorkItem(i, gain, style));
        }
        catch (System.Exception swallowed)
        {
            Interlocked.Decrement(ref _activeVoices);
            global::FreeVideoStudio.App.RuntimeLog.Swallowed(swallowed);
        }
    }

    private sealed class WorkItem
    {
        public readonly int CueIndex;
        public readonly float Gain;
        public readonly UiSoundStyle Style;
        public WorkItem(int cueIndex, float gain, UiSoundStyle style) { CueIndex = cueIndex; Gain = gain; Style = style; }
    }

    private static bool TryReadSettings(out float gain, out UiSoundStyle style)
    {
        gain = 1f;
        style = UiSoundStyle.Current;
        try
        {
            var s = Infrastructure.SettingsManager.Instance;
            style = ParseStyle(s.UiSoundStyle);
            if (!s.UiSoundsEnabled) return false;
            int v = Math.Clamp(s.UiSoundVolume, 0, 100);
            if (v == 0) return false;
            gain = OutputGain(v);
            return gain > 0f;
        }
        catch (System.Exception swallowed2)
        {
            global::FreeVideoStudio.App.RuntimeLog.Swallowed(swallowed2);
            return true;
        }
    }

    private static void PlayOnWorker(int cueIndex, float gain, UiSoundStyle style)
    {
        bool queued = false;
        try
        {
            CachedSound? sound = _sounds[(int)style, cueIndex] ?? LoadCue(cueIndex, style);
            if (sound == null) return;

            lock (_engineLock)
            {
                if (_shutdown || !_deviceGate.CanTry(Environment.TickCount64)) return;
                if (!EnsureEngineLocked()) return;

                _mixer!.AddMixerInput(new VolumeSampleProvider(new CachedSoundSampleProvider(sound)) { Volume = gain });
                queued = true;
                ArmIdleCloseLocked();
            }
        }
        catch (Exception ex)
        {
            SafeLog("UI sound playback failed: " + ex.Message);
            global::FreeVideoStudio.App.RuntimeLog.Swallowed(ex);
        }
        finally
        {
            if (!queued)
            {
                if (Interlocked.Decrement(ref _activeVoices) < 0) Interlocked.Exchange(ref _activeVoices, 0);
            }
        }
    }

    private static CachedSound? LoadCue(int cueIndex, UiSoundStyle style)
    {
        string resource = ResourceName((UiCue)cueIndex, style);
        try
        {
            var asm = typeof(UiSoundEffect).Assembly;
            using Stream? stream = asm.GetManifestResourceStream(resource);
            if (stream == null)
            {
                SafeLog($"UI sound resource missing: {resource} (check the EmbeddedResource LogicalName in the csproj)");
                return null;
            }

            var sound = new CachedSound(stream);

            _throttleMs[cueIndex] = Math.Clamp(sound.Duration.TotalMilliseconds, MinThrottleMs, MaxThrottleMs);
            _sounds[(int)style, cueIndex] = sound;
            return sound;
        }
        catch (Exception ex)
        {
            SafeLog($"UI sound decode failed for {resource}: {ex.Message}");
            global::FreeVideoStudio.App.RuntimeLog.Swallowed(ex);
            return null;
        }
    }

    private static bool EnsureEngineLocked()
    {
        if (_output != null) return true;
        if (!_deviceGate.CanTry(Environment.TickCount64)) return false;

        try
        {
            if (WaveOut.DeviceCount <= 0)
            {
                if (_deviceGate.Failed(Environment.TickCount64)) SafeLog($"No audio output device present - UI sounds retry in {DeviceRetryGate.RetryMs / 1000} s.");
                return false;
            }

            _mixer = new MixingSampleProvider(MixFormat) { ReadFully = true };
            _mixer.MixerInputEnded += OnMixerInputEnded;

            _output = new WaveOut { BufferMilliseconds = 17, NumberOfBuffers = 3 };
            _output.Init(_mixer);
            _output.Play();
            _deviceGate.Succeeded();
            return true;
        }
        catch (Exception ex)
        {
            bool first = _deviceGate.Failed(Environment.TickCount64);
            TearDownLocked();
            if (first) SafeLog($"UI sound engine could not start - UI sounds retry in {DeviceRetryGate.RetryMs / 1000} s: " + ex.Message);
            global::FreeVideoStudio.App.RuntimeLog.Swallowed(ex);
            return false;
        }
    }

    private const int IdleCloseMs = 2000;
    private static Timer? _idleTimer;

    private static void ArmIdleCloseLocked()
    {
        _idleTimer ??= new Timer(static _ =>
        {
            lock (_engineLock)
            {
                if (_output == null) return;
                if (Volatile.Read(ref _activeVoices) > 0)
                {
                    ArmIdleCloseLocked();
                    return;
                }
                TearDownLocked();
            }
        }, null, Timeout.Infinite, Timeout.Infinite);
        _idleTimer.Change(IdleCloseMs, Timeout.Infinite);
    }

    private static void OnMixerInputEnded(object? sender, SampleProviderEventArgs e)
    {
        if (Interlocked.Decrement(ref _activeVoices) < 0) Interlocked.Exchange(ref _activeVoices, 0);
    }

    public static void Shutdown()
    {
        lock (_engineLock)
        {
            _shutdown = true;
            try { _idleTimer?.Dispose(); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
            _idleTimer = null;
            TearDownLocked();
        }
    }

    private static void TearDownLocked()
    {
        var output = _output;
        _output = null;
        if (output != null)
        {
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                using var blocking = FreeVideoStudio.Core.Infrastructure.BlockingCallTracker.Enter("click sound output dispose");
                try { output.Stop(); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
                try { output.Dispose(); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
            });
        }

        if (_mixer != null)
        {
            try { _mixer.MixerInputEnded -= OnMixerInputEnded; } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
            try { _mixer.RemoveAllMixerInputs(); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
        }

        _mixer = null;
        Interlocked.Exchange(ref _activeVoices, 0);
    }

    internal sealed class DeviceRetryGate
    {
        public const long RetryMs = 10_000;
        private long _blockedUntilMs;
        private int _failing;

        public bool CanTry(long nowMs) => nowMs >= Interlocked.Read(ref _blockedUntilMs);

        public bool Failed(long nowMs)
        {
            Interlocked.Exchange(ref _blockedUntilMs, nowMs + RetryMs);
            return Interlocked.Exchange(ref _failing, 1) == 0;
        }

        public void Succeeded()
        {
            Interlocked.Exchange(ref _blockedUntilMs, 0);
            Interlocked.Exchange(ref _failing, 0);
        }
    }

    private static void SafeLog(string message)
    {
        try { RuntimeLog.Info("UiSound", message); } catch (System.Exception ex) { RuntimeLog.Swallowed(ex); }
    }

    private sealed class CachedSound
    {
        public float[] AudioData { get; }
        public WaveFormat WaveFormat { get; }
        public TimeSpan Duration { get; }

        public CachedSound(Stream stream)
        {
            using var reader = new WaveFileReader(stream);
            ISampleProvider source = reader.ToSampleProvider();
            WaveFormat = source.WaveFormat;

            int bytesPerSample = Math.Max(1, reader.WaveFormat.BitsPerSample / 8);
            int estimate = (int)Math.Max(1024, reader.Length / bytesPerSample);
            var data = new float[estimate];
            int total = 0;

            while (true)
            {
                if (total == data.Length) Array.Resize(ref data, data.Length * 2);
                int read = source.Read(data.AsSpan(total, data.Length - total));
                if (read <= 0) break;
                total += read;
            }

            if (total != data.Length) Array.Resize(ref data, total);
            float level = (float)NormalizationGain(data, WaveFormat.SampleRate, WaveFormat.Channels);
            for (int k = 0; k < data.Length; k++) data[k] *= level;
            AudioData = data;

            int perSecond = Math.Max(1, WaveFormat.SampleRate * WaveFormat.Channels);
            Duration = TimeSpan.FromSeconds(total / (double)perSecond);
        }
    }

    private sealed class CachedSoundSampleProvider : ISampleProvider
    {
        private readonly CachedSound _sound;
        private int _position;

        public CachedSoundSampleProvider(CachedSound sound) => _sound = sound;

        public WaveFormat WaveFormat => _sound.WaveFormat;

        public int Read(Span<float> buffer)
        {
            int available = _sound.AudioData.Length - _position;
            int n = Math.Min(available, buffer.Length);
            if (n > 0)
            {
                _sound.AudioData.AsSpan(_position, n).CopyTo(buffer);
                _position += n;
            }
            return n < 0 ? 0 : n;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }
    }
}
