using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

internal interface IStillFrameExtractor
{
    Task ExtractAsync(string videoPath, double timeSec, string outputPath, CancellationToken cancellationToken);
}

internal sealed class FfmpegStillFrameExtractor : IStillFrameExtractor
{
    public static readonly FfmpegStillFrameExtractor Instance = new();

    public Task ExtractAsync(string videoPath, double timeSec, string outputPath, CancellationToken cancellationToken)
        => GeminiTrackingService.ExtractStillAsync(videoPath, timeSec, outputPath, cancellationToken);
}

internal sealed record PickerFrame(Bitmap Bitmap, string Path);

internal sealed class AiPickerFrameSource
{
    private readonly IStillFrameExtractor _extractor;
    private readonly Func<string> _fallbackDirectory;
    private readonly Func<string, Bitmap?> _decode;
    private readonly List<string> _ownedPaths = new();

    public AiPickerFrameSource(IStillFrameExtractor? extractor = null, Func<string>? fallbackDirectory = null, Func<string, Bitmap?>? decode = null)
    {
        _extractor = extractor ?? FfmpegStillFrameExtractor.Instance;
        _fallbackDirectory = fallbackDirectory ?? (() => ApplicationPaths.CreateDefault().TempDirectory);
        _decode = decode ?? Decode;
    }

    public IReadOnlyList<string> OwnedPaths => _ownedPaths;

    public async Task<PickerFrame?> FetchAsync(string videoPath, double timeSec, string? replacePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);
        if (!double.IsFinite(timeSec) || timeSec < 0) throw new ArgumentOutOfRangeException(nameof(timeSec), timeSec, "The picture time must be a finite, non-negative number of seconds.");

        string directory = !string.IsNullOrEmpty(replacePath) && Path.GetDirectoryName(replacePath) is { Length: > 0 } d ? d : _fallbackDirectory();
        string candidate = Path.Combine(directory, $"cand_next_{Guid.NewGuid():N}.jpg");
        try
        {
            Directory.CreateDirectory(directory);
            await _extractor.ExtractAsync(videoPath, timeSec, candidate, cancellationToken).ConfigureAwait(true);
            Bitmap? bitmap = await Task.Run(() => _decode(candidate), cancellationToken).ConfigureAwait(true);
            if (cancellationToken.IsCancellationRequested)
            {
                bitmap?.Dispose();
                DeleteQuietly(candidate);
                return null;
            }
            if (bitmap == null)
            {
                DeleteQuietly(candidate);
                return null;
            }
            if (!string.IsNullOrEmpty(replacePath))
            {
                await Task.Run(() => File.Copy(candidate, replacePath, overwrite: true), CancellationToken.None).ConfigureAwait(true);
                DeleteQuietly(candidate);
                return new PickerFrame(bitmap, replacePath);
            }
            _ownedPaths.Add(candidate);
            return new PickerFrame(bitmap, candidate);
        }
        catch
        {
            DeleteQuietly(candidate);
            throw;
        }
    }

    public void DeleteOwned()
    {
        foreach (string path in _ownedPaths) DeleteQuietly(path);
        _ownedPaths.Clear();
    }

    internal static Bitmap? Decode(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            return new Bitmap(stream);
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            return null;
        }
    }

    internal static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
        }
    }
}
