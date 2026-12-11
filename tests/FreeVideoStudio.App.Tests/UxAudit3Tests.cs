using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Infrastructure;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public class UxAudit3Tests
{
    private static MainWindow NewMainWindow(string tag, out IDisposable isolation)
    {
        string root = Path.Combine(Path.GetTempPath(), tag + "-" + Guid.NewGuid().ToString("N"));
        isolation = LiveCaptureDriver.IsolateProgramData(root);
        FreeVideoStudio.App.Infrastructure.AppServices.Initialize(new ApplicationPaths(root));
        FreeVideoStudio.Core.Media.VideoRenderMode.Initialize();
        var window = new MainWindow(_ => { });
        var ipc = new FreeVideoStudio.Core.Media.MpvIpcClient();
        ipc.SetStateForTesting(0, 10, isPaused: true, isEof: false);
        var host = new MpvVideoView();
        host.SetIpcClientForTesting(ipc);
        window.SetActiveVideoHostForTesting(host);
        return window;
    }

    private static void CloseMain(MainWindow window)
    {
        typeof(MainWindow).GetField("_isSafeToClose", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, true);
        window.Close();
    }

    private static MainViewModel ViewModelOf(MainWindow window) =>
        (MainViewModel)typeof(MainWindow).GetField("_viewModel", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;

    [AvaloniaFact]
    public void HardwareStatusAndRemoteDesktopWarningFollowTheScan()
    {
        var window = NewMainWindow("ux3-hw", out var isolation);
        using var isolated = isolation;
        window.Show();
        var export = ViewModelOf(window).Export;
        var label = window.FindControl<TextBlock>("HardwareStatusLabel")!;
        var rdpButton = window.FindControl<Button>("RdpWarningButton")!;
        var rdpOverlay = window.FindControl<TextBlock>("RdpWarningOverlay")!;

        export.HardwareStatusText = "Hardware: NVENC ready";
        export.HardwareStatusKind = HardwareStatusKind.Ready;
        export.IsRdpWarningVisible = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Hardware: NVENC ready", label.Text);
        Assert.Contains("HwReady", label.Classes);
        Assert.False(rdpButton.IsVisible);
        Assert.False(rdpOverlay.IsVisible);

        export.HardwareStatusText = "Remote Desktop: graphics card off";
        export.HardwareStatusKind = HardwareStatusKind.Blocked;
        export.IsRdpWarningVisible = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Remote Desktop: graphics card off", label.Text);
        Assert.Contains("HwBlocked", label.Classes);
        Assert.DoesNotContain("HwReady", label.Classes);
        Assert.True(rdpButton.IsVisible);
        Assert.True(rdpOverlay.IsVisible);
        CloseMain(window);
    }

    [Fact]
    public void HardwareStatusUsesNoRawColours()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "ViewModels", "ExportViewModel.cs"));
        Assert.DoesNotContain("HardwareStatusColor", source);
        Assert.DoesNotMatch(@"""#[0-9a-fA-F]{6}""", source);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            double x = v / 255.0;
            return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    [AvaloniaTheory]
    [InlineData("AppOnRailInfoBrush", "AppVideoRailBrush")]
    [InlineData("AppStatusOkTextBrush", "AppSurfaceBrush")]
    [InlineData("AppStatusBadTextBrush", "AppSurfaceBrush")]
    public void StatusAndRailTextMeetContrastInBothThemes(string foreground, string background)
    {
        var app = new AvaloniaApp();
        app.Initialize();
        Color Lookup(string key, ThemeVariant theme)
        {
            Assert.True(app.Resources.TryGetResource(key, theme, out object? value), key);
            return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
        }
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            Assert.True(Contrast(Lookup(foreground, theme), Lookup(background, theme)) >= 4.5, $"{foreground} on {background} in {theme}");
    }

    [Theory]
    [InlineData("MainWindow.axaml")]
    [InlineData("VideoMergerWindow.axaml")]
    [InlineData("CropToolWindow.axaml")]
    public void VolumeBadgeAndSpeakerUseTheRailToken(string file)
    {
        string xaml = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", file));
        Assert.Contains("Name=\"VolumeBadgeText\" Text=\"100%\" Foreground=\"{DynamicResource AppOnRailInfoBrush}\"", xaml);
        Assert.Contains("Name=\"VolumeSpeakerIcon\" Fill=\"Transparent\" Stroke=\"{DynamicResource AppOnRailInfoBrush}\"", xaml);
    }

    [AvaloniaFact]
    public void ShortcutSheetTakesFocusAndEscClosesIt()
    {
        var window = NewMainWindow("ux3-sheet", out var isolation);
        using var isolated = isolation;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        CoachOverlay.Cancel(window);
        var open = window.FindControl<Button>("UploadButton")!;
        open.Focus();
        Dispatcher.UIThread.RunJobs();
        typeof(MainWindow).GetMethod("ToggleShortcutSheet", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(window, new object[] { "Help menu" });
        Dispatcher.UIThread.RunJobs();
        var sheet = window.FindControl<Grid>("ShortcutSheetOverlay")!;
        var close = window.FindControl<Button>("ShortcutSheetCloseButton")!;
        Assert.True(sheet.IsVisible);
        Assert.True(close.IsFocused);

        for (int i = 0; i < 4; i++)
        {
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            var focused = window.FocusManager?.GetFocusedElement() as Avalonia.Visual;
            Assert.NotNull(focused);
            Assert.True(focused == sheet || sheet.IsVisualAncestorOf(focused!), $"Tab left the shortcut list: {i} {focused?.GetType().Name} {(focused as Avalonia.StyledElement)?.Name}");
        }
        Assert.True(sheet.IsVisible);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(sheet.IsVisible);
        Assert.True(open.IsFocused);
        CloseMain(window);
    }

    [Fact]
    public void ShortcutSheetPointsAtTheRealSettingsTab()
    {
        string xaml = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "MainWindow.axaml"));
        string settings = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "Controls", "SettingsWindow.axaml"));
        Assert.Contains("Settings › Shortcuts", xaml);
        Assert.DoesNotContain("Key Binds", xaml);
        Assert.Contains("<TabItem Header=\"Shortcuts\"", settings);
    }

    [AvaloniaFact]
    public void ExportCancelOffersKeepExportingAndStopExport()
    {
        var overlay = new PhaseOverlayControl();
        var window = new Window { Content = overlay };
        window.Show();
        var keep = overlay.FindControl<Button>("KeepExportingButton")!;
        var stop = overlay.FindControl<Button>("ConfirmCancelProcessButton")!;
        Assert.Equal("KEEP EXPORTING", keep.Content);
        Assert.Equal("STOP EXPORT", stop.Content);
        Assert.False(stop.IsDefault);
        int cancels = 0;
        overlay.CancelRequested += (_, _) => cancels++;
        keep.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, cancels);
        window.Close();
    }

    [Fact]
    public void MainScreenWordingIsShortAndConsistent()
    {
        string xaml = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "MainWindow.axaml"));
        Assert.DoesNotContain("Click here to", xaml);
        Assert.DoesNotContain("Enable Fade", xaml);
        Assert.Contains("Text=\"Fade in and out\"", xaml);
        Assert.Contains("Content=\"ADD MEME\"", xaml);
        Assert.Contains("Header=\"Open _Project...\" InputGesture=\"Ctrl+Shift+O\"", xaml);
        Assert.Contains("Header=\"_Open Video...\" InputGesture=\"Ctrl+O\"", xaml);
        Assert.DoesNotContain("    Ctrl+", xaml);
        Assert.DoesNotContain("Text=\" SET THUMBNAIL \"", xaml);
        Assert.DoesNotContain("Text=\" ADD MUSIC \"", xaml);
    }

    private static string AppSource(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src", "FreeVideoStudio.App" }.Concat(parts).ToArray()));

    private static IEnumerable<(string File, string Text)> AppUiSources() =>
        RepoRoot.SourceFiles(".axaml").Concat(RepoRoot.SourceFiles(".cs"))
            .Where(f => f.Replace('\\', '/').Contains("/src/FreeVideoStudio.App/"))
            .Select(f => (RepoRoot.Relative(f), File.ReadAllText(f)));

    [Fact]
    public void OverlayTextBoxHasAVisibleLabelAndAName()
    {
        string xaml = AppSource("MainWindow.axaml");
        Assert.Contains("Name=\"PortraitTextLabel\" Text=\"Overlay text\"", xaml);
        Assert.Matches(new System.Text.RegularExpressions.Regex(@"Name=""PortraitTextInput""[^>]*AutomationProperties\.Name=""Overlay text"""), xaml);
    }

    [Fact]
    public void ExportIsCalledExportEverywhere()
    {
        Assert.Contains("Name=\"ProcessButton\" Classes=\"Success\" Content=\"EXPORT\"", AppSource("MainWindow.axaml"));
        string export = AppSource("MainWindow.Export.cs");
        Assert.DoesNotContain("\"PROCESS", export);
        Assert.DoesNotContain("\"Processing", export);
        Assert.Contains("\"Export cancelled.\"", export);
    }

    [Fact]
    public void EditorsFinishWithApplyAndLeaveWithBackToEditor()
    {
        string[] old = { "FINISH &amp; SAVE", "FINISH & SAVE", "APPLY &amp; CLOSE", "APPLY & CLOSE", "ACCEPT &amp; APPLY", "RETURN TO MAIN APP", "Content=\"RETURN\"" };
        foreach (var (file, text) in AppUiSources())
            foreach (string label in old)
                Assert.False(text.Contains(label, StringComparison.Ordinal), $"{file} still says {label}");
        Assert.Contains("Content=\"← BACK TO EDITOR\"", AppSource("VideoMergerWindow.axaml"));
        Assert.Contains("Content=\"← BACK TO EDITOR\"", AppSource("CropToolWindow.axaml"));
    }

    [Fact]
    public void GranularCancelAsksBeforeDiscarding()
    {
        string xaml = AppSource("GranularSpeedEditorWindow.axaml");
        Assert.Contains("Text=\"Discard your speed changes?\"", xaml);
        Assert.Contains("Name=\"ConfirmCancelGranularBtn\" Classes=\"Danger\" Content=\"DISCARD CHANGES\"", xaml);
        Assert.DoesNotContain("CONFIRM CANCEL", xaml);
    }

    [Fact]
    public void MainWindowHasNoHiddenCancelThatClosesTheApp()
    {
        Assert.DoesNotContain("Name=\"CancelButton\"", AppSource("MainWindow.axaml"));
        Assert.DoesNotContain("Close the app?", AppSource("MainWindow.axaml"));
        Assert.DoesNotContain("closing app", AppSource("MainWindow.Wireup.cs"));
    }

    [Fact]
    public void CodeBuiltLabelsFollowTheTextSizeSetting()
    {
        Assert.Contains("FontSize = ThemeManager.ScaledFontSize(11)", AppSource("Controls", "AiSetupWizardWindow.axaml.cs"));
        Assert.Contains("Text = \"NEEDS REVIEW\", FontSize = Infrastructure.ThemeManager.ScaledFontSize(10)", AppSource("VoiceOverWindow.axaml.cs"));
        Assert.Contains("FontSize = ThemeManager.ScaledFontSize(11)", AppSource("Infrastructure", "PreviewFidelityBadge.cs"));
    }

    [AvaloniaFact]
    public void BaseSpeedButtonKeepsItsOwnTooltip()
    {
        var button = new Button { Name = "SpeedPresetBase" };
        var other = new Button { Name = "SpeedPreset10" };
        var panel = new StackPanel();
        var scope = new NameScope();
        NameScope.SetNameScope(panel, scope);
        panel.Children.Add(button);
        panel.Children.Add(other);
        scope.Register(button.Name, button);
        scope.Register(other.Name, other);
        SpeedPresetButtons.ConfigureBaseButton(panel, 1.1, "Set speed to 1.1x, the editor's default. The merger starts at 1.0x.");
        SpeedPresetButtons.WirePresetButtons(panel, 1.1, _ => { });
        Assert.Equal("Set speed to 1.1x, the editor's default. The merger starts at 1.0x.", ToolTip.GetTip(button));
        Assert.Equal("Set speed to 1.0x", ToolTip.GetTip(other));
        Assert.DoesNotContain("app default 1.1x", AppSource("VideoMergerWindow.axaml"));
        Assert.DoesNotContain("app default 1.1x", AppSource("VideoMergerWindow.axaml.cs"));
    }

    [Fact]
    public void PreviewPopOutHasOneName()
    {
        string[] old = { "Detach Monitor", "Detach Preview Monitor", "Preview Detached", "Attach Monitor", "Attach Preview Monitor" };
        foreach (var (file, text) in AppUiSources())
            foreach (string label in old)
                Assert.False(text.Contains(label, StringComparison.Ordinal), $"{file} still says {label}");
        Assert.Contains("\"◳ Pop Out Preview\"", AppSource("PreviewDetachController.cs"));
    }

    [Fact]
    public void RemoteDesktopOverlayUsesPlainWords()
    {
        string xaml = AppSource("MainWindow.axaml");
        Assert.DoesNotContain("Text=\"RDP SESSION\"", xaml);
        Assert.Contains("Text=\"Remote Desktop: slow preview.", xaml);
    }

    [Fact]
    public void FreezePresetPulseUsesThemeColours()
    {
        string code = AppSource("GranularSpeedEditorWindow.axaml.cs");
        Assert.DoesNotContain("Color.FromRgb(120, 90, 26)", code);
        Assert.DoesNotContain("Color.FromRgb(250, 197, 22)", code);
        Assert.Contains("b.BorderBrush = Infrastructure.ThemeResources.Brush(this, \"AppWarningBrush\"", code);
    }

    [Fact]
    public void ToolTooltipsAreOneShortSentence()
    {
        string xaml = AppSource("MainWindow.axaml");
        Assert.DoesNotContain("come straight back", xaml);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(xaml, "ToolTip.Tip=\"Join videos into one. Your edits are kept.\"").Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(xaml, "ToolTip.Tip=\"Crop or resize. Your edits are kept.\"").Count);
    }
}
