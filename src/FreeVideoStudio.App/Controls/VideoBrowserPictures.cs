using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;
using SkiaSharp;
namespace FreeVideoStudio.App.Controls;
internal static class VideoBrowserPictures
{
    internal const long MaxBytes = 500_000_000;
    internal const int MaxFiles = 12000;
    private const int Width = 480;
    private static readonly Lazy<LaneDiskStore> Store = new(() =>
    {
        var store = new LaneDiskStore(ApplicationPaths.CreateDefault().VideoBrowserCacheDirectory, MaxFiles, MaxBytes);
        store.RequestPrune();
        return store;
    });
    private static readonly object Gate = new();
    private static VideoBrowserEntry[] _folder = [];
    private static int _next;
    private static int _pauses;
    private static Task _worker = Task.CompletedTask;
    private static CancellationTokenSource? _running;
    private static Request? _priority;
    private sealed record Request(VideoBrowserEntry Entry, TaskCompletionSource<byte[]?> Completion);
    private static volatile int _start = (int)PreviewStartPoints.Default;
    internal static PreviewStartPoint StartPoint
    {
        get => (PreviewStartPoint)_start;
        set => _start = (int)PreviewStartPoints.Normalize(value);
    }
    internal static string Key(VideoBrowserEntry entry) => $"v2|{StartPoint}|{entry.Path}|{entry.Size}|{entry.Modified.Ticks}|{entry.Created.Ticks}";
    internal static string[] Seeks(double duration, PreviewStartPoint start)
    {
        if (!(duration > 0) || double.IsInfinity(duration)) return ["1", "0", "3"];
        double at = duration * PreviewStartPoints.Fraction(start);
        double[] points = [at, Math.Min(at + 2, Math.Max(0, duration - 0.5)), Math.Max(0, at - 2), 1, 0];
        return points.Select(value => value.ToString("0.###", CultureInfo.InvariantCulture)).Distinct().ToArray();
    }
    internal static bool NeedsDownload(FileAttributes attributes) => ((int)attributes & (0x1000 | 0x40000 | 0x400000)) != 0;
    internal static void Prepare(VideoBrowserEntry[] entries)
    {
        lock (Gate)
        {
            _running?.Cancel();
            _priority?.Completion.TrySetResult(null);
            _priority = null;
            _folder = entries;
            _next = 0;
            Start();
        }
    }
    internal static Task WhenStoppedAsync() { lock (Gate) return _worker; }
    internal static IDisposable Pause()
    {
        lock (Gate)
        {
            _pauses++;
            _running?.Cancel();
            return new Suspension();
        }
    }
    private sealed class Suspension : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            lock (Gate)
            {
                if (_disposed) return;
                _disposed = true;
                _pauses--;
                Start();
            }
        }
    }
    private static void Start()
    {
        if (_running != null || _pauses != 0 || (_priority == null && _next >= _folder.Length)) return;
        _running = new CancellationTokenSource();
        _worker = Task.Run(WorkAsync);
    }
    internal static async Task<byte[]?> GetAsync(VideoBrowserEntry entry, CancellationToken token)
    {
        var cached = await Task.Run(() => Read(entry), token).ConfigureAwait(false);
        if (cached != null) return cached;
        var request = new Request(entry, new(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (Gate)
        {
            token.ThrowIfCancellationRequested();
            _priority?.Completion.TrySetResult(null);
            _priority = request;
            Start();
        }
        using var registration = token.Register(() => request.Completion.TrySetCanceled(token));
        return await request.Completion.Task.ConfigureAwait(false);
    }
    private static async Task WorkAsync()
    {
        CancellationToken token;
        lock (Gate) token = _running!.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                Request? request;
                VideoBrowserEntry entry;
                lock (Gate)
                {
                    if (token.IsCancellationRequested) return;
                    request = _priority;
                    _priority = null;
                    if (request != null) entry = request.Entry;
                    else if (_next < _folder.Length) entry = _folder[_next];
                    else return;
                }
                byte[]? bytes = null;
                try
                {
                    if (!entry.Folder && request?.Completion.Task.IsCompleted != true)
                    {
                        if (request != null) bytes = Read(entry);
                        if (bytes == null && (request != null || (!HasPicture(entry) && !NeedsDownload(File.GetAttributes(entry.Path)))))
                        {
                            bytes = await DecodeAsync(entry, token).ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                            if (bytes != null) Store.Value.Write(Key(entry), ".jpg", bytes);
                            if (request == null) await Task.Delay(60, token).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex) { RuntimeLog.SwallowedThrottled(ex); }
                finally { request?.Completion.TrySetResult(bytes); }
                lock (Gate)
                {
                    if (request == null && !token.IsCancellationRequested) _next++;
                }
            }
        }
        finally
        {
            lock (Gate)
            {
                _running!.Dispose();
                _running = null;
                if (_next >= _folder.Length) { _folder = []; _next = 0; }
                Start();
            }
        }
    }
    private static bool HasPicture(VideoBrowserEntry entry)
    {
        var file = new FileInfo(Store.Value.PathFor(Key(entry), ".jpg"));
        return file.Exists && file.Length is > 0 and <= 4_000_000;
    }
    private static byte[]? Read(VideoBrowserEntry entry)
    {
        if (!HasPicture(entry)) return null;
        var bytes = Store.Value.TryRead(Key(entry), ".jpg");
        return bytes is [255, 216, .., 255, 217] ? bytes : null;
    }
    private static async Task<byte[]?> DecodeAsync(VideoBrowserEntry entry, CancellationToken token)
    {
        string ffmpeg = BinaryPathResolver.Resolve("ffmpeg.exe", "backend", "binaries");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var start = StartPoint;
        double duration = 0;
        try { duration = await new MediaProber(BinaryPathResolver.Resolve("ffprobe.exe", "backend", "binaries"), entry.Path).GetDurationAsync(deadline.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { RuntimeLog.SwallowedThrottled(ex); }
        foreach (string seek in Seeks(duration, start))
        {
            using var frame = await VideoFrameGrabber.GrabAsync<SKBitmap>(ffmpeg, entry.Path,
                VideoFrameRequest.AtFfmpegSeek(seek, Width, evenHeight: true), TimeSpan.FromSeconds(6),
                CopyFrame, async (budget, ct) =>
                {
                    var png = await MemeThumbnailCache.RunFrameAsync(ffmpeg, entry.Path, seek, ct, budget, Width).ConfigureAwait(false);
                    return png == null ? null : SKBitmap.Decode(png);
                }, deadline.Token).ConfigureAwait(false);
            if (frame == null || IsBlack(frame)) continue;
            using var jpeg = frame.Encode(SKEncodedImageFormat.Jpeg, 76);
            return jpeg?.ToArray();
        }
        return null;
    }
    private static SKBitmap CopyFrame(DecodedVideoFrame frame)
    {
        var result = new SKBitmap(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        for (int y = 0; y < frame.Height; y++)
            Marshal.Copy(frame.Pixels, y * frame.Stride, result.GetPixels() + y * result.RowBytes, frame.Width * 4);
        return result;
    }
    internal static bool IsBlack(SKBitmap frame)
    {
        int lit = 0;
        for (int y = 1; y < 20; y++)
            for (int x = 1; x < 20; x++)
            {
                var pixel = frame.GetPixel(x * frame.Width / 20, y * frame.Height / 20);
                if (Math.Max(pixel.Red, Math.Max(pixel.Blue, pixel.Green)) > 32 && ++lit >= 10) return false;
            }
        return true;
    }
}
