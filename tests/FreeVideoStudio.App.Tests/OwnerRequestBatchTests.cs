using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class OwnerRequestBatchTests
{
    private static readonly Rect Bounds = new(0, 0, 1000, 500);

    [Fact]
    public void ZoomBoxSnap_PullsANearlyCentredBoxOntoTheCentre()
    {
        var box = new Rect(500 - 100 + 6, 250 - 50 - 5, 200, 100);
        var r = ZoomBoxSnap.Snap(box, Bounds, allowSnap: true);
        Assert.Equal(400, r.Box.X, 6);
        Assert.Equal(200, r.Box.Y, 6);
        Assert.Equal(ZoomGuideState.Snapped, r.Vertical);
        Assert.Equal(ZoomGuideState.Snapped, r.Horizontal);
    }

    [Fact]
    public void ZoomBoxSnap_SnapsOneAxisAndOnlyHintsTheOther()
    {
        var box = new Rect(400 + 5, 200 + 20, 200, 100);
        var r = ZoomBoxSnap.Snap(box, Bounds, allowSnap: true);
        Assert.Equal(400, r.Box.X, 6);
        Assert.Equal(220, r.Box.Y, 6);
        Assert.Equal(ZoomGuideState.Snapped, r.Vertical);
        Assert.Equal(ZoomGuideState.Near, r.Horizontal);
    }

    [Fact]
    public void ZoomBoxSnap_LeavesAFarBoxAlone_AndDoesNotSnapWhenSnappingIsOff()
    {
        var far = new Rect(50, 40, 200, 100);
        var r = ZoomBoxSnap.Snap(far, Bounds, allowSnap: true);
        Assert.Equal(far, r.Box);
        Assert.Equal(ZoomGuideState.Hidden, r.Vertical);
        Assert.Equal(ZoomGuideState.Hidden, r.Horizontal);

        var near = new Rect(404, 203, 200, 100);
        var resize = ZoomBoxSnap.Snap(near, Bounds, allowSnap: false);
        Assert.Equal(near, resize.Box);
        Assert.Equal(ZoomGuideState.Near, resize.Vertical);
    }

    [Fact]
    public void PickerFrameZoom_KeepsThePictureCoveringTheViewAndMapsBackToTheWholeFrame()
    {
        var (vw, vh) = AiSubjectPickerWindow.ViewportSize(400, 600, 16.0 / 9.0);
        Assert.Equal(400, vw, 6);
        Assert.Equal(225, vh, 6);
        var (l, cx, cy) = AiSubjectPickerWindow.ComputeLayout(vw, vh, 16.0 / 9.0, AiSubjectPickerWindow.DefaultFrameZoom, 0.5, 0.5);
        Assert.Equal(0.5, cx, 6);
        Assert.Equal(0.5, cy, 6);
        Assert.Equal(vw * 1.7, l.Width, 6);
        Assert.Equal(0.5, (vw / 2 - l.OffsetX) / l.Width, 6);
        var (edge, ecx, _) = AiSubjectPickerWindow.ComputeLayout(vw, vh, 16.0 / 9.0, 1.7, 0.0, 0.5);
        Assert.True(edge.OffsetX <= 1e-9 && ecx > 0);
        var (whole, _, _) = AiSubjectPickerWindow.ComputeLayout(vw, vh, 16.0 / 9.0, 1.0, 0.9, 0.9);
        Assert.Equal(0, whole.OffsetX, 6);
        Assert.Equal(0, whole.OffsetY, 6);
    }

    [Fact]
    public void PickerPortraitView_UsesTheExportsTwoByThreeGameplayArea()
    {
        Assert.Equal(2.0 / 3.0, AiSubjectPickerWindow.PortraitViewAspect, 9);
        Assert.Equal(1.0, AiSubjectPickerWindow.MinFrameZoom(false, 16.0 / 9.0), 9);
        Assert.Equal(0.375, AiSubjectPickerWindow.MinFrameZoom(true, 16.0 / 9.0), 9);
        var (vw, vh) = AiSubjectPickerWindow.ViewportSize(400, 600, AiSubjectPickerWindow.PortraitViewAspect);
        Assert.Equal(400, vw, 6);
        Assert.Equal(600, vh, 6);
        var (l, _, _) = AiSubjectPickerWindow.ComputeLayout(vw, vh, 16.0 / 9.0, 1.0, 0.5, 0.5);
        Assert.Equal(720.0 / 1920.0, vw / l.Width, 6);
    }

    [Fact]
    public void FinalShotBox_MatchesTheExportCropAroundTheTarget()
    {
        var land = AiSubjectPickerWindow.FinalShotRect(0.5, 0.5, 2.0, portrait: false, 16.0 / 9.0);
        Assert.Equal(0.5, land.W, 9);
        Assert.Equal(0.5, land.H, 9);
        Assert.Equal(0.25, land.X, 9);
        Assert.Equal(0.5 - FreeVideoStudio.Core.Media.AiTrajectorySmoother.PreferredTargetY * 0.5, land.Y, 9);
        var edge = AiSubjectPickerWindow.FinalShotRect(0.02, 0.98, 2.0, portrait: false, 16.0 / 9.0);
        Assert.Equal(0, edge.X, 9);
        Assert.Equal(0.5, edge.Y, 9);
        var tall = AiSubjectPickerWindow.FinalShotRect(0.5, 0.5, 1.95, portrait: true, 16.0 / 9.0);
        Assert.Equal(1 / 1.95, tall.H, 9);
        Assert.Equal(tall.H * (2.0 / 3.0) / (16.0 / 9.0), tall.W, 9);
        Assert.Equal(0.5, tall.X + tall.W / 2, 9);
    }

    [Fact]
    public void EffectiveZoom_BothFollowTheSlider_PortraitUpToSixTimes()
    {
        double Eff(double s, bool p) => FreeVideoStudio.Core.Media.AiTrajectorySmoother.EffectiveBaseScale(s, 1920, 1080, p);
        Assert.Equal(1.5 * 1.4, Eff(1.5, true), 9);
        Assert.Equal(5.6, Eff(4.0, true), 9);
        Assert.Equal(6.0, Eff(FreeVideoStudio.App.ViewModels.AiZoomTuning.MaxStrength, true), 9);
        Assert.True(Eff(1.5, false) < Eff(2.2, false));
        Assert.Equal(1.5 * 1.4, Eff(1.5, false), 9);
    }

    [Fact]
    public void SpeedEditorGuide_AlwaysNamesTheNextStep()
    {
        Assert.Equal(GranularSpeedEditorWindow.GuideStep.MarkStart, GranularSpeedEditorWindow.GuideStepFor(false, false, false, false, 0));
        Assert.Equal(GranularSpeedEditorWindow.GuideStep.MarkEnd, GranularSpeedEditorWindow.GuideStepFor(false, true, true, false, 0));
        Assert.Equal(GranularSpeedEditorWindow.GuideStep.PickSpeed, GranularSpeedEditorWindow.GuideStepFor(false, true, false, true, 1));
        Assert.Equal(GranularSpeedEditorWindow.GuideStep.PickFreezeLength, GranularSpeedEditorWindow.GuideStepFor(false, true, false, false, 1));
        Assert.Equal(GranularSpeedEditorWindow.GuideStep.AimZoom, GranularSpeedEditorWindow.GuideStepFor(true, true, true, true, 3));
        Assert.Equal(GranularSpeedEditorWindow.GuideStep.Done, GranularSpeedEditorWindow.GuideStepFor(false, false, false, false, 2));
        foreach (GranularSpeedEditorWindow.GuideStep step in System.Enum.GetValues(typeof(GranularSpeedEditorWindow.GuideStep)))
            Assert.InRange(GranularSpeedEditorWindow.GuideText(step).Length, 10, 60);
    }

    [Fact]
    public void FreezePresets_GlowOneAfterAnotherLeftToRightWithinTwoSeconds()
    {
        int n = GranularSpeedEditorWindow.FreezePresetNames.Length;
        Assert.Equal(6, n);
        Assert.True(GranularSpeedEditorWindow.FreezeGlowLit(0, 0));
        Assert.False(GranularSpeedEditorWindow.FreezeGlowLit(n - 1, 0));
        Assert.True(GranularSpeedEditorWindow.FreezeGlowLit(n - 1, GranularSpeedEditorWindow.FreezeGlowTotalMs - 1));
        for (int i = 1; i < n; i++)
            Assert.True(GranularSpeedEditorWindow.FreezeGlowStartMs(i) > GranularSpeedEditorWindow.FreezeGlowStartMs(i - 1));
        for (int i = 0; i < n; i++)
            Assert.False(GranularSpeedEditorWindow.FreezeGlowLit(i, GranularSpeedEditorWindow.FreezeGlowTotalMs));
        string xaml = System.IO.File.ReadAllText(RepoRoot.SourcePath("src", "FreeVideoStudio.App", "GranularSpeedEditorWindow.axaml"));
        Assert.Contains("Name=\"FreezePresetsPanel\" Classes=\"SpeedPresetRows\" Orientation=\"Vertical\" VerticalAlignment=\"Center\" IsVisible=\"False\"", xaml);
        Assert.Contains("Name=\"GuideLineText\" Grid.Row=\"0\"", xaml);
    }

    [Fact]
    public void SpeedEditorTopLaneIsHalfTheFilmstripLane()
    {
        Assert.Equal(30.0, GranularSpeedEditorWindow.SegmentLaneHeight, 9);
    }

    [Fact]
    public void ToggleSwitchLeavesNoTintedBoxAfterAMouseClick()
    {
        string xaml = System.IO.File.ReadAllText(RepoRoot.SourcePath("src", "FreeVideoStudio.App", "AvaloniaApp.axaml"));
        Assert.DoesNotContain("ToggleSwitch:focus /template/ Grid#SwitchAreaGrid", xaml);
        Assert.Contains("ToggleSwitch:focus-visible /template/ Grid#SwitchAreaGrid", xaml);
    }

    [Fact]
    public void MusicWizardMergerPreview_PlaysEveryClipWindowOnOneClock()
    {
        var url = MusicWizardWindow.MergerPreviewEdl(
            new[] { @"C:\v\b.mp4", @"C:\v\a.mp4" },
            new[] { (0.0, 24.8), (0.1, 38.65) });
        Assert.Equal(@"edl://%10%C:\v\b.mp4,0,24.8;%10%C:\v\a.mp4,0.1,38.55", url);

        var whole = MusicWizardWindow.MergerPreviewEdl(new[] { @"C:\v\b.mp4", @"C:\v\a.mp4" }, null);
        Assert.Equal(@"edl://%10%C:\v\b.mp4;%10%C:\v\a.mp4", whole);
    }

    [Fact]
    public void PreviewArrowKeys_StepTwoSeconds()
    {
        Assert.Equal(2.0, PreviewKeySeek.StepSeconds);
    }

    [AvaloniaFact]
    public void FinishedDialog_OffersTheMergerOnlyAfterTwoSessionVideos()
    {
        var dlg = new FinishedDialogWindow();
        var btn = (Button)dlg.FindNameScope()!.Find("FinishedMergerBtn")!;
        Assert.False(btn.IsVisible);
        dlg.SetMergerOffer(1);
        Assert.False(btn.IsVisible);
        dlg.SetMergerOffer(3);
        Assert.True(btn.IsVisible);
        Assert.Contains("Success", btn.Classes);
        Assert.Equal("MERGE 3 VIDEOS", ((TextBlock)dlg.FindNameScope()!.Find("FinishedMergerText")!).Text);
        Assert.Equal(Avalonia.Layout.Orientation.Vertical, Assert.IsType<StackPanel>(btn.Parent).Orientation);
        btn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(3, dlg.DialogResult);
    }

    [Fact]
    public void UiThread_RunsInASingleThreadedApartmentSoTheClipboardWorks()
    {
        System.Threading.ApartmentState seen = System.Threading.ApartmentState.Unknown;
        var mta = new System.Threading.Thread(() => FreeVideoStudio.App.Services.StaUiThread.Run(() =>
        {
            seen = System.Threading.Thread.CurrentThread.GetApartmentState();
            return 7;
        }));
        mta.SetApartmentState(System.Threading.ApartmentState.MTA);
        mta.Start();
        mta.Join();
        Assert.Equal(System.Threading.ApartmentState.STA, seen);
        Assert.Throws<System.InvalidOperationException>(() =>
            FreeVideoStudio.App.Services.StaUiThread.Run(() => throw new System.InvalidOperationException()));
    }

    [AvaloniaFact]
    public async System.Threading.Tasks.Task ViralCopy_SaysWhenTheClipboardFailed()
    {
        var dlg = new FinishedDialogWindow();
        string? copied = null;
        dlg.CopyTextOverride = t => { copied = t; return System.Threading.Tasks.Task.FromResult(true); };
        var btn = (Button)dlg.FindNameScope()!.Find("CopyViralTitleBtn")!;
        await dlg.CopyViralTextAsync("My title", "CopyViralTitleBtn", "📋 COPY TITLE");
        Assert.Equal("My title", copied);
        Assert.Equal("✅ COPIED!", btn.Content);
        Assert.Null(dlg.ShareProblem);

        dlg.CopyTextOverride = _ => System.Threading.Tasks.Task.FromResult(false);
        await dlg.CopyViralTextAsync("My title", "CopyViralTitleBtn", "📋 COPY TITLE");
        Assert.Equal("⚠ NOT COPIED", btn.Content);
        Assert.Contains("Ctrl+C", dlg.ShareProblem);
    }

    private static System.Text.Json.Nodes.JsonObject SampleCoords() => System.Text.Json.Nodes.JsonNode.Parse("""
        {"crops_1080p":{"loot":[520,176,1416,1389],"team":[275,183,-883,1254]},
         "scales":{"loot":"521/520","team":"278/275"},
         "overlays":{"loot":{"x":540,"y":1462},"team":{"x":0,"y":150}},
         "z_orders":{"loot":10,"team":40}}
        """)!.AsObject();

    [Fact]
    public void FinalLayout_FollowsTheTeammatesSwitchAndTheExportGeometry()
    {
        var off = FreeVideoStudio.Core.Media.MobileFilterBuilder.HudCanvasLayers(SampleCoords(), showTeammates: false, showSpectating: true);
        Assert.Equal(new[] { "loot" }, off.Select(l => l.Key));
        var on = FreeVideoStudio.Core.Media.MobileFilterBuilder.HudCanvasLayers(SampleCoords(), showTeammates: true, showSpectating: true);
        Assert.Equal(new[] { "loot", "team" }, on.Select(l => l.Key));
        var team = on.Single(l => l.Key == "team");
        Assert.Equal(0, team.X);
        Assert.Equal(150, team.Y);
        Assert.Equal(278, team.W, 3);
        var phone = FinalLayoutPreview.ToPhone(team);
        Assert.Equal(100, phone.Y, 6);
        Assert.Equal(278 * 720.0 / 1080.0, phone.Width, 6);
        Assert.Equal("Teammate HP", FinalLayoutPreview.Label("team"));
    }

    [AvaloniaFact]
    public void PhoneFrame_DrawsOneLabelledBoxPerOverlay()
    {
        var frame = new PhoneFrameMockup();
        frame.SetFinalLayout(FreeVideoStudio.Core.Media.MobileFilterBuilder.HudCanvasLayers(SampleCoords(), true, true));
        Assert.Equal(2, frame.FinalLayoutBoxCount);
        frame.SetFinalLayout(null);
        Assert.Equal(0, frame.FinalLayoutBoxCount);
    }
}
