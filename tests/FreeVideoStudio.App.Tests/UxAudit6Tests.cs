using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.Core.Editing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class UxAudit6Tests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot.Path, "src", "FreeVideoStudio.App" }.Concat(parts).ToArray()));

    private static GranularEditSession EditOf(GranularSpeedEditorWindow window) =>
        (GranularEditSession)typeof(GranularSpeedEditorWindow).GetField("_edit", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;

    private static async Task WaitUntil(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25);
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task SpeedEditorWindowCloseAsksBeforeDiscardingChanges()
    {
        var window = new GranularSpeedEditorWindow();
        int asked = 0;
        bool answer = false;
        window.DiscardOnCloseDecisionSeam = () => { asked++; return Task.FromResult(answer); };
        window.Show();
        EditOf(window).PendingStartMs = 100;
        window.Close();
        await WaitUntil(() => asked == 1);
        Assert.Equal(1, asked);
        Assert.True(window.IsVisible);
        answer = true;
        window.Close();
        await WaitUntil(() => !window.IsVisible);
        Assert.Equal(2, asked);
        Assert.False(window.IsVisible);
        Assert.False(window.Accepted);
    }

    [AvaloniaFact]
    public async Task SpeedEditorWithoutChangesClosesWithoutAsking()
    {
        var window = new GranularSpeedEditorWindow();
        int asked = 0;
        window.DiscardOnCloseDecisionSeam = () => { asked++; return Task.FromResult(false); };
        window.Show();
        window.Close();
        await WaitUntil(() => !window.IsVisible);
        Assert.Equal(0, asked);
        Assert.False(window.IsVisible);
    }

    [Fact]
    public void SpeedEditorDiscardPromptUsesTheCancelWording()
    {
        Assert.Equal("Discard your speed changes?", GranularSpeedEditorWindow.DiscardOnCloseTitle);
        string code = Src("GranularSpeedEditorWindow.axaml.cs");
        Assert.Contains("\"DISCARD CHANGES\", \"KEEP EDITING\", destructive: true", code);
    }

    [Fact]
    public void FinishedScreenNamesWhatEachNextStepDoes()
    {
        string xaml = Src("Controls", "FinishedDialogWindow.axaml");
        Assert.Contains("Content=\"OPEN FOLDER &amp; CLOSE\"", xaml);
        Assert.Contains("then close the app", xaml);
        Assert.Contains("Content=\"OPEN VIDEO\"", xaml);
        Assert.DoesNotContain("NEW FILE", xaml);
        Assert.DoesNotContain("Cursor=\"SizeAll\"", xaml);
        Assert.DoesNotContain("Start a New File", Src("Controls", "FinishedDialogWindow.axaml.cs"));
    }

    [AvaloniaFact]
    public void ExportWarningShowsOnTheFinishedScreen()
    {
        string export = Src("MainWindow.Export.cs");
        Assert.DoesNotContain("Thumbnail not created", export);
        Assert.Contains("dlg.SetExportWarning(result.Warning)", export);
        var dialog = new FinishedDialogWindow();
        dialog.SetExportWarning("The preview thumbnail could not be created.");
        var status = dialog.FindControl<TextBlock>("ShareStatusText")!;
        Assert.True(status.IsVisible);
        Assert.Contains("thumbnail", status.Text);
    }

    [Fact]
    public void ExportErrorsSayWhatToDoNext()
    {
        Assert.Contains("OPEN VIDEO", MainWindow.UnreadableVideoMessage);
        Assert.Contains("EXPORT again", MainWindow.ExportFailedMessage);
        string export = Src("MainWindow.Export.cs");
        Assert.DoesNotContain("Please reload the video", export);
        Assert.DoesNotContain("\"The video could not be exported.\"", export);
    }

    [Fact]
    public void AiAndMaskMessagesHideRawExceptionText()
    {
        Assert.DoesNotContain("could not follow the target:\\n{ex.Message}", Src("GranularSpeedEditorWindow.AiZoom.cs"));
        Assert.DoesNotContain("$\"{ex.Message}\\n\\nRetry this block", Src("GranularSpeedEditorWindow.AiZoom.cs"));
        Assert.DoesNotContain("could not finish:\\n\\n{ex.Message}", Src("GranularSpeedEditorWindow.AiCommentary.cs"));
        string mask = Src("Infrastructure", "MaskOverlayManager.cs");
        Assert.DoesNotContain("could not be read: {ex.Message}", mask);
        Assert.DoesNotContain("could not be applied: {ex.Message}", mask);
    }

    [Fact]
    public void SettingsBackupPairUsesOneVerbPair()
    {
        string main = Src("MainWindow.axaml");
        string settings = Src("Controls", "SettingsWindow.axaml");
        Assert.Contains("Header=\"Back Up Settings...\"", main);
        Assert.Contains("Header=\"Restore Settings...\"", main);
        Assert.Contains("Content=\"Back Up Settings…\"", settings);
        Assert.Contains("Content=\"Restore Settings…\"", settings);
        Assert.DoesNotContain("Import Settings", main + settings);
        Assert.DoesNotContain("Backup Settings", main + settings);
    }

    [Fact]
    public void FileMenuOffersExportWithItsShortcut()
    {
        string main = Src("MainWindow.axaml");
        Assert.Matches(new Regex("Name=\"MenuExportVideo\" Header=\"_Export Video...\" InputGesture=\"Ctrl\\+E\" IsEnabled=\"\\{Binding #ProcessButton.IsEnabled\\}\""), main);
        Assert.Contains("Click=\"OnMenuExportVideoClick\"", main);
        Assert.Contains("StartExportFromCommand(\"Ctrl+E\")", Src("MainWindow.Shortcuts.cs"));
    }

    [Fact]
    public void MaskHintWrapsInsteadOfBeingCut()
    {
        var hint = Regex.Match(Src("MainWindow.axaml"), "<TextBlock Name=\"HudToggleHint\"[^>]*>").Value;
        Assert.Contains("TextWrapping=\"Wrap\"", hint);
        Assert.DoesNotContain("TextTrimming", hint);
    }

    [Fact]
    public void CropZoomButtonsHaveSpokenNames()
    {
        string crop = Src("CropToolWindow.axaml");
        Assert.Contains("Name=\"ZoomInButton\" Classes=\"Secondary\" Content=\"+\" AutomationProperties.Name=\"Zoom in\"", crop);
        Assert.Contains("AutomationProperties.Name=\"Zoom out\"", crop);
    }

    [Fact]
    public void ExportGraphAndMemeFrameFollowTheTheme()
    {
        string phase = Src("Controls", "PhaseOverlayControl.axaml.cs");
        string graph = phase[phase.IndexOf("public class HardwareGraphControl", StringComparison.Ordinal)..];
        Assert.DoesNotContain("\"Segoe UI\"", graph);
        Assert.DoesNotContain("Brushes.White", graph);
        foreach (string token in new[] { "AppOverlayBrush", "AppOnOverlayTextBrush", "AppInfoBrush", "AppDangerBrush", "AppSuccessBrush" })
            Assert.Contains($"Token(\"{token}\"", graph);
        string meme = Src("Controls", "MemePlacementPreview.cs");
        Assert.DoesNotContain("Color.FromRgb(28, 32, 40)", meme);
        Assert.Contains("GetResourceObservable(\"AppVideoSurfaceBrush\")", meme);
    }
}
