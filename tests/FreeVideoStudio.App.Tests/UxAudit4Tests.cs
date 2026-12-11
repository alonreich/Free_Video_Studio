using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Infrastructure;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class UxAudit4Tests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot.Path, "src", "FreeVideoStudio.App" }.Concat(parts).ToArray()));

    private static IEnumerable<(string File, string Line)> UserFacingLines()
    {
        foreach (string file in RepoRoot.SourceFiles(".axaml").Concat(RepoRoot.SourceFiles(".cs")))
        {
            if (!file.Replace('\\', '/').Contains("/src/FreeVideoStudio.App/")) continue;
            foreach (string line in File.ReadLines(file))
            {
                if (line.Contains("RuntimeLog.", StringComparison.Ordinal)) continue;
                yield return (RepoRoot.Relative(file), line);
            }
        }
    }

    [AvaloniaFact]
    public void ErrorDialogKeepsTheTechnicalTextFoldedAway()
    {
        Assert.DoesNotContain("ROOT CAUSE", Src("Controls", "ErrorDialogWindow.axaml"));
        var dialog = new ErrorDialogWindow();
        dialog.SetDetail("System.IO.IOException: The process cannot access the file");
        dialog.Show();
        Assert.True(dialog.FindControl<Border>("DetailContainer")!.IsVisible);
        var expander = dialog.FindControl<Expander>("DetailExpander")!;
        Assert.Equal("Details", expander.Header);
        Assert.False(expander.IsExpanded);
        dialog.Close();
    }

    [AvaloniaFact]
    public async Task MergerClearAllIsOneUndoStep()
    {
        string root = Path.Combine(Path.GetTempPath(), "FvsUx4Clear_" + Guid.NewGuid().ToString("N"));
        using var isolation = LiveCaptureDriver.IsolateProgramData(root);
        var window = new VideoMergerWindow();
        try
        {
            string[] clips = { @"C:\c\a.mp4", @"C:\c\b.mp4", @"C:\c\c.mp4" };
            Assert.False(window.ClearQueueForTesting());
            foreach (string clip in clips) window.VideoQueue.Add(clip);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.ClearQueueForTesting());
            Assert.Empty(window.VideoQueue);
            await window.StepHistoryForTesting(undo: true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(clips, window.VideoQueue);
        }
        finally
        {
            window.IsSafeToClose = true;
            window.Close();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void MergerClearAllAndRemoveNeitherWarnNorClaimTheyAreFinal()
    {
        string xaml = Src("VideoMergerWindow.axaml");
        Assert.DoesNotContain("Cannot be undone", xaml);
        Assert.DoesNotContain("&#x26A0;", xaml);
        Assert.Contains("<Button Name=\"RemoveVideoButton\" Classes=\"Secondary\"", xaml);
        Assert.Contains("<Button Name=\"CtxRemoveButton\" Classes=\"Secondary\"", xaml);
        Assert.DoesNotContain("Classes.Add(\"Danger\")", Src("VideoMergerWindow.ClipActions.cs"));
        Assert.Contains("menuClearAll.Click += (s, e) => ClearQueue();", Src("VideoMergerWindow.axaml.cs"));
        Assert.False(SettingsViewModel.AsksWhenOn(nameof(AppSettings.ConfirmVideoMergerClearAll)));
    }

    [Fact]
    public void MergerMenusMatchTheEditor()
    {
        string xaml = Src("VideoMergerWindow.axaml");
        int help = xaml.IndexOf("<MenuItem Header=\"_Help\">", StringComparison.Ordinal);
        Assert.True(help > 0);
        Assert.True(xaml.IndexOf("Name=\"MenuAbout\"", StringComparison.Ordinal) > help);
        Assert.True(xaml.IndexOf("Name=\"MenuHelpTour\"", StringComparison.Ordinal) > help);
        Assert.DoesNotContain("advanced settings for video merging", xaml);
        Assert.Contains("FindControl<MenuItem>(\"MenuHelpTour\")", Src("VideoMergerWindow.axaml.cs"));
    }

    [Fact]
    public void BothWaysIntoTheCropToolShareTheNoMaskGuard()
    {
        string main = Src("MainWindow.axaml.cs");
        int switcher = main.IndexOf("private async Task SwitchToCompanionAppAsync", StringComparison.Ordinal);
        int guard = main.IndexOf("BlockCropToolsForNoMaskProfile()) return;", switcher, StringComparison.Ordinal);
        Assert.True(switcher > 0 && guard > switcher && guard - switcher < 400);
        Assert.DoesNotContain("BlockCropToolsForNoMaskProfile", Src("MainWindow.Wireup.cs"));
        Assert.Contains("Settings \\u203A Editing \\u203A Mask profile", main);
        Assert.DoesNotContain("Mask Overlay.", main);
        Assert.Contains("Text=\"Mask profile\"", Src("Controls", "SettingsWindow.axaml"));
        Assert.DoesNotContain("Settings > AI Tracking", Src("ErrorReporter.cs"));
    }

    [Fact]
    public void OpeningAToolNeverAsksBecauseTheEditIsSaved()
    {
        string main = Src("MainWindow.axaml.cs");
        int start = main.IndexOf("private Task<bool> ConfirmToolSwitchAsync", StringComparison.Ordinal);
        int end = main.IndexOf("private async Task SwitchToCompanionAppAsync", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        string body = main[start..end];
        Assert.DoesNotContain("AskAsync", body);
        Assert.DoesNotContain("Leaving the editor", main);
        Assert.False(SettingsViewModel.AsksWhenOn(nameof(AppSettings.ConfirmMainAppSwitchTool)));
        Assert.True(SettingsViewModel.AsksWhenOn(nameof(AppSettings.ConfirmMainAppCancel)));
    }

    [Theory]
    [InlineData("GRANULAR SPEED")]
    [InlineData("Granular Speed Editor\"")]
    [InlineData("Granular Edit")]
    [InlineData("granular edits on")]
    [InlineData("Crop Tools\"")]
    [InlineData("CROP SETTINGS")]
    [InlineData("Header=\"Crop Settings\"")]
    [InlineData("Click here to")]
    [InlineData("Please wait while processing")]
    public void OldToolNamesAndFillerAreGoneFromTheScreens(string phrase)
    {
        var hits = UserFacingLines().Where(x => x.Line.Contains(phrase, StringComparison.Ordinal))
            .Select(x => x.File).Distinct().ToList();
        Assert.True(hits.Count == 0, phrase + " is still shown in: " + string.Join(", ", hits));
    }

    [Fact]
    public void LoadingCardsHaveNoFillerLine()
    {
        var hits = RepoRoot.SourceFiles(".axaml").Where(f => File.ReadAllText(f).Contains("Please wait a moment.", StringComparison.Ordinal))
            .Select(RepoRoot.Relative).ToList();
        Assert.True(hits.Count == 0, "Filler line still in: " + string.Join(", ", hits));
    }

    [Fact]
    public void ToolButtonsUseTheWindowNames()
    {
        Assert.Contains("Content=\"CROP TOOL\"", Src("MainWindow.axaml"));
        Assert.Contains("Header=\"Crop Tool\"", Src("MainWindow.axaml"));
        Assert.Contains("Content=\"SPEED EDITOR\"", Src("MainWindow.axaml"));
        Assert.Contains("Content=\"SPEED EDITOR\"", Src("VideoMergerWindow.axaml"));
        Assert.Contains("Title=\"Free Video Studio - Crop Tool\"", Src("CropToolWindow.axaml"));
        Assert.Contains("Title=\"Free Video Studio - Speed Editor\"", Src("GranularSpeedEditorWindow.axaml"));
    }

    [Fact]
    public void KillTrackerSwitchIsReadableAndNotASecondMainButton()
    {
        string xaml = Src("MainWindow.axaml");
        int overlay = xaml.IndexOf("Name=\"UploadOverlay\"", StringComparison.Ordinal);
        int end = xaml.IndexOf("Name=\"TimelineOverlay\"", StringComparison.Ordinal);
        string start = xaml[overlay..end];
        Assert.Equal(1, Regex.Matches(start, "Classes=\"Primary").Count);
        Assert.Contains("Name=\"CenterUploadButton\" Classes=\"Primary\"", start);
        Assert.Contains("toggle.Opacity = 1.0;", Src("MainWindow.QuickStart.cs"));
    }

    [Fact]
    public void OpenVideoAndExportHaveShortcuts()
    {
        string keys = Src("MainWindow.Shortcuts.cs");
        Assert.Contains("e.Key == Key.O && !shift", keys);
        Assert.Contains("OnUploadVideoClicked(this, new RoutedEventArgs());", keys);
        Assert.Contains("e.Key == Key.E && !shift", keys);
        Assert.Contains("case Key.O when e.KeyModifiers.HasFlag(KeyModifiers.Shift):", keys);
        string sheet = Src("Services", "KeyboardShortcutService.cs");
        Assert.Contains("Row(\"Ctrl + O\", \"Open a video\");", sheet);
        Assert.Contains("Row(\"Ctrl + E\", \"Export the video\");", sheet);
        Assert.Contains("Row(\"Ctrl + Shift + O\", \"Open a project\");", sheet);
    }

    [Fact]
    public void AiSettingsHaveOneStatusAndOneMainButtonAtTheTop()
    {
        string xaml = Src("Controls", "SettingsWindow.axaml");
        int tab = xaml.IndexOf("Name=\"AiFeaturesTab\"", StringComparison.Ordinal);
        int features = xaml.IndexOf("Text=\"Features\"", tab, StringComparison.Ordinal);
        string top = xaml[tab..features];
        Assert.Equal(1, Regex.Matches(top, "Classes=\"Primary").Count);
        Assert.DoesNotContain("Text=\"Your AI\"", xaml);
        Assert.Contains("Content=\"Change mode…\"", top);
        Assert.Equal(0, Regex.Matches(xaml, "Content=\"Change…\"").Count);
        Assert.Contains("<Button Name=\"AiChatGptSignInBtn\" Classes=\"Secondary\"", xaml);
    }

    [Fact]
    public void ThingsSavedAtOnceSaySoWhenTheyHappen()
    {
        Assert.Equal("Google key saved. CANCEL does not undo this.", SettingsWindow.SavedAtOnceText("Google key saved."));
        string tracking = Src("Controls", "SettingsWindow.AiTracking.cs");
        Assert.Contains("NoteSavedAtOnce($\"{VendorLabel(vendor)} key saved.\");", tracking);
        Assert.Contains("NoteSavedAtOnce(\"ChatGPT sign-in saved.\");", tracking);
        Assert.Contains("NoteSavedAtOnce($\"{label} key removed.\");", tracking);
        Assert.Contains("NoteSavedAtOnce(\"AI mode saved.\");", tracking);
        Assert.Contains("NoteSavedAtOnce(\"AI choice saved.\")", Src("Controls", "SettingsWindow.AiStatus.cs"));
    }

    [Fact]
    public void SizeAndQualityLabelsMatchOnBothScreens()
    {
        foreach (string file in new[] { "MainWindow.axaml", "VideoMergerWindow.axaml" })
        {
            string xaml = Src(file);
            Assert.Contains("Text=\"QUALITY\"", xaml);
            Assert.Contains("Text=\"FILE SIZE\"", xaml);
            Assert.DoesNotContain("Text=\" SET THUMBNAIL \"", xaml);
        }
    }

    [Theory]
    [InlineData("MainWindow.axaml")]
    [InlineData("VideoMergerWindow.axaml")]
    [InlineData("CropToolWindow.axaml")]
    public void TheTimelineIsOneTabStop(string file)
    {
        string xaml = Src(file);
        var slider = Regex.Match(xaml, "<Slider[^>]*Name=\"TimelineSlider\"[^>]*>").Value;
        Assert.Contains("KeyboardNavigation.IsTabStop=\"False\"", slider);
        Assert.Contains("AutomationProperties.Name=\"Timeline position\"", slider);
        var seek = Regex.Match(xaml, "<Canvas[^>]*Classes=\"TimelineSeekSurface\"[^>]*>").Value;
        Assert.Contains("KeyboardNavigation.IsTabStop=\"True\"", seek);
        Assert.Contains("AutomationProperties.Name=\"Timeline\"", seek);
        Assert.DoesNotContain("timeline scrub slider", xaml);
    }

    [Fact]
    public void CropDeleteDoesNotClaimItIsFinal()
    {
        string xaml = Src("CropToolWindow.axaml");
        Assert.DoesNotContain("Delete this layer? This cannot be undone.", xaml);
        Assert.Contains("Delete this layer? UNDO brings it back.", xaml);
        Assert.DoesNotContain("Undo your last mistake.", xaml);
        Assert.Contains("Text=\"Working…\"", xaml);
    }

    [Fact]
    public void RemoteDesktopWarningIsASmallBadgeWithTheFixFirst()
    {
        string xaml = Src("MainWindow.axaml");
        var overlay = Regex.Match(xaml, "<TextBlock Name=\"RdpWarningOverlay\"[^>]*>").Value;
        Assert.Contains("FontSize=\"{DynamicResource AppFontSize12}\"", overlay);
        Assert.Contains("Background=\"{DynamicResource AppOverlayBrush}\"", overlay);
        Assert.DoesNotContain("AppFontSize28", overlay);
        int fix = xaml.IndexOf("Name=\"RdpFixButton\"", StringComparison.Ordinal);
        int byHand = xaml.IndexOf("Header=\"Do it by hand\"", StringComparison.Ordinal);
        int steps = xaml.IndexOf("1. Click Start", StringComparison.Ordinal);
        Assert.True(fix > 0 && fix < byHand && byHand < steps);
    }
}
