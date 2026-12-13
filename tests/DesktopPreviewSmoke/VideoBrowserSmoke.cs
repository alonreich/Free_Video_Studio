using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FreeVideoStudio.App;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.Core.Ipc;
using FreeVideoStudio.Core.Media;
namespace FreeVideoStudio.DesktopPreviewSmoke;
internal sealed class VideoBrowserSmoke : AvaloniaApp
{
    public override void OnFrameworkInitializationCompleted()
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        var owner = new Window { Width = 700, Height = 440, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        desktop.MainWindow = owner;
        owner.Opened += async (_, _) => await RunAsync(desktop, owner);
    }
    internal static async Task RunAsync(IClassicDesktopStyleApplicationLifetime desktop, Window owner)
    {
        string folder = Directory.CreateDirectory(Path.Combine(Program.Work, "recordings")).FullName;
        string first = Path.Combine(folder, "older.mp4");
        string newest = Path.Combine(folder, "newer.mp4");
        File.Copy(Program.Media, first);
        File.Copy(Program.Media, newest);
        File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddDays(-1));
        bool recycle = desktop.Args?.Contains("--verify-recycle") == true;
        string[] disposable = Enumerable.Range(1, 3).Select(i => Path.Combine(folder, $"recycle-test-{Guid.NewGuid():N}-{i}.mp4")).ToArray();
        if (recycle) foreach (string path in disposable) File.Copy(Program.Media, path);
        const string key = "UploadVideoDirectory";
        try
        {
            owner.Topmost = false;
            FreeVideoStudio.App.Infrastructure.SettingsManager.ReplaceInstanceForTests(settings => settings.BrowserPreviewStart = FreeVideoStudio.App.Infrastructure.PreviewStartPoint.Middle);
            VideoRenderMode.Initialize();
            var warm = VideoBrowser.Read(folder, VideoBrowserMode.Editor, CancellationToken.None);
            var cache = FreeVideoStudio.Core.Infrastructure.ApplicationPaths.CreateDefault().VideoBrowserCacheDirectory;
            using (VideoBrowserPictures.Pause())
            {
                using (VideoBrowserPictures.Pause()) VideoBrowserPictures.Prepare(warm);
                await Task.Delay(200);
                if (Directory.Exists(cache) && Directory.GetFiles(cache, "*.jpg").Length != 0)
                    throw new InvalidOperationException("Background work ignored export pause.");
            }
            await VideoBrowserPictures.WhenStoppedAsync().WaitAsync(TimeSpan.FromSeconds(12));
            if (Directory.GetFiles(cache, "*.jpg").Length != warm.Length)
                throw new InvalidOperationException("Folder preparation did not resume.");
            foreach (var mode in new[] { VideoBrowserMode.Editor, VideoBrowserMode.Editor, VideoBrowserMode.Merger, VideoBrowserMode.Crop })
            {
                bool cancel = SessionStateWriter.For().ReadSnapshot()[key] == null;
                var pick = VideoBrowserWindow.PickAsync(owner, mode, key, () => Program.Work, null);
                await UntilAsync(() => desktop.Windows.OfType<VideoBrowserWindow>().Any());
                var dialog = desktop.Windows.OfType<VideoBrowserWindow>().Single();
                dialog.Topmost = true;
                dialog.Activate();
                var list = dialog.GetVisualDescendants().OfType<ListBox>().Single();
                if (cancel)
                {
                    await UntilAsync(() => HasItem(list, folder));
                    Select(list, folder);
                    Press(dialog, "Open Video");
                }
                await UntilAsync(() => HasItem(list, first));
                if (cancel)
                {
                    await Task.Delay(160);
                    var boxes = dialog.GetVisualDescendants().OfType<TextBox>().ToArray();
                    var address = boxes.Single(box => box.Watermark == "Folder path");
                    var search = boxes.Single(box => box.Watermark == "Search this folder");
                    if (Math.Abs(address.Bounds.Width - search.Bounds.Width) > 1 ||
                        Math.Abs(address.TranslatePoint(default, dialog)!.Value.X - search.TranslatePoint(default, dialog)!.Value.X) > 1)
                        throw new InvalidOperationException("Search and folder path are not aligned.");
                    if (dialog.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                        Avalonia.Automation.AutomationProperties.GetName(button) is "Play" or "Pause"))
                        throw new InvalidOperationException("Transport visible without a selected video.");
                    Press(dialog, "Pin folder");
                    Press(dialog, "Date created");
                    Press(dialog, "Size");
                    Press(dialog, "Date modified");
                    Press(dialog, "Name");
                    if (list.Items.OfType<VideoBrowserEntry>().First().Path != newest) throw new InvalidOperationException("Name sort failed.");
                }
                else await UntilAsync(() => dialog.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "recordings"));
                Select(list, first);
                if (cancel)
                {
                    await VideoBrowserPictures.WhenStoppedAsync().WaitAsync(TimeSpan.FromSeconds(12));
                    list.SelectedItem = null;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    Select(list, first);
                    await UntilAsync(() => dialog.GetVisualDescendants().OfType<Image>().Any(image => image.Source is Avalonia.Media.Imaging.Bitmap && image.Name == "BrowserPoster"));
                    Console.WriteLine($"Cached picture visible after {clock.ElapsedMilliseconds} ms.");
                    list.SelectedItems!.Add(list.Items.OfType<VideoBrowserEntry>().Single(item => item.Path == newest));
                    var preview = dialog.GetVisualDescendants().OfType<MpvVideoView>().Single();
                    string expected = VideoBrowserWindow.PreviewEntry(list.SelectedItems!.OfType<VideoBrowserEntry>().ToArray(),
                        VideoBrowser.Choose(list.SelectedItems!.OfType<VideoBrowserEntry>(), mode), mode)!.Path;
                    if (mode == VideoBrowserMode.Editor && expected != newest) throw new InvalidOperationException("Editor preview must follow the clip Open Video uses.");
                    var shown = System.Diagnostics.Stopwatch.StartNew();
                    while (!(preview.Opacity == 1 && preview.IpcClient?.CurrentTime > 0.2 && (await preview.IpcClient.GetPropertyStringAsync("path")).Value == expected))
                    {
                        if (shown.Elapsed > TimeSpan.FromSeconds(12)) throw new InvalidOperationException("Preview did not show the clip Open will use.");
                        await Task.Delay(30);
                    }
                    var level = dialog.GetVisualDescendants().OfType<FluidVolumeSlider>().Single();
                    int master = MpvIpcClient.GlobalMasterVolume;
                    bool muted = MpvIpcClient.GlobalMuted;
                    Press(dialog, "Unmute preview");
                    level.Value = 37;
                    await Task.Delay(150);
                    var sound = await preview.IpcClient!.GetPropertyStringAsync("mute");
                    if (!level.IsVisible) throw new InvalidOperationException("Unmute did not reveal the preview volume.");
                    if (sound.Value != "no") throw new InvalidOperationException($"Player mute after click: {sound.Value}, read succeeded: {sound.Succeeded}.");
                    await Task.Delay(2100);
                    if (level.Opacity != 1) throw new InvalidOperationException("Preview volume faded before three seconds.");
                    await UntilAsync(() => level.Opacity is > 0 and < 1);
                    await UntilAsync(() => !level.IsVisible);
                    if (!dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BrowserSpeaker").IsEffectivelyVisible)
                        throw new InvalidOperationException("Speaker must remain visible after fading.");
                    list.SelectedItem = null;
                    Select(list, newest);
                    await UntilAsync(() => preview.Opacity == 1 && preview.IpcClient?.CurrentTime > 0.1);
                    var volume = (await preview.IpcClient.GetPropertyStringAsync("volume")).Value;
                    if ((await preview.IpcClient.GetPropertyStringAsync("mute")).Value != "no" ||
                        !double.TryParse(volume, System.Globalization.CultureInfo.InvariantCulture, out double value) || Math.Abs(value - 37) > 0.1 ||
                        master != MpvIpcClient.GlobalMasterVolume || muted != MpvIpcClient.GlobalMuted)
                        throw new InvalidOperationException("Preview level did not persist locally across clips.");
                    Press(dialog, "Mute preview");
                    list.SelectedItems!.Add(list.Items.OfType<VideoBrowserEntry>().Single(item => item.Path == first));
                    DeleteSelected(list);
                    await UntilAsync(() => desktop.Windows.OfType<ConfirmDialogWindow>().Any());
                    desktop.Windows.OfType<ConfirmDialogWindow>().Single().Close();
                    await UntilAsync(() => !desktop.Windows.OfType<ConfirmDialogWindow>().Any());
                    if (!File.Exists(first) || !File.Exists(newest)) throw new InvalidOperationException("Cancelled delete changed the file.");
                    list.SelectedItem = null;
                    if (recycle) await VerifyRecycleAsync(desktop, list, disposable);
                    if (!File.Exists(first) || !File.Exists(newest)) throw new InvalidOperationException("Changed an unselected file.");
                }
                Select(list, newest);
                var view = dialog.GetVisualDescendants().OfType<MpvVideoView>().Single();
                await UntilAsync(() => view.Opacity == 1 && view.IpcClient?.CurrentTime > 0.2);
                var ipc = view.IpcClient!;
                await VerifyDisplayedFrameAsync(dialog, view);
                if (cancel)
                {
                    using var picture = new Avalonia.Media.Imaging.RenderTargetBitmap(PixelSize.FromSize(dialog.ClientSize, 1));
                    picture.Render(dialog);
                    picture.Save(Path.Combine(Program.Work, "browser.png"));
                }
                var mute = await ipc.GetPropertyStringAsync("mute");
                if (mute.Value != "yes") throw new InvalidOperationException("Browser playback is audible.");
                Press(dialog, "Pause");
                await UntilAsync(() => ipc.IsPaused);
                Press(dialog, "Forward 20 seconds");
                await UntilAsync(() => ipc.CurrentTime > 8);
                Press(dialog, "Back 20 seconds");
                await UntilAsync(() => ipc.CurrentTime < 1);
                if (mode != VideoBrowserMode.Crop)
                    list.SelectedItems!.Add(list.Items.OfType<VideoBrowserEntry>().Single(item => item.Path == first));
                if (cancel)
                {
                    string vanished = Path.Combine(folder, "vanished.mp4");
                    Select(list, first);
                    File.Move(first, vanished);
                    list.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                    await UntilAsync(() => HasItem(list, vanished));
                    await VideoBrowserPictures.WhenStoppedAsync().WaitAsync(TimeSpan.FromSeconds(12));
                    File.Move(vanished, first);
                    dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                }
                else Press(dialog, mode == VideoBrowserMode.Merger ? "Add Videos" : "Open Video");
                var paths = await pick.WaitAsync(TimeSpan.FromSeconds(12));
                if (cancel && paths.Length != 0 || !cancel && (paths.Length != (mode == VideoBrowserMode.Merger ? 2 : 1) || !paths.Contains(newest)))
                    throw new InvalidOperationException("Picker returned the wrong clips.");
                if (SessionStateWriter.For().ReadSnapshot()[key]?.ToString() != folder) throw new InvalidOperationException("Browser forgot its folder.");
                await UntilAsync(() => !desktop.Windows.Contains(dialog));
                using var unlocked = File.Open(newest, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            await VideoBrowserStress.RunAsync(desktop, owner, folder);
            Console.WriteLine("PASS: visible video pixels, mute, pause, seeks, rapid selection, missing file, keyboard cancel, folder memory, repeated open/close and all three selection modes.");
            desktop.Shutdown(0);
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); Environment.Exit(1); }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BinInfo
    {
        public uint Size;
        public long Bytes;
        public long Count;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string root, ref BinInfo info);
    private static long RecycledCount(string path)
    {
        var info = new BinInfo { Size = (uint)Marshal.SizeOf<BinInfo>() };
        Marshal.ThrowExceptionForHR(SHQueryRecycleBin(Path.GetPathRoot(path)!, ref info));
        return info.Count;
    }
    private static void DeleteSelected(ListBox list) =>
        list.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete });
    private static async Task VerifyRecycleAsync(IClassicDesktopStyleApplicationLifetime desktop, ListBox list, string[] paths)
    {
        long before = RecycledCount(paths[0]);
        Select(list, paths[0]);
        DeleteSelected(list);
        await UntilAsync(() => !HasItem(list, paths[0]) && HasItem(list, paths[1]));
        if (File.Exists(paths[0]) || RecycledCount(paths[0]) <= before) throw new InvalidOperationException("Single recycle failed.");
        Select(list, paths[1]);
        list.SelectedItems!.Add(list.Items.OfType<VideoBrowserEntry>().Single(item => item.Path == paths[2]));
        DeleteSelected(list);
        await UntilAsync(() => desktop.Windows.OfType<ConfirmDialogWindow>().Any());
        if (!File.Exists(paths[1]) || !File.Exists(paths[2])) throw new InvalidOperationException("Recycled before confirmation.");
        desktop.Windows.OfType<ConfirmDialogWindow>().Single().FindControl<Button>("YesBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(() => paths.All(path => !HasItem(list, path)) && list.Items.Count == 2);
        if (paths.Any(File.Exists) || RecycledCount(paths[0]) < before + 3) throw new InvalidOperationException("Multi recycle failed.");
        Console.WriteLine("PASS: three disposable copies entered the Recycle Bin, single immediate and two after confirmation.");
    }
    private static async Task VerifyDisplayedFrameAsync(Window dialog, MpvVideoView view)
    {
        var center = view.PointToScreen(new Point(view.Bounds.Width / 2, view.Bounds.Height / 2));
        var hwnd = dialog.TryGetPlatformHandle()!.Handle;
        if (GetAncestor(WindowFromPoint(center), 2) == hwnd)
        {
            await SmokeApp.WaitForDisplayedColorAsync(view, 1, () => view.Opacity == 1, "muted browser preview halfway in");
            return;
        }
        var origin = dialog.PointToScreen(default);
        var size = PixelSize.FromSize(dialog.ClientSize, dialog.RenderScaling);
        nint screen = GetDC(hwnd);
        nint memory = CreateCompatibleDC(screen);
        nint bitmap = CreateCompatibleBitmap(screen, size.Width, size.Height);
        nint previous = SelectObject(memory, bitmap);
        try
        {
            await UntilAsync(() =>
            {
                if (!PrintWindow(hwnd, memory, 3)) return false;
                uint pixel = GetPixel(memory, center.X - origin.X, center.Y - origin.Y);
                return (pixel & 255) < 80 && ((pixel >> 8) & 255) > 160 && ((pixel >> 16) & 255) < 80;
            });
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(hwnd, screen);
        }
    }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(PixelPoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
    private static bool HasItem(ListBox list, string path) => list.Items.OfType<VideoBrowserEntry>().Any(item => item.Path == path);
    private static void Select(ListBox list, string path) => list.SelectedItem = list.Items.OfType<VideoBrowserEntry>().Single(item => item.Path == path);
    private static void Press(Window window, string label) => window.GetVisualDescendants().OfType<Button>().Single(button =>
        string.Equals(button.Content as string ?? Avalonia.Automation.AutomationProperties.GetName(button), label, StringComparison.Ordinal)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task UntilAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!predicate()) await Task.Delay(30, timeout.Token);
    }
}
