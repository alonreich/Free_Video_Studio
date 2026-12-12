using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.Testing;
using Xunit;
namespace FreeVideoStudio.App.Tests;
public sealed class VideoBrowserResilienceTests
{
    private sealed class ProbeImage : IAsyncDisposable
    {
        public int Releases { get; private set; }
        public ValueTask DisposeAsync()
        {
            Releases++;
            return ValueTask.CompletedTask;
        }
    }
    [AvaloniaFact]
    public async Task CloseReleasesCompletedAndInFlightGpuImportsExactlyOnce()
    {
        var host = new MpvVideoView { IsBrowserPreview = true };
        var ready = new ProbeImage();
        var late = new ProbeImage();
        host.BeginTextureImport(0, 1, 42).Complete(ready);
        var pending = host.BeginTextureImport(MpvVideoView.SwapChainSize - 1, 1, 43);
        var shutdown = host.ShutdownAsync();
        await Task.Delay(30);
        Assert.False(shutdown.IsCompleted);
        pending.Complete(late);
        Assert.True((await shutdown.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);
        Assert.True((await host.ShutdownAsync()).Succeeded);
        Assert.Equal(1, ready.Releases);
        Assert.Equal(1, late.Releases);
    }
    [Fact]
    public void FiftyThousandTiedClipsKeepDeterministicSelectionAndMergerOrder()
    {
        var clips = Enumerable.Range(0, 50000).Reverse().Select(index =>
            new VideoBrowserEntry($"clip {index:D6}.MP4", false, DateTime.UnixEpoch, long.MaxValue)).ToArray();
        VideoBrowserEntry[] mixed = [new("folder", true, DateTime.MaxValue, 0), .. clips];
        Assert.Equal([clips[^1].Path], VideoBrowser.Choose(mixed, VideoBrowserMode.Editor));
        Assert.Equal([clips[0].Path], VideoBrowser.Choose(mixed, VideoBrowserMode.Crop));
        Assert.Equal(clips.Select(clip => clip.Path), VideoBrowser.Choose(mixed, VideoBrowserMode.Merger));
    }
    [Fact]
    public void CancellingDuringValidationStopsBeforeReadingTheRemainingPaths()
    {
        using var cancellation = new CancellationTokenSource();
        IEnumerable<string> Paths()
        {
            yield return typeof(VideoBrowser).Assembly.Location;
            cancellation.Cancel();
            yield return "cancelled.mp4";
            throw new InvalidOperationException("Read past cancellation.");
        }
        Assert.Throws<OperationCanceledException>(() => VideoBrowser.Existing(Paths(), cancellation.Token));
    }
    [Fact]
    public void RepeatedLargeScansReleaseEntriesAndCreateNoSidecars()
    {
        string folder = Directory.CreateDirectory(Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "BrowserStress", Guid.NewGuid().ToString("N"))).FullName;
        for (int index = 0; index < 1200; index++)
            File.WriteAllText(Path.Combine(folder, $"recording's [片段] {index:D4}.MoV"), "");
        File.WriteAllText(Path.Combine(folder, "clip.mp4.exe"), "");
        Directory.CreateDirectory(Path.Combine(folder, "folder.mp4"));
        var observed = Enumerable.Range(0, 16).Select(_ => Scan(folder)).ToArray();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(observed, weak => Assert.False(weak.IsAlive));
        Assert.Equal(1201, Directory.EnumerateFiles(folder).Count());
        Assert.Single(Directory.EnumerateDirectories(folder));
        Assert.Throws<DirectoryNotFoundException>(() => VideoBrowser.Read(Path.Combine(folder, "missing"), VideoBrowserMode.Editor, CancellationToken.None));
        using var file = File.Open(Directory.EnumerateFiles(folder, "*.MoV").First(), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Scan(string folder)
    {
        var entries = VideoBrowser.Read(folder, VideoBrowserMode.Editor, CancellationToken.None, out int skipped);
        Assert.Equal(0, skipped);
        Assert.Equal(1201, entries.Length);
        Assert.Equal(1200, VideoBrowser.Choose(entries, VideoBrowserMode.Merger).Length);
        Assert.Single(entries, item => item.Folder);
        return new WeakReference(entries.First(entry => !entry.Folder));
    }
}
