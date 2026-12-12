using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
namespace FreeVideoStudio.App.Controls;
internal enum VideoBrowserMode { Editor, Merger, Crop }
internal sealed record VideoBrowserEntry(string Path, bool Folder, DateTime Modified, long Size, DateTime Created = default)
{
    public string Name => System.IO.Path.GetFileName(Path);
}
internal static class VideoBrowser
{
    private static readonly string[] EditorPatterns = ["*.mp4", "*.mkv", "*.avi", "*.mov"];
    private static readonly string[] CropPatterns = [.. EditorPatterns, "*.webm", "*.m4v"];
    internal static IReadOnlyList<string> Patterns(VideoBrowserMode mode) => mode == VideoBrowserMode.Crop ? CropPatterns : EditorPatterns;
    internal static bool Supports(string path, VideoBrowserMode mode) =>
        Patterns(mode).Any(pattern => path.AsSpan().EndsWith(pattern.AsSpan(1), StringComparison.OrdinalIgnoreCase));
    internal static VideoBrowserEntry[] Read(string folder, VideoBrowserMode mode, CancellationToken token) => Read(folder, mode, token, out _);
    internal static VideoBrowserEntry[] Read(string folder, VideoBrowserMode mode, CancellationToken token, out int skipped)
    {
        List<VideoBrowserEntry> entries = [];
        skipped = 0;
        foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (item is DirectoryInfo) entries.Add(new(item.FullName, true, item.LastWriteTimeUtc, 0, item.CreationTimeUtc));
                else if (item is FileInfo file && Supports(file.Name, mode))
                    entries.Add(new(file.FullName, false, file.LastWriteTimeUtc, file.Length, file.CreationTimeUtc));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (skipped++ == 0) RuntimeLog.Swallowed(ex);
            }
        }
        if (skipped > 1) RuntimeLog.Info("VIDEO_BROWSER", $"Skipped {skipped} unreadable item(s) in {Path.GetFileName(folder)}.");
        return entries.ToArray();
    }
    internal static string SkippedNotice(int skipped) =>
        skipped <= 0 ? "" : skipped == 1 ? "1 item in this folder could not be read." : $"{skipped} items in this folder could not be read.";
    internal static string[] Existing(IEnumerable<string> paths, CancellationToken token)
    {
        List<string> found = [];
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(path)) found.Add(path);
        }
        return found.ToArray();
    }
    internal static string[] Choose(IEnumerable<VideoBrowserEntry> selection, VideoBrowserMode mode)
    {
        var videos = selection.Where(item => !item.Folder);
        return (mode switch
        {
            VideoBrowserMode.Editor => videos.OrderByDescending(item => item.Modified).ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).Take(1),
            VideoBrowserMode.Crop => videos.Take(1),
            _ => videos
        }).Select(item => item.Path).ToArray();
    }
}
