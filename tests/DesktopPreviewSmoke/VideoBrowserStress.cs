using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using FreeVideoStudio.App;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.Core.Infrastructure;
namespace FreeVideoStudio.DesktopPreviewSmoke;
internal static class VideoBrowserStress
{
    private const long MiB = 1024 * 1024;
    private sealed record Usage(long Managed, long Private, int Handles, long Disk);
    internal static async Task RunAsync(IClassicDesktopStyleApplicationLifetime desktop, Window owner, string folder)
    {
        using var process = Process.GetCurrentProcess();
        await CycleAsync(desktop, owner, folder, true, process);
        await Task.Delay(900);
        var before = Measure(process);
        var previous = before;
        int batches = desktop.Args?.Contains("--soak") == true ? 6 : 2;
        for (int i = 0; i < batches; i++)
            previous = await BatchAsync(desktop, owner, folder, process, previous);
        Console.WriteLine($"Across {batches} batches: handles {previous.Handles - before.Handles}, private {(previous.Private - before.Private) / MiB} MiB.");
        CheckGrowth(before, previous);
    }
    private static void CheckGrowth(Usage before, Usage after)
    {
        if (after.Managed - before.Managed > 16 * MiB || after.Private - before.Private > 128 * MiB ||
            after.Handles - before.Handles > 64 || after.Disk - before.Disk > 4096)
            throw new InvalidOperationException("Video browser exceeded its resource growth budget.");
    }
    private static async Task<Usage> BatchAsync(IClassicDesktopStyleApplicationLifetime desktop, Window owner, string folder, Process process, Usage before)
    {
        var references = new List<WeakReference>();
        for (int index = 0; index < 12; index++)
            references.Add(await CycleAsync(desktop, owner, folder, index % 2 == 0));
        await Task.Delay(1200);
        var after = Measure(process);
        int retained = references.Count(item => item.IsAlive);
        var clock = Stopwatch.StartNew();
        var cpuStart = process.TotalProcessorTime;
        await Task.Delay(2000);
        double cpu = (process.TotalProcessorTime - cpuStart).TotalMilliseconds / clock.Elapsed.TotalMilliseconds;
        long managed = after.Managed - before.Managed;
        long native = after.Private - before.Private;
        int handles = after.Handles - before.Handles;
        long disk = after.Disk - before.Disk;
        Console.WriteLine($"Browser stress: 12 dialogs, 1200 selections, {retained} windows live, managed delta {managed / MiB} MiB, private delta {native / MiB} MiB, handle delta {handles}, idle CPU {cpu:P1} of one core, preferences and cache delta {disk} bytes.");
        CheckGrowth(before, after);
        if (retained > 1 || cpu > 0.20)
            throw new InvalidOperationException("Video browser exceeded its post-close resource budget.");
        if (Directory.EnumerateFileSystemEntries(folder).Count() != 2)
            throw new InvalidOperationException("Preview left files beside the source clips.");
        return after;
    }
    private static Usage Measure(Process process)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        process.Refresh();
        string settings = ApplicationPaths.CreateDefault().UiStateDirectory;
        long bytes = Directory.EnumerateFiles(settings, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);
        string cache = ApplicationPaths.CreateDefault().VideoBrowserCacheDirectory;
        var pictures = Directory.GetFiles(cache, "*.jpg");
        long pictureBytes = pictures.Sum(file => new FileInfo(file).Length);
        if (pictures.Length < 2 || pictures.Length > VideoBrowserPictures.MaxFiles || pictureBytes > VideoBrowserPictures.MaxBytes)
            throw new InvalidOperationException("Browser picture cache missing or over budget.");
        bytes += pictureBytes;
        return new Usage(GC.GetTotalMemory(false), process.PrivateMemorySize64, process.HandleCount, bytes);
    }
    private static async Task<WeakReference> CycleAsync(IClassicDesktopStyleApplicationLifetime desktop, Window owner, string folder, bool play, Process? measurePlayback = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pick = VideoBrowserWindow.PickAsync(owner, VideoBrowserMode.Editor, "UploadVideoDirectory", () => folder, null);
        while (!desktop.Windows.OfType<VideoBrowserWindow>().Any()) await Task.Delay(20, timeout.Token);
        var dialog = desktop.Windows.OfType<VideoBrowserWindow>().Single();
        var list = dialog.GetVisualDescendants().OfType<ListBox>().Single();
        while (list.Items.Count != 2) await Task.Delay(20, timeout.Token);
        var search = dialog.GetVisualDescendants().OfType<TextBox>().Single(box => box.Watermark == "Search this folder");
        search.Text = "no matching video";
        while (list.Items.Count != 0) await Task.Delay(20, timeout.Token);
        search.Text = "";
        while (list.Items.Count != 2) await Task.Delay(20, timeout.Token);
        var view = dialog.GetVisualDescendants().OfType<MpvVideoView>().Single();
        for (int index = 0; index < 100; index++) list.SelectedIndex = index % 2;
        if (play)
        {
            while (view.IpcClient is not { CurrentTime: > 0.1 }) await Task.Delay(20, timeout.Token);
            if (measurePlayback != null)
            {
                if (FreeVideoStudio.Core.Media.VideoRenderMode.Current.UseHardwareAcceleration &&
                    typeof(MpvVideoView).GetField("_swMode", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(view) is not false)
                    throw new InvalidOperationException("Expected hardware preview, observed a software fallback.");
                double start = view.IpcClient.CurrentTime;
                var cpuStart = measurePlayback.TotalProcessorTime;
                var elapsed = Stopwatch.StartNew();
                await Task.Delay(2000, timeout.Token);
                double cores = (measurePlayback.TotalProcessorTime - cpuStart).TotalMilliseconds / elapsed.Elapsed.TotalMilliseconds;
                Console.WriteLine($"Active browser CPU {cores:F2} cores on the 640×360 60 fps fixture.");
                if (cores > 1.5 || view.IpcClient.CurrentTime - start < 1.5)
                    throw new InvalidOperationException("Active preview used too much CPU or stopped advancing.");
            }
            string? playing = (await view.IpcClient.GetPropertyStringAsync("path")).Value;
            if (list.SelectedItem is not VideoBrowserEntry selected || !string.Equals(selected.Path, playing, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Rapid switching left a stale clip playing.");
        }
        dialog.Close();
        if ((await pick.WaitAsync(timeout.Token)).Length != 0) throw new InvalidOperationException("Closing imported a clip.");
        while (desktop.Windows.Contains(dialog)) await Task.Delay(20, timeout.Token);
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            using var released = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        return new WeakReference(dialog);
    }
}
