using System;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Threading;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Infrastructure;

internal static unsafe partial class WindowsAudioSessionSync
{
    public const int PollMs = 300;
    public const int DeviceCheckMs = 3000;

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IAudioSessionManager = new("BFA971F1-4D5E-40BB-935E-967039BFBEE4");
    private static readonly Guid IID_IAudioSessionControl2 = new("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D");
    private static readonly Guid OurContext = new("6F1C2A3E-5B7D-4C21-9E0A-FVS000000001".Replace("FVS", "0A0"));

    private const uint CLSCTX_ALL = 0x17;
    private const uint COINIT_MULTITHREADED = 0x0;

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(IntPtr reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, in Guid riid, out IntPtr ppv);

    private static Thread? _thread;
    private static volatile int _desiredLevel = -1;
    private static volatile int _desiredMuted = -1;
    private static int _suppressPosition = -1;
    private static volatile bool _stop;
    private static volatile int _voiceCaptureActive;

    public static bool IsVoiceCaptureActive
    {
        get => _voiceCaptureActive != 0;
        set { _voiceCaptureActive = value ? 1 : 0; Wake.Set(); }
    }

    public const string DuckingTag = "AUDIODUCK_01";

    private static readonly AutoResetEvent Wake = new(false);
    private static IntPtr _sessionControl;
    private static int _duckingOptOut = -1;

    internal static bool WantsDuckingOptOut(bool voiceCaptureActive) => voiceCaptureActive;

    public static void Start()
    {
        if (!OperatingSystem.IsWindows() || _thread != null) return;
        MpvIpcClient.GlobalMasterVolumeChanged += OnAppMasterChanged;
        _desiredLevel = MpvIpcClient.GlobalMasterVolume;
        _desiredMuted = MpvIpcClient.GlobalMuted ? 1 : 0;
        _thread = new Thread(Run) { IsBackground = true, Name = "FVS Windows audio session sync" };
        _thread.Start();
    }

    public static void Stop() => _stop = true;

    private static void OnAppMasterChanged(int level)
    {
        if (Interlocked.Exchange(ref _suppressPosition, -1) == level) return;
        _desiredLevel = level;
        _desiredMuted = MpvIpcClient.GlobalMuted ? 1 : 0;
    }

    private static void Run()
    {
        try { CoInitializeEx(IntPtr.Zero, COINIT_MULTITHREADED); }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); Fallback("COM could not be initialised"); return; }

        var mirror = new SessionVolumeMirror();
        IntPtr volume = IntPtr.Zero;
        string? deviceId = null;
        long checkedAt = 0;
        int failures = 0;

        while (!_stop)
        {
            try
            {
                if (volume == IntPtr.Zero || Environment.TickCount64 - checkedAt > DeviceCheckMs)
                {
                    checkedAt = Environment.TickCount64;
                    string? now = DefaultDeviceId();
                    if (volume == IntPtr.Zero || !string.Equals(now, deviceId, StringComparison.Ordinal))
                    {
                        DropSession(ref volume);
                        volume = AcquireSimpleVolume();
                        deviceId = volume == IntPtr.Zero ? null : now;
                        if (volume != IntPtr.Zero && !Heal(volume, mirror)) DropSession(ref volume);
                    }
                }

                if (volume == IntPtr.Zero)
                {
                    MarkSystemApplied(false);
                    if (++failures == 10) Fallback("no default audio device / session volume");
                }
                else if (Sync(volume, mirror))
                {
                    failures = 0;
                    MarkSystemApplied(true);
                }
                else
                {
                    DropSession(ref volume);
                    MarkSystemApplied(false);
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.SwallowedThrottled(ex);
                DropSession(ref volume);
                MarkSystemApplied(false);
            }

            Wake.WaitOne(PollMs);
        }
        DropSession(ref volume);
    }

    private static bool Heal(IntPtr volume, SessionVolumeMirror mirror)
    {
        if (!TryRead(volume, out float level, out bool muted)) return false;
        Interlocked.Exchange(ref _desiredLevel, -1);
        Interlocked.Exchange(ref _desiredMuted, -1);
        int position = MpvIpcClient.GlobalMasterVolume;
        bool appMuted = MpvIpcClient.GlobalMuted;
        var push = mirror.Acquired(level, muted, position, appMuted);
        if (!Push(volume, push)) return false;
        if (push.Any)
            RuntimeLog.Info("Audio", $"VOLSYNC_01: Windows session set to the app volume {position}%{(appMuted ? " (muted)" : "")} (was {SessionVolumeMirror.PositionFor(level)}%{(muted ? " muted" : "")}).");
        return true;
    }

    private static bool Sync(IntPtr volume, SessionVolumeMirror mirror)
    {
        int want = Interlocked.Exchange(ref _desiredLevel, -1);
        int wantMute = Interlocked.Exchange(ref _desiredMuted, -1);
        if (!Push(volume, mirror.AppWants(want, wantMute))) return false;
        if (!TryRead(volume, out float level, out bool muted)) return false;
        bool capture = IsVoiceCaptureActive;
        ApplyDuckingPreference(WantsDuckingOptOut(capture));
        var change = mirror.Read(level, muted, capture);
        if (change.RestoreLevel is float restore && !Push(volume, new SessionPush(restore, null))) return false;
        int? position = change.AppPosition;
        bool? appMuted = change.AppMuted;
        if (position.HasValue || appMuted.HasValue)
            Dispatcher.UIThread.Post(() =>
            {
                if (position is int p && p != MpvIpcClient.GlobalMasterVolume)
                {
                    Interlocked.Exchange(ref _suppressPosition, p);
                    MpvIpcClient.SetGlobalMasterVolume(p);
                }
                if (appMuted is bool m) MpvIpcClient.SetGlobalMuted(m);
            });
        return true;
    }

    private static bool TryRead(IntPtr volume, out float level, out bool muted)
    {
        var vtbl = *(void***)volume;
        var getMaster = (delegate* unmanaged[Stdcall]<IntPtr, float*, int>)vtbl[4];
        var getMute = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)vtbl[6];
        float cur = 0f;
        int mute = 0;
        bool ok = getMaster(volume, &cur) >= 0 && getMute(volume, &mute) >= 0;
        level = ok ? cur : 0f;
        muted = ok && mute != 0;
        return ok;
    }

    private static bool Push(IntPtr volume, SessionPush push)
    {
        if (!push.Any) return true;
        var vtbl = *(void***)volume;
        var setMaster = (delegate* unmanaged[Stdcall]<IntPtr, float, Guid*, int>)vtbl[3];
        var setMute = (delegate* unmanaged[Stdcall]<IntPtr, int, Guid*, int>)vtbl[5];
        Guid ctx = OurContext;
        if (push.Level is float level && setMaster(volume, Math.Clamp(level, 0f, 1f), &ctx) < 0) return false;
        if (push.Muted is bool muted && setMute(volume, muted ? 1 : 0, &ctx) < 0) return false;
        return true;
    }

    private static string? DefaultDeviceId()
    {
        IntPtr enumerator = IntPtr.Zero, device = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(CLSID_MMDeviceEnumerator, IntPtr.Zero, CLSCTX_ALL, IID_IMMDeviceEnumerator, out enumerator) < 0
                || enumerator == IntPtr.Zero) return null;
            var getDefault = (delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)(*(void***)enumerator)[4];
            IntPtr dev;
            if (getDefault(enumerator, 0, 1, &dev) < 0 || dev == IntPtr.Zero) return null;
            device = dev;
            var getId = (delegate* unmanaged[Stdcall]<IntPtr, char**, int>)(*(void***)device)[5];
            char* id;
            if (getId(device, &id) < 0 || id == null) return null;
            try { return new string(id); }
            finally { Marshal.FreeCoTaskMem((IntPtr)id); }
        }
        finally
        {
            Release(ref device);
            Release(ref enumerator);
        }
    }

    private static bool _systemApplied;

    private static void MarkSystemApplied(bool value)
    {
        if (_systemApplied == value) return;
        _systemApplied = value;
        Dispatcher.UIThread.Post(() => MpvIpcClient.SetMasterAppliedBySystem(value));
        RuntimeLog.Info("Audio", value
            ? "VOLSYNC_01: the master volume is carried by this app's Windows audio session (Volume Mixer in sync)."
            : "VOLSYNC_01: decoupled volume mode active; players apply the master volume directly.");
    }

    private static void Fallback(string why)
    {
        RuntimeLog.Info("Audio", $"VOLSYNC_01 fallback: {why}.");
        MarkSystemApplied(false);
    }

    private static IntPtr SessionControl(IntPtr manager)
    {
        if (manager == IntPtr.Zero) return IntPtr.Zero;
        IntPtr control = IntPtr.Zero, control2 = IntPtr.Zero;
        try
        {
            var getControl = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr*, int>)(*(void***)manager)[3];
            if (getControl(manager, null, 0, &control) < 0 || control == IntPtr.Zero) return IntPtr.Zero;

            var queryInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)control)[0];
            Guid iid = IID_IAudioSessionControl2;
            if (queryInterface(control, &iid, &control2) < 0 || control2 == IntPtr.Zero) return IntPtr.Zero;
            IntPtr result = control2;
            control2 = IntPtr.Zero;
            return result;
        }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); return IntPtr.Zero; }
        finally
        {
            Release(ref control2);
            Release(ref control);
        }
    }

    private static void ApplyDuckingPreference(bool optOut)
    {
        int want = optOut ? 1 : 0;
        if (_sessionControl == IntPtr.Zero || _duckingOptOut == want) return;
        try
        {
            var setDucking = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)(*(void***)_sessionControl)[16];
            if (setDucking(_sessionControl, want) < 0) return;
            _duckingOptOut = want;
            RuntimeLog.Info("Audio", optOut
                ? $"{DuckingTag}: voice recording open - Windows call ducking will not lower the preview."
                : $"{DuckingTag}: Windows may lower the app during calls, like any other video player.");
        }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); }
    }

    private static void DropSession(ref IntPtr volume)
    {
        Release(ref volume);
        Release(ref _sessionControl);
        _duckingOptOut = -1;
    }

    private static IntPtr AcquireSimpleVolume()
    {
        IntPtr enumerator = IntPtr.Zero, device = IntPtr.Zero, manager = IntPtr.Zero, simple = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(CLSID_MMDeviceEnumerator, IntPtr.Zero, CLSCTX_ALL, IID_IMMDeviceEnumerator, out enumerator) < 0
                || enumerator == IntPtr.Zero) return IntPtr.Zero;

            var getDefault = (delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)(*(void***)enumerator)[4];
            IntPtr dev;
            if (getDefault(enumerator, 0, 1, &dev) < 0 || dev == IntPtr.Zero) return IntPtr.Zero;
            device = dev;

            var activate = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)(*(void***)device)[3];
            Guid iid = IID_IAudioSessionManager;
            IntPtr mgr;
            if (activate(device, &iid, CLSCTX_ALL, IntPtr.Zero, &mgr) < 0 || mgr == IntPtr.Zero) return IntPtr.Zero;
            manager = mgr;

            Release(ref _sessionControl);
            _sessionControl = SessionControl(manager);
            _duckingOptOut = -1;

            var getSimple = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr*, int>)(*(void***)manager)[4];
            IntPtr sv;
            if (getSimple(manager, null, 0, &sv) < 0 || sv == IntPtr.Zero) return IntPtr.Zero;
            simple = sv;
            IntPtr result = simple;
            simple = IntPtr.Zero;
            return result;
        }
        finally
        {
            Release(ref simple);
            Release(ref manager);
            Release(ref device);
            Release(ref enumerator);
        }
    }

    private static void Release(ref IntPtr unknown)
    {
        if (unknown == IntPtr.Zero) return;
        try
        {
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(void***)unknown)[2];
            release(unknown);
        }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); }
        unknown = IntPtr.Zero;
    }
}
