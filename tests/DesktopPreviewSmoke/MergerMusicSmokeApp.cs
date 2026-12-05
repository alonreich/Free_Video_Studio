using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using FreeVideoStudio.App;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.DesktopPreviewSmoke;

internal sealed class MergerMusicSmokeApp : AvaloniaApp
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    private const double SongSilenceSec = 3.0;
    private static readonly List<string> Clips = [];
    private static string Song = "";

    internal static void CreateMedia()
    {
        for (int i = 0; i < 2; i++)
        {
            string file = Path.Combine(Program.Work, $"session-{i + 1}.mp4");
            Clips.Add(file);
            Ffmpeg("-f", "lavfi", "-i", $"color={(i == 0 ? "red" : "blue")}:size=360x640:rate=60:duration=6",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=6",
                "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", file);
        }
        Song = Path.Combine(Program.Work, "song with a quiet start.mp3");
        Ffmpeg("-f", "lavfi", "-i", $"anullsrc=r=48000:cl=stereo:d={SongSilenceSec.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            "-f", "lavfi", "-i", "sine=frequency=660:sample_rate=48000:duration=20",
            "-filter_complex", "[0:a][1:a]concat=n=2:v=0:a=1[a]", "-map", "[a]", "-c:a", "libmp3lame", "-b:a", "128k", Song);
    }

    private static void Ffmpeg(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Program.Root, "binaries", "ffmpeg.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000)) { process.Kill(true); throw new TimeoutException("Merger music fixture timeout."); }
        if (process.ExitCode != 0) throw new InvalidOperationException(errors.GetAwaiter().GetResult());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (!VideoRenderMode.Initialize().UseHardwareAcceleration)
            throw new InvalidOperationException("Hardware preview unavailable.");
        UiStateStore.WriteInt("coach_merger.txt", 99);
        UiStateStore.WriteInt("coach_musicwizard.txt", 99);
        UiStateStore.WriteInt(MusicWizardWindow.PartDemoSeenFile, 1);
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        var window = new VideoMergerWindow(new FreeVideoStudio.App.Services.MergerLaunchContext { InitialClips = Clips.ToArray() }) { Topmost = true };
        desktop.MainWindow = window;
        window.Opened += async (_, _) => await RunAsync(desktop, window);
    }

    private static object? Field(object target, string name) => target.GetType().GetField(name, Flags)!.GetValue(target);
    private static void SetField(object target, string name, object? value) => target.GetType().GetField(name, Flags)!.SetValue(target, value);
    private static object? Invoke(object target, string name, params object?[] args) =>
        target.GetType().GetMethods(Flags).First(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(target, args);

    private static async Task RunAsync(IClassicDesktopStyleApplicationLifetime desktop, VideoMergerWindow merger)
    {
        int code = 1;
        MusicWizardWindow? wizard = null;
        try
        {
            var clock = Stopwatch.StartNew();
            while ((Field(merger, "_timeline") is not MergedTimeline tl || tl.Clips.Count != 2 || Field(merger, "_edlUrl") == null) && clock.ElapsedMilliseconds < 15000)
                await Task.Delay(50);
            if (Field(merger, "_timeline") is not MergedTimeline timeline || timeline.Clips.Count != 2 || Field(merger, "_edlUrl") == null)
                throw new InvalidOperationException("MERGERREADYSHOW_01: the two videos handed over from the main app were never loaded into the merger preview.");
            await Task.Delay(800);
            FreeVideoStudio.App.Controls.CoachOverlay.Cancel(merger);
            merger.Activate();
            var noVideo = merger.FindControl<Border>("NoVideoOverlay")!;
            clock.Restart();
            while (noVideo.IsVisible && clock.ElapsedMilliseconds < 3000) await Task.Delay(50);
            if (noVideo.IsVisible)
                throw new InvalidOperationException("MERGERREADYSHOW_01: the merger opened with two videos from the main app but still shows the 'no video' screen.");
            var mergerVideo = merger.FindControl<MpvVideoView>("VideoHost")!;
            int mergerColor = await DominantColorAsync(merger, mergerVideo, 3000);
            if (mergerColor < 0)
                throw new InvalidOperationException($"MERGERREADYSHOW_01: the merger preview does not show the handed-over video's picture ({_lastSample}).");
            Console.WriteLine("PASS: merger opened with two videos from the main app shows their picture, not the empty screen.");

            var canvasSwitch = merger.FindControl<ToggleSwitch>("CanvasTextSwitch")!;
            var ipcMerger = mergerVideo.IpcClient!;
            if (await StripPixelAsync(merger, mergerVideo, ipcMerger) is not { } before || before.R < 160)
                throw new InvalidOperationException($"MERGECANVASTEXT_01: before switching it on, the top of the clip should show the clip itself.");
            canvasSwitch.IsChecked = true;
            await Task.Delay(600);
            if (await StripPixelAsync(merger, mergerVideo, ipcMerger) is not { } after || after.R > 40 || after.G > 40 || after.B > 40)
                throw new InvalidOperationException("MERGECANVASTEXT_01: with NEW CANVAS TEXT on and no text, the merger preview does not show a clean strip over the clip's old text.");
            if (merger.FindControl<TextBox>("CanvasTextInput") is not { IsVisible: true })
                throw new InvalidOperationException("MERGECANVASTEXT_01: the text box did not appear under the switch.");
            canvasSwitch.IsChecked = false;
            await Task.Delay(400);
            Console.WriteLine("PASS: NEW CANVAS TEXT shows a clean strip over the top of each tall clip in the merger preview.");

            var qualityWheel = merger.FindControl<FreeVideoStudio.App.Controls.SpinningWheelSlider>("QualitySlider")!;
            var qualityLabel = merger.FindControl<TextBlock>("QualityLabel")!;
            var sizeText = merger.FindControl<TextBlock>("EstimatedSizeText")!;
            async Task<(string Label, double Mb)> ReadQualityAsync(string expectedLabel)
            {
                var wait = Stopwatch.StartNew();
                while (wait.ElapsedMilliseconds < 15000)
                {
                    if (qualityLabel.Text == expectedLabel && MegabytesOf(sizeText.Text) is { } mb) return (qualityLabel.Text!, mb);
                    await Task.Delay(100);
                }
                return (qualityLabel.Text ?? "", MegabytesOf(sizeText.Text) ?? -1);
            }
            qualityWheel.Value = 19;
            var full = await ReadQualityAsync("100% — Same as your videos");
            qualityWheel.Value = 18;
            var q95 = await ReadQualityAsync("95% — Looks the same");
            if (full.Label != "100% — Same as your videos" || q95.Label != "95% — Looks the same")
                throw new InvalidOperationException($"MERGERQUALITYSIZE_01: the quality label reads '{full.Label}' / '{q95.Label}', not the plain words compared with your own videos.");
            if (full.Mb <= 0 || q95.Mb > full.Mb || q95.Mb < full.Mb * 0.85)
                throw new InvalidOperationException($"MERGERQUALITYSIZE_01: at 95% the size shown should be about 95% of 100% ({q95.Mb} MB vs {full.Mb} MB).");
            qualityWheel.Value = 19;
            Console.WriteLine($"PASS: OUTPUT QUALITY 95% shows 'Looks the same' and {q95.Mb / full.Mb:P0} of the 100% size.");

            merger.Topmost = false;
            _ = (Task)Invoke(merger, "OnAddMusicClickedAsync")!;
            clock.Restart();
            while ((wizard = desktop.Windows.OfType<MusicWizardWindow>().FirstOrDefault(w => w.IsVisible)) == null && clock.ElapsedMilliseconds < 10000)
                await Task.Delay(50);
            if (wizard == null) throw new InvalidOperationException("Add Music did not open the music wizard.");
            wizard.Topmost = true;
            await Task.Delay(500);
            SetField(wizard, "_highlightedTrack", new MusicTrackItem { FilePath = Song, Name = "song", Title = Path.GetFileName(Song), DurationSec = SongSilenceSec + 20 });
            Invoke(wizard, "OnNextClicked", null, new RoutedEventArgs());
            clock.Restart();
            while (Field(wizard, "_phase3Ready") is not true && clock.ElapsedMilliseconds < 15000) await Task.Delay(50);
            if (Field(wizard, "_phase3Ready") is not true) throw new InvalidOperationException("The wizard's starting-point screen never finished loading the merged video.");
            await Task.Delay(1500);
            var playlist = (System.Collections.IList)Field(wizard, "_playlist")!;
            double inSec = (double)playlist[0]!.GetType().GetProperty("InSec")!.GetValue(playlist[0])!;
            if (inSec < 1.0)
            {
                SetField(wizard, "_partCursorSec", SongSilenceSec);
                Invoke(wizard, "SetPartEdgeHere", true);
                await Task.Delay(1200);
                inSec = (double)playlist[0]!.GetType().GetProperty("InSec")!.GetValue(playlist[0])!;
            }
            if (inSec < 1.0) throw new InvalidOperationException($"Could not place the song's start after its quiet part (start {inSec:F2}s).");
            FreeVideoStudio.App.Controls.CoachOverlay.Cancel(wizard);
            wizard.Activate();

            SetField(wizard, "_partCursorSec", 0.0);
            Invoke(wizard, "TogglePartPreview");
            var host = (MpvVideoView)wizard.GetType().GetProperty("WizardVideoHost", Flags)!.GetValue(wizard)!;
            var ipc = host.IpcClient ?? throw new InvalidOperationException("Wizard player unavailable.");
            double startVideo = ipc.CurrentTime;
            double previous = startVideo;
            long lastAdvance = -1;
            bool sawSecondClip = false;
            clock.Restart();
            long budgetMs = (long)((inSec + timeline.TotalSec * 0.75) * 1000) + 2500;
            while (clock.ElapsedMilliseconds < budgetMs)
            {
                await Task.Delay(50);
                long now = clock.ElapsedMilliseconds;
                double t = ipc.CurrentTime;
                if (t > previous + 0.005) lastAdvance = now;
                previous = t;
                if (lastAdvance < 0 && now > (inSec + 2.0) * 1000)
                    throw new InvalidOperationException($"PARTHANDOVER_01: the song played past its start ({inSec:F2}s) but the wizard's video stayed frozen at {t:F3}s (audition={Field(wizard, "_partAuditionActive")}, playing={Field(wizard, "_isPreviewPlaying")}).");
                if (lastAdvance >= 0 && now - lastAdvance > 700)
                    throw new InvalidOperationException($"PARTHANDOVER_01: the wizard's video froze at {t:F3}s for {now - lastAdvance}ms while the music kept playing.");
                if (t > timeline.Clips[1].MergedStartSec + 0.4 && !sawSecondClip)
                {
                    int color = await DominantColorAsync(wizard, host, 600);
                    if (color == 2) sawSecondClip = true;
                    else if (color == 0) throw new InvalidOperationException($"WIZMERGEPREVIEW_01: the wizard's clock is in the second video ({t:F3}s) but the picture still shows the first one.");
                }
                if (sawSecondClip) break;
            }
            if (lastAdvance < 0) throw new InvalidOperationException("PARTHANDOVER_01: the wizard's video never moved while the song played.");
            if (!sawSecondClip) throw new InvalidOperationException($"The wizard's video did not show the second clip within {budgetMs}ms (at {ipc.CurrentTime:F3}s; {_lastSample}past end={wizard.Vm.PastVideoEnd}).");
            Console.WriteLine("PASS: in Add Music opened from the merger, playing from before the song's start hands over to the video, which plays across the join with the right picture.");
            code = 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("FAIL: merger music desktop: " + (ex is TargetInvocationException { InnerException: { } inner } ? inner : ex)); }
        finally
        {
            try
            {
                if (wizard != null)
                {
                    Invoke(wizard, "StopPreview");
                    SetField(wizard, "_isSafeToClose", true);
                    wizard.Close();
                    await Task.Delay(800);
                }
                if (merger.FindControl<MpvVideoView>("VideoHost") is { } video)
                {
                    var result = await video.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(10));
                    if (!result.Succeeded) code = 1;
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("FAIL: merger music desktop teardown: " + ex.Message); code = 1; }
            desktop.Shutdown(code);
        }
    }

    private static async Task<(int R, int G, int B)?> StripPixelAsync(Window window, Control video, MpvIpcClient ipc)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (MergerCanvasText.StripRect(ipc.VideoWidth, ipc.VideoHeight, (int)Math.Round(video.Bounds.Width), (int)Math.Round(video.Bounds.Height)) is { } r)
            {
                var point = video.PointToScreen(new Point(r.X + r.W / 2.0, r.Y + r.H / 2.0));
                if (GetAncestor(WindowFromPoint(new NativePoint(point.X, point.Y)), 2) == window.TryGetPlatformHandle()!.Handle)
                {
                    nint dc = GetDC(0);
                    uint pixel;
                    try { pixel = GetPixel(dc, point.X, point.Y); }
                    finally { ReleaseDC(0, dc); }
                    return ((int)(pixel & 255), (int)((pixel >> 8) & 255), (int)((pixel >> 16) & 255));
                }
            }
            await Task.Delay(100);
        }
        return null;
    }

    private static double? MegabytesOf(string? text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text ?? "", @"([0-9]+(?:\.[0-9]+)?)\s*(MB|GB|TB)");
        if (!m.Success) return null;
        double value = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        return m.Groups[2].Value switch { "GB" => value * 1024, "TB" => value * 1024 * 1024, _ => value };
    }

    private static string _lastSample = "";

    private static async Task<int> DominantColorAsync(Window window, Control video, int waitMs)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            var point = video.PointToScreen(new Point(video.Bounds.Width / 2, video.Bounds.Height / 2));
            bool ours = GetAncestor(WindowFromPoint(new NativePoint(point.X, point.Y)), 2) == window.TryGetPlatformHandle()!.Handle;
            nint root = GetAncestor(WindowFromPoint(new NativePoint(point.X, point.Y)), 2);
            var title = new System.Text.StringBuilder(128);
            GetWindowText(root, title, title.Capacity);
            _lastSample = ours ? "" : $"obscured by '{title}'; ";
            if (ours)
            {
                nint dc = GetDC(0);
                uint pixel;
                try { pixel = GetPixel(dc, point.X, point.Y); }
                finally { ReleaseDC(0, dc); }
                int[] rgb = [(int)(pixel & 255), (int)((pixel >> 8) & 255), (int)((pixel >> 16) & 255)];
                _lastSample = $"pixel {pixel:X6} at {point.X},{point.Y} in a {video.Bounds.Width:F0}x{video.Bounds.Height:F0} view; ";
                for (int i = 0; i < 3; i++)
                    if (rgb[i] > 160 && rgb.Where((_, k) => k != i).All(c => c < 80)) return i;
            }
            await Task.Delay(50);
        }
        while (clock.ElapsedMilliseconds < waitMs);
        return -1;
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativePoint(int X, int Y);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, System.Text.StringBuilder text, int max);
}
