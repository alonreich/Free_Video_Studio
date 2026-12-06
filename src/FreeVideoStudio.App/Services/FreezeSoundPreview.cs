using System;
using FreeVideoStudio.Core.Media;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FreeVideoStudio.App.Services;

public sealed class FreezeSoundPreview : IDisposable
{
    private const int SampleRate = 48000;
    private readonly object _gate = new();
    private readonly object _cacheGate = new();
    private WaveOut? _output;
    private VolumeSampleProvider? _volumeProvider;
    private float _volume;
    private int _generation;
    private byte[]? _cached;
    private double _cachedDuration = -1;
    private FreezeSound? _cachedSound;
    private double _cachedGainDb = double.NaN;
    private double _cachedTailRoom = double.NaN;
    private double _cachedStartAt = double.NaN;

    internal Func<int>? DeviceCountOverride { get; set; }

    internal System.Threading.Tasks.Task? LastStart { get; private set; }

    internal bool HasOutput { get { lock (_gate) return _output != null; } }

    public static double LevelDbFor(string? videoPath, FreezeSound sound) =>
        FreezeSoundEffect.GainDbFor(VideoLoudnessCache.TryGet(videoPath), sound);

    public static double OutputVolume(double gameBalance) =>
        MpvIpcClient.MasterLinearGain * Math.Max(0, double.IsFinite(gameBalance) ? gameBalance : 0);

    public void PlayHold(double holdSec, string? videoPath, double gameBalance, double? tailRoomSec = null, double startAtSec = 0)
    {
        var sound = FreezeSoundEffect.Selected;
        Play(holdSec, OutputVolume(gameBalance), sound, LevelDbFor(videoPath, sound), tailRoomSec, startAtSec);
    }

    public void SetGameBalance(double gameBalance)
    {
        float v = (float)Math.Clamp(OutputVolume(gameBalance), 0, 1);
        lock (_gate)
        {
            _volume = v;
            if (_volumeProvider != null) _volumeProvider.Volume = v;
        }
    }

    public void Play(double durationSec, double volume01, FreezeSound sound, double gainDb, double? tailRoomSec = null, double startAtSec = 0)
    {
        Stop();
        if (durationSec <= 0.01 || volume01 <= 0) return;
        int generation;
        lock (_gate)
        {
            _volume = (float)Math.Clamp(volume01, 0, 1);
            generation = _generation;
        }
        LastStart = System.Threading.Tasks.Task.Run(() => StartOnWorker(generation, durationSec, sound, gainDb, tailRoomSec, startAtSec));
    }

    private void StartOnWorker(int generation, double durationSec, FreezeSound sound, double gainDb, double? tailRoomSec, double startAtSec)
    {
        WaveOut? output = null;
        try
        {
            if ((DeviceCountOverride?.Invoke() ?? WaveOut.DeviceCount) <= 0) return;
            byte[]? data = Samples(durationSec, sound, gainDb, tailRoomSec, startAtSec);
            if (data == null || !IsCurrent(generation)) return;
            var mono = new RawSourceWaveStream(data, 0, data.Length, WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 1)).ToSampleProvider();
            var volume = new VolumeSampleProvider(mono);
            var stereo = new MonoToStereoSampleProvider(volume);
            using var blocking = FreeVideoStudio.Core.Infrastructure.BlockingCallTracker.Enter("freeze sound start");
            output = new WaveOut { BufferMilliseconds = 40, NumberOfBuffers = 3 };
            output.Init(stereo);
            lock (_gate)
            {
                if (generation != _generation) return;
                volume.Volume = _volume;
                _volumeProvider = volume;
                _output = output;
            }
            var started = output;
            output = null;
            started.Play();
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
        }
        finally
        {
            if (output != null) Release(output);
        }
    }

    private bool IsCurrent(int generation)
    {
        lock (_gate) return generation == _generation;
    }

    private byte[]? Samples(double durationSec, FreezeSound sound, double gainDb, double? tailRoomSec, double startAtSec)
    {
        double tailRoom = tailRoomSec ?? double.PositiveInfinity;
        lock (_cacheGate)
        {
            if (_cached == null || _cachedSound != sound || _cachedGainDb != gainDb || Math.Abs(_cachedDuration - durationSec) > 0.0005
                || !_cachedTailRoom.Equals(tailRoom) || !_cachedStartAt.Equals(startAtSec))
            {
                float[] samples = FreezeSoundEffect.PreviewSlice(durationSec, sound, gainDb, tailRoomSec, startAtSec);
                if (samples.Length == 0) return null;
                _cached = new byte[samples.Length * sizeof(float)];
                Buffer.BlockCopy(samples, 0, _cached, 0, _cached.Length);
                _cachedDuration = durationSec;
                _cachedSound = sound;
                _cachedGainDb = gainDb;
                _cachedTailRoom = tailRoom;
                _cachedStartAt = startAtSec;
            }
            return _cached;
        }
    }

    public void Stop()
    {
        WaveOut? o;
        lock (_gate)
        {
            _generation++;
            o = _output;
            _output = null;
            _volumeProvider = null;
        }
        if (o == null) return;
        _ = System.Threading.Tasks.Task.Run(() => Release(o));
    }

    private static void Release(WaveOut o)
    {
        using var blocking = FreeVideoStudio.Core.Infrastructure.BlockingCallTracker.Enter("freeze sound stop");
        try { o.Stop(); } catch (Exception ex) { RuntimeLog.Swallowed(ex); }
        try { o.Dispose(); } catch (Exception ex) { RuntimeLog.Swallowed(ex); }
    }

    public void Dispose() => Stop();
}
