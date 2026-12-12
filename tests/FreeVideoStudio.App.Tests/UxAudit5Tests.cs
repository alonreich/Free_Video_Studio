using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class UxAudit5Tests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot.Path, "src", "FreeVideoStudio.App" }.Concat(parts).ToArray()));

    [AvaloniaFact]
    public void Notices_AreSolidCards_WithThemeText_AccentStripe_AndIcon()
    {
        var w = new Window { Width = 900, Height = 600, Content = new Grid() };
        NameScope.SetNameScope(w, new NameScope());
        w.Show();
        Dispatcher.UIThread.RunJobs();
        FloatingNotice.Success(w, "Music removed.");
        Dispatcher.UIThread.RunJobs();

        var pill = w.GetVisualDescendants().OfType<Border>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Music removed.");
        var surface = (ISolidColorBrush)Infrastructure.ThemeResources.Brush(w, "AppSurfaceBrush", new SolidColorBrush(Color.Parse("#1e293b")));
        Assert.Equal(surface.Color, ((ISolidColorBrush)pill.Background!).Color);
        Assert.Equal(255, ((ISolidColorBrush)pill.Background!).Color.A);
        Assert.Equal(4, pill.BorderThickness.Left);
        var texts = pill.GetVisualDescendants().OfType<TextBlock>().ToList();
        Assert.Contains(texts, t => t.Text == FloatingNotice.IconFor(NoticeKind.Success));
        var label = texts.Single(t => t.Text == "Music removed.");
        var ink = (ISolidColorBrush)Infrastructure.ThemeResources.Brush(w, "AppTextPrimaryBrush", Brushes.White);
        Assert.Equal(ink.Color, ((ISolidColorBrush)label.Foreground!).Color);
        FloatingNotice.Clear(w);
        w.Close();
    }

    [Fact]
    public void EachKindHasItsOwnIcon_AndOnlyErrorsWaitForTheNextAction()
    {
        var kinds = new[] { NoticeKind.Success, NoticeKind.Info, NoticeKind.Warning, NoticeKind.Error };
        Assert.Equal(4, kinds.Select(FloatingNotice.IconFor).Distinct().Count());
        Assert.True(FloatingNotice.StaysUntilInput(NoticeKind.Error));
        Assert.False(FloatingNotice.StaysUntilInput(NoticeKind.Warning));
        Assert.False(FloatingNotice.StaysUntilInput(NoticeKind.Success));
    }

    [Fact]
    public void CalmNoticesStayThreeSeconds_AndFadeInPlace_UnderTheMenuBar()
    {
        Assert.True(FloatingNotice.HoldMsFor(NoticeKind.Success, "Done") >= 3000);
        Assert.True(FloatingNotice.HoldMsFor(NoticeKind.Info, "Done") >= 3000);
        Assert.Equal(0, FloatingNotice.FadeRise);
        var tops = FloatingNotice.StackTops(new[] { 40.0 }, 800);
        Assert.True(tops[0] <= 80, "notices sit near the top, away from the timeline");
    }

    [Fact]
    public void EditorNotices_SayWhatHappened_InTheRightColour()
    {
        string all = string.Join("\n", new[] { "MainWindow.axaml.cs", "MainWindow.Canvas.cs", "MainWindow.Export.cs", "MainWindow.Shortcuts.cs",
            "MainWindow.Wireup.cs", "MainWindow.Restore.cs", "MainWindow.Project.cs", "MainWindow.ToolReturn.cs" }.Select(f => Src(f)));
        Assert.Contains("ShowTacticalFeedback(string text, Controls.NoticeKind kind = Controls.NoticeKind.Info)", all);
        foreach (string gone in new[] { "\"🏁", "$\"🏁", "📸", "Load a video first!", "No valid video loaded to process!", "RDP policy updated!", "⚠ START", "⚠ END" })
            Assert.DoesNotContain(gone, all);
        Assert.Contains("\"Export complete.\"", all);
        Assert.Matches(new Regex(@"""Export failed\."", Controls\.NoticeKind\.Error\)"), all);
        Assert.Matches(new Regex(@"""Music removed\. Ctrl\+Z brings it back\."", Controls\.NoticeKind\.Success\)"), all);
        Assert.Matches(new Regex(@"""START must be before END\."", Controls\.NoticeKind\.Warning\)"), all);
        Assert.Contains("Start set at", all);
        Assert.Contains("End set at", all);
    }

    [Fact]
    public void ZoomStyleBox_IsSolid_Readable_AndPlainWorded()
    {
        string x = Src("GranularSpeedEditorWindow.axaml");
        int start = x.IndexOf("<Border Name=\"ZoomStylePanel\"", StringComparison.Ordinal);
        int end = x.IndexOf("<Border Name=\"ZoomApplyBusyOverlay\"", StringComparison.Ordinal);
        string panel = x[start..end];
        Assert.Contains("Background=\"{DynamicResource AppSurfaceBrush}\"", panel);
        Assert.DoesNotContain("AppOnOverlayTextBrush", panel);
        Assert.DoesNotContain("AppOnOverlayMutedTextBrush", panel);
        Assert.DoesNotContain("AppFontSize9}", panel);
        Assert.DoesNotContain("AppFontSize10}", panel);
        Assert.Contains("Text=\"ZOOM STYLE\"", panel);
        Assert.Contains("Text=\"Snap\"", panel);
        Assert.Contains("Text=\"Glide\"", panel);
        Assert.Contains("Name=\"InstantZoomCheck\"", panel);
        Assert.Contains("Name=\"SlowZoomCheck\"", panel);
        Assert.Contains("Name=\"ZoomGlideWarningText\"", panel);
    }

    [Fact]
    public void StylePreview_SnapJumps_GlideEasesIn()
    {
        var snapMid = GranularSpeedEditorWindow.StylePreviewFrame(1920, 1080, 400, 200, 960, 540, 0.5, glide: false);
        Assert.Equal((400, 200, 960, 540), snapMid);
        Assert.Equal((0, 0, 1920, 1080), GranularSpeedEditorWindow.StylePreviewFrame(1920, 1080, 400, 200, 960, 540, 0, glide: true));
        var glideMid = GranularSpeedEditorWindow.StylePreviewFrame(1920, 1080, 400, 200, 960, 540, 0.5, glide: true);
        Assert.InRange(glideMid.W, 961, 1919);
        Assert.Equal((400, 200, 960, 540), GranularSpeedEditorWindow.StylePreviewFrame(1920, 1080, 400, 200, 960, 540, 1, glide: true));
        string hints = Src("GranularSpeedEditorWindow.ZoomStyleHints.cs");
        Assert.Contains("card.PointerEntered", hints);
        Assert.Contains("card.GotFocus", hints);
        Assert.Contains("WireZoomStyleHints();", Src("GranularSpeedEditorWindow.axaml.cs"));
    }

    [Fact]
    public void GlideWarning_NamesTheSideThatSnaps()
    {
        static GranularSpeedBuilder.SlowZoomGlideAvailability A(bool slow, bool inOk, bool outOk) =>
            new(true, slow, inOk, outOk, 0.5, 0.5, inOk ? 1 : 0.2, outOk ? 1 : 0.2, false, false, 1, 3);
        Assert.Null(GranularSpeedEditorWindow.GlideWarningFor(A(true, true, true)));
        Assert.Null(GranularSpeedEditorWindow.GlideWarningFor(A(false, false, false)));
        Assert.Contains("before", GranularSpeedEditorWindow.GlideWarningFor(A(true, false, true)));
        Assert.Contains("after", GranularSpeedEditorWindow.GlideWarningFor(A(true, true, false)));
        Assert.Contains("both sides", GranularSpeedEditorWindow.GlideWarningFor(A(true, false, false)));
        Assert.Contains("UpdateZoomGlideWarning();", Src("GranularSpeedEditorWindow.axaml.cs"));
    }
}
