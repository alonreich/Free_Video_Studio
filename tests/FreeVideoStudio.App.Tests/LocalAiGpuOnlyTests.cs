using System.IO;
using Avalonia;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class LocalAiGpuOnlyTests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(RepoRoot.SourcePath(new[] { "src", "FreeVideoStudio.App" }.Concat(parts).ToArray()));

    [Fact]
    public void ZoomStart_HidesTheFreePcChoice_WithoutAGraphicsCard()
    {
        var noGpu = new AiZoomStartOptions(false, false, true, null, "follow", "Sends 3 pictures", AiMode.OnlineOnly, HasWorkingKey: false, PcAiAvailable: false, PcAiReady: false);
        Assert.Equal(AiZoomStartChoice.FindForMe, AiZoomStartWindow.DefaultChoice(noGpu));
        var gpu = noGpu with { PcAiAvailable = true };
        Assert.Equal(AiZoomStartChoice.LocalSelect, AiZoomStartWindow.DefaultChoice(gpu));
        Assert.Contains("AiZoomModels.Visible(options.ModelChoice, cloudPossible, options.PcAiAvailable)", Src("Controls", "AiZoomStartWindow.cs"));
    }

    [Fact]
    public void ZoomStart_SaysTheFreePcChoiceNeedsADownloadFirst()
    {
        Assert.Contains("108 MB", AiZoomStartWindow.LocalSelectCost(false, "about 108 MB"));
        Assert.Equal(AiZoomStartWindow.FreeLine, AiZoomStartWindow.LocalSelectCost(true, "about 108 MB"));
        Assert.Contains("Download it once (about 108 MB)?", LocalAiDownloadWindow.Question(false, "about 108 MB"));
        Assert.Contains("damaged", LocalAiDownloadWindow.Question(true, ""));
    }

    [Fact]
    public void FreePcChoice_AsksToDownloadBeforeAnythingRuns()
    {
        string zoom = Src("GranularSpeedEditorWindow.AiZoom.cs");
        Assert.Contains("case AiZoomStartChoice.LocalSelect:\r\n                if (!await LocalAiDownloadWindow.EnsurePackAsync(this))".Replace("\r\n", zoom.Contains("\r\n") ? "\r\n" : "\n"), zoom);
        Assert.Contains("if (useLocalFree && !await LocalAiDownloadWindow.EnsurePackAsync(this)) return;", zoom);
        Assert.DoesNotContain("built-in basic tracker", zoom);
    }

    [Fact]
    public void ModeWindow_SavesWithoutDownloading_ThePcAiIsAskedForWhenFirstNeeded()
    {
        string src = Src("Controls", "AiModeWindow.cs");
        Assert.DoesNotContain("DownloadAsync", src);
        Assert.DoesNotContain("InstallPackAsync", src);
        Assert.Contains("_local.IsVisible = _pcAvailable;", src);
        Assert.Contains("_both.IsVisible = _pcAvailable;", src);
    }

    [Fact]
    public void SmartZoomWindows_OpenAtNinetyPercentOfTheOwner_AndRememberTheirSize()
    {
        Assert.Equal(new Size(1728, 972), OwnerSizedDialog.SizeFor(new Size(1920, 1080)));
        Assert.Equal(new Size(0, 0), OwnerSizedDialog.SizeFor(new Size(0, 0)));
        Assert.Contains("OwnerSizedDialog.Prepare(this, owner, BoundsKey)", Src("Controls", "AiSubjectPickerWindow.FrameView.cs"));
        Assert.Contains("OwnerSizedDialog.Prepare(this, owner, BoundsKey)", Src("Controls", "AiZoomPreviewModalWindow.cs"));
        Assert.Contains("firstSwitchFit: FitStepToOwnerFirstTime", Src("MusicWizardWindow.axaml.cs"));
        string wireup = Src("MainWindow.Wireup.cs");
        foreach (var key in new[] { "AiSubjectPickerBounds", "AiZoomPreviewBounds", "MusicWizardPartBounds", "MusicWizardReviewBounds" })
            Assert.Contains($"\"{key}\"", wireup);
    }
}
