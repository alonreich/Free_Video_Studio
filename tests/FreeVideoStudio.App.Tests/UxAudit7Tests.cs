using System.Net.Http;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using FreeVideoStudio.App.Controls;
using Xunit;
using Answer = FreeVideoStudio.App.Controls.ConfirmDialogWindow.ConfirmDialogResult;

namespace FreeVideoStudio.App.Tests;

public class UxAudit7Tests
{
    private static string AppFile(string relative) =>
        File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", relative));

    [Theory]
    [InlineData(Answer.Yes, 3, "Continue")]
    [InlineData(Answer.Alt, 3, "StartFresh")]
    [InlineData(Answer.No, 3, "Later")]
    [InlineData(Answer.Cancelled, 3, "Later")]
    [InlineData(Answer.Yes, 0, "StartFresh")]
    [InlineData(Answer.Cancelled, 0, "Later")]
    public void MergerRestoreOnlyClearsOnAnExplicitChoice(Answer answer, int kept, string expected)
    {
        Assert.Equal(expected, VideoMergerWindow.RestoreDecisionFor(answer, kept).ToString());
    }

    [AvaloniaFact]
    public void SingleButtonDialogHidesTheSecondButtonAndEscPressesTheOnlyOne()
    {
        var dlg = new ConfirmDialogWindow();
        dlg.ShowSingleButton("OK");
        var yes = dlg.FindControl<Button>("YesBtn")!;
        var no = dlg.FindControl<Button>("NoBtn")!;
        Assert.Equal("OK", yes.Content);
        Assert.True(yes.IsCancel);
        Assert.False(no.IsVisible);
        Assert.False(no.IsCancel);
    }

    [Fact]
    public void MergerRestoreNoLongerOffersTwoButtonsThatDoTheSame()
    {
        string code = AppFile("VideoMergerWindow.Session.cs");
        Assert.DoesNotContain("SetButtonText(\"OK\", \"CLOSE\")", code);
        Assert.Contains("\"DECIDE LATER\", \"START FRESH\"", code);
    }

    [Fact]
    public void OnlineAiFailureShowsPlainWords()
    {
        string text = GranularSpeedEditorWindow.OnlineAiUnreachableMessage("Gemini", new HttpRequestException("System.Net.Sockets.SocketException (10060): boom"));
        Assert.StartsWith("Gemini could not be reached.", text);
        Assert.DoesNotContain("boom", text);
        Assert.DoesNotContain("Exception", text);
    }

    [Theory]
    [InlineData("GranularSpeedEditorWindow.AiZoom.cs", "{ex.Message}\\n")]
    [InlineData("GranularSpeedEditorWindow.AiZoom.cs", "Cloud Subject Discovery Failed")]
    [InlineData("GranularSpeedEditorWindow.AiZoom.cs", "Cloud Discovery Unavailable")]
    [InlineData("GranularSpeedEditorWindow.AiZoom.cs", "\"Cloud AI Unavailable\"")]
    [InlineData("MemeCatalog.cs", "could not be completed: {ex.Message}")]
    [InlineData("Controls/CloudSyncProgressWindow.axaml.cs", "stopped unexpectedly: {ex.Message}")]
    public void NoRawErrorTextOrOldFailureTitles(string file, string banned)
    {
        Assert.DoesNotContain(banned, AppFile(file));
    }

    [Fact]
    public void OnlineAiFailureKeepsRetryAsTheFirstChoiceInEveryMode()
    {
        string code = AppFile("GranularSpeedEditorWindow.AiZoom.cs");
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(code, "\"RETRY\"").Count);
        Assert.DoesNotContain("if (hybridChoice == ConfirmDialogWindow.ConfirmDialogResult.Alt) continue;", code);
    }

    [Fact]
    public void AiEnginesHaveOneNameEach()
    {
        string dir = Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App");
        foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".cs") || f.EndsWith(".axaml")) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)))
        {
            string text = File.ReadAllText(file);
            Assert.False(text.Contains("Local AI Model"), file);
            Assert.False(text.Contains("Cloud AI Model"), file);
        }
        Assert.Contains("Content=\"AI Kill Tracker\"", AppFile("Controls/SettingsWindow.axaml"));
        Assert.DoesNotContain("Mark my kills.", AppFile("MainWindow.axaml"));
    }

    [Theory]
    [InlineData("GranularSpeedEditorWindow.axaml", "Name=\"AiTrackingDiscardBtn\" Classes=\"Danger\" Content=\"DISCARD\"")]
    [InlineData("GranularSpeedEditorWindow.axaml", "Name=\"AiTrackingAcceptBtn\" Classes=\"Success\" Content=\"KEEP\"")]
    [InlineData("Controls/ErrorDialogWindow.axaml", "Content=\"OK\"")]
    [InlineData("Controls/AiSubjectPickerWindow.axaml", "Content=\"CANCEL\"")]
    [InlineData("Controls/EditCaptionDialogWindow.axaml", "Name=\"SaveBtn\" Content=\"✓ SAVE\"")]
    [InlineData("Controls/SettingsWindow.axaml.cs", "SetButtonText(\"Save changes\", \"Back to editing\", \"Discard changes\")")]
    public void ButtonsUseOneCaseAndOneWord(string file, string expected)
    {
        Assert.Contains(expected, AppFile(file));
    }

    [Theory]
    [InlineData("VoiceOverWindow.axaml")]
    [InlineData("VoiceOverWindow.Apply.cs")]
    [InlineData("VoiceOverWindow.axaml.cs")]
    [InlineData("VoiceOverWindow.RecordingState.cs")]
    [InlineData("MainWindow.VoiceTiming.cs")]
    public void VoiceOverIsSpelledOneWay(string file)
    {
        string text = AppFile(file);
        Assert.DoesNotContain("voice-over", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"Voiceover", text);
        Assert.DoesNotContain(" voiceover ", text);
    }

    [Fact]
    public void VoiceOverWindowTitleMatchesTheButton()
    {
        Assert.Contains("Title=\"Voice Over Studio\"", AppFile("VoiceOverWindow.axaml"));
    }

    [Theory]
    [InlineData("Controls/VideoBrowserWindow.Table.cs")]
    [InlineData("Controls/VideoBrowserWindow.Places.cs")]
    public void VideoBrowserTextFollowsTheTextSizeSetting(string file)
    {
        string code = AppFile(file);
        Assert.DoesNotMatch(@"FontSize = \d", code);
        Assert.Contains("ScaledFontSize(", code);
    }

    [Fact]
    public void ManySpeedChangesWarningIsPlain()
    {
        string text = MainWindow.HighSegmentExportMessage(42);
        Assert.Contains("42 speed changes", text);
        Assert.DoesNotContain("encoder", text);
        Assert.DoesNotContain("stream", text);
    }

    [Fact]
    public void TransportTooltipsShowTheCurrentKey()
    {
        Assert.Equal(new[] { "MarkEndButton", "MarkStartButton", "PlayPauseButton" }, MainWindow.TransportTips.Keys.OrderBy(k => k));
        string tip = MainWindow.WithShortcut(MainWindow.TransportTips["MarkStartButton"], Key.I);
        Assert.EndsWith("Shortcut: " + FreeVideoStudio.App.Services.KeyboardShortcutService.PrettyKey(Key.I), tip);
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
    [InlineData("AppVoiceOverButtonGradient")]
    [InlineData("AppVoiceOverButtonHoverGradient")]
    public void VoiceOverButtonTextIsReadableInBothThemes(string key)
    {
        var app = new AvaloniaApp();
        app.Initialize();
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Assert.True(app.Resources.TryGetResource("AppOnAccentTextBrush", theme, out object? fg));
            Assert.True(app.Resources.TryGetResource(key, theme, out object? bg), key);
            var text = Assert.IsAssignableFrom<ISolidColorBrush>(fg).Color;
            foreach (var stop in Assert.IsAssignableFrom<ILinearGradientBrush>(bg).GradientStops.Where(s => s.Offset >= 0.18))
                Assert.True(Contrast(text, stop.Color) >= 4.5, $"{key} stop {stop.Offset} in {theme}");
        }
    }
}
