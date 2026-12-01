using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using SkiaSharp;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiZoomOneScreenTests
{
    private static string WorkDir(string name)
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "AiZoomOneScreen", name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string WriteFrame(string path, int width = 640, int height = 360)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.DarkSlateGray);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Color = SKColors.OrangeRed })
            canvas.DrawRect(new SKRect(width * 0.45f, height * 0.35f, width * 0.55f, height * 0.65f), paint);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static AiSubjectPickerWindow OpenPicker(string name, List<DiscoveredSubject>? subjects = null, bool session = false)
    {
        string dir = WorkDir(name);
        var discovery = new AiDiscoveryResult(subjects ?? new List<DiscoveredSubject>(),
            WriteFrame(Path.Combine(dir, "f1.png")), WriteFrame(Path.Combine(dir, "f2.png")), WriteFrame(Path.Combine(dir, "f3.png")), 1.0, 2.0, 3.0, 0);
        var picker = new AiSubjectPickerWindow(discovery, 0, 4.0, isLocalFreeMode: true, sourceWidth: 640, sourceHeight: 360)
        {
            StaysOpenForReview = session,
            Width = 1200,
            Height = 800,
        };
        picker.Show();
        Dispatcher.UIThread.RunJobs();
        return picker;
    }

    [AvaloniaFact]
    public void Picker_KeyboardAloneMarksATarget()
    {
        var picker = OpenPicker("keys");
        Assert.NotNull(picker.LayoutOf(1));
        var hit = (Grid)picker.PictureControl("Frame1HitGrid")!;
        Assert.True(hit.Focusable);
        Assert.True(picker.OnFrameKeyDown(0, Key.Right, KeyModifiers.None));
        Assert.True(picker.OnFrameKeyDown(0, Key.Enter, KeyModifiers.None));
        var mark = picker.AnchorOf(1);
        Assert.NotNull(mark);
        Assert.InRange((mark!.Xmin + mark.Xmax) / 2.0, 400, 700);
        Assert.True(((Button)picker.FindNameScope()!.Find("ConfirmPickerBtn")!).IsEnabled);
        picker.CloseSession();
    }

    [AvaloniaFact]
    public void Picker_ClickWhileZoomedInGivesASmallerMoreExactMark()
    {
        var picker = OpenPicker("zoomsnap");
        var l = picker.LayoutOf(1)!.Value;
        var centre = new Avalonia.Point(l.ViewW / 2, l.ViewH / 2);
        picker.ResetFrameZoom(0);
        picker.MarkAt(1, centre);
        var wide = picker.AnchorOf(1)!;
        double zoomAfterFirst = picker.FrameZoomOf(1);
        Assert.True(zoomAfterFirst >= AiSubjectPickerWindow.DefaultFrameZoom);

        picker.ZoomFrame(0, 5.0, centre);
        double zoomBefore = picker.FrameZoomOf(1);
        picker.MarkAt(1, centre);
        var close = picker.AnchorOf(1)!;
        Assert.Equal(zoomBefore, picker.FrameZoomOf(1), 6);
        Assert.True(close.Xmax - close.Xmin < (wide.Xmax - wide.Xmin) * 0.8,
            $"zoomed mark {close.Xmax - close.Xmin} should be narrower than {wide.Xmax - wide.Xmin}");
        picker.CloseSession();
    }

    [AvaloniaFact]
    public void Picker_ZoomBadgeAndSliderFollowEveryZoomChange()
    {
        var picker = OpenPicker("badge");
        Assert.Equal(AiSubjectPickerWindow.FormatZoom(AiSubjectPickerWindow.DefaultFrameZoom), picker.ZoomBadgeTextOf(2));
        Assert.Equal(AiSubjectPickerWindow.DefaultFrameZoom, picker.ZoomSliderValueOf(2), 6);
        picker.ZoomFrame(1, 3.0, null);
        Assert.Equal("3.0×", picker.ZoomBadgeTextOf(2));
        Assert.Equal(3.0, picker.ZoomSliderValueOf(2), 6);
        picker.ResetFrameZoom(1);
        Assert.Equal("1.7×", picker.ZoomBadgeTextOf(2));
        picker.CloseSession();
    }

    [AvaloniaFact]
    public void Picker_YourVideoShowsTheMarkClosestToTheEdge()
    {
        var subjects = new List<DiscoveredSubject>
        {
            new() { Id = 1, Label = "Centre", FrameIndex = 1, Xmin = 450, Ymin = 400, Xmax = 550, Ymax = 600 },
            new() { Id = 2, Label = "Edge", FrameIndex = 2, Xmin = 900, Ymin = 400, Xmax = 990, Ymax = 600 },
        };
        var picker = new AiSubjectPickerWindow(new AiDiscoveryResult(subjects, "", "", "", 1, 2, 3, 0), 0, 4.0);
        picker.SelectSuggestion(subjects[0]);
        Assert.Same(subjects[0], picker.FinalShotTarget());
        picker.SelectSuggestion(subjects[1]);
        Assert.Same(subjects[1], picker.FinalShotTarget());
        Assert.True(AiSubjectPickerWindow.EdgeReach(subjects[1]) > AiSubjectPickerWindow.EdgeReach(subjects[0]));
    }

    [AvaloniaFact]
    public void Picker_CloseWithMarksAsksFirst_WithoutMarksCloses()
    {
        var subjects = new List<DiscoveredSubject> { new() { Id = 1, Label = "P", FrameIndex = 1, Xmin = 400, Ymin = 300, Xmax = 500, Ymax = 600 } };
        var marked = OpenPicker("cancelmarked", subjects);
        marked.SelectSuggestion(subjects[0]);
        marked.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(marked.IsVisible);
        marked.CloseSession();
        Assert.False(marked.IsVisible);

        var empty = OpenPicker("cancelempty");
        empty.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(empty.IsVisible);
        Assert.Equal(AiPickerChoice.Cancelled, empty.Choice);
    }

    [AvaloniaFact]
    public async Task Picker_SessionTracksAndReviewsInTheSameWindow()
    {
        var subjects = new List<DiscoveredSubject> { new() { Id = 1, Label = "P", FrameIndex = 2, Xmin = 400, Ymin = 300, Xmax = 500, Ymax = 600 } };
        var picker = OpenPicker("session", subjects, session: true);
        bool cancelAsked = false;
        picker.CancelTrackingRequested += () => cancelAsked = true;
        picker.SelectSuggestion(subjects[0]);
        ((Button)picker.FindNameScope()!.Find("ConfirmPickerBtn")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(AiPickerChoice.Track, await picker.WaitForChoiceAsync());
        Assert.True(picker.IsVisible);
        Assert.Equal(PickerState.Tracking, picker.StateForTesting);

        picker.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(picker.IsVisible);
        Assert.True(cancelAsked);

        var panel = new AiZoomReviewPanel(null, "usage", null, 0, 4, null);
        var review = picker.ReviewAsync(panel);
        Assert.Equal(PickerState.Review, picker.StateForTesting);
        Assert.False(((Grid)picker.FindNameScope()!.Find("MarkArea")!).IsVisible);
        Assert.True(((ContentControl)picker.FindNameScope()!.Find("ReviewHost")!).IsVisible);
        var keep = panel.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "AiReviewKeepBtn");
        keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(AiZoomPreviewAction.Keep, await review);
        await picker.EndReviewAsync();
        picker.CloseSession();
    }

    [AvaloniaFact]
    public void ReviewPanel_SpaceAndArrowsDriveThePlayer_AndAFailedPlayerSaysSo()
    {
        int replays = 0;
        var panel = new AiZoomReviewPanel(() => replays++, null, null, 0, 4, null);
        Assert.True(panel.HandleKey(new KeyEventArgs { Key = Key.Space }));
        Assert.Equal(1, replays);
        Assert.True(panel.HandleKey(new KeyEventArgs { Key = Key.Left }));
        Assert.True(panel.HandleKey(new KeyEventArgs { Key = Key.Right }));
        Assert.False(panel.HandleKey(new KeyEventArgs { Key = Key.A }));

        panel.ShowPlayerFailed("test");
        Assert.True(panel.PlayerFailed);
        Assert.Equal(AiZoomReviewPanel.PlayerFailedText, panel.StatusTextForTesting);
        Assert.False(panel.IsPlayingState);
        Assert.False(panel.HandleKey(new KeyEventArgs { Key = Key.Space }));
    }

    [AvaloniaFact]
    public void PreviewWindow_EscOrCloseNeverDiscardsWithoutAsking()
    {
        var modal = new AiZoomPreviewModalWindow(() => { }, "Summary", 1);
        modal.Show();
        modal.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(modal.IsVisible);
        modal.CloseWithoutAsking();
        Assert.False(modal.IsVisible);
        Assert.Equal(AiZoomPreviewAction.Discard, modal.Action);
    }

    [AvaloniaFact]
    public async Task StartWindow_OneWayToZoomSkipsTheDialog_AndCostsSitUnderEachChoice()
    {
        var owner = new Window();
        owner.Show();
        var only = new AiZoomStartOptions(false, false, true, null, "", "", AiMode.LocalOnly, CanUseCloudDiscovery: false);
        Assert.Equal(1, new AiZoomStartWindow(only).ChoiceCount);
        var result = await AiZoomStartWindow.AskAsync(owner, only);
        Assert.Equal(AiZoomStartChoice.LocalSelect, result.Choice);

        var many = new AiZoomStartWindow(new AiZoomStartOptions(false, true, true, null, "box cost", "find cost", AiMode.Hybrid));
        var texts = many.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains("box cost", texts);
        Assert.Contains("find cost", texts);
        Assert.Contains(AiZoomStartWindow.LocalSelectHeading, texts);
        Assert.Equal("Local AI Model (100% Free)", AiZoomStartWindow.LocalSelectHeading);
        Assert.Equal("Cloud AI Model", AiZoomStartWindow.CloudTrackerHeading);
        owner.Close();
    }

    [Fact]
    public void ZoomLevel_PortraitCanNowGoWiderAndStrengthBelowTheOldFloorIsSafe()
    {
        Assert.Equal(AiTrajectorySmoother.MinBaseScale * AiTrajectorySmoother.StrengthToZoom, AiTrajectorySmoother.EffectiveBaseScale(AiZoomTuning.PickerMinStrength, 1920, 1080, true), 9);
        Assert.True(AiTrajectorySmoother.EffectiveBaseScale(AiZoomTuning.PickerMinStrength, 1920, 1080, true) < AiTrajectorySmoother.PortraitMaxScale);
        Assert.Equal(2.2 * 1.4, AiTrajectorySmoother.EffectiveBaseScale(2.2, 1920, 1080, false), 9);
        double fast = AiZoomTuning.MinScaleFor(AiZoomTuning.PickerMinStrength);
        Assert.InRange(fast, 1.0, 1.1);
        var t = AiTrajectorySmoother.SmoothTrajectory(new List<RawSubjectWaypoint>(), 2.0, 1920, 1080, AiZoomTuning.PickerMinStrength, fast, portraitMode: true);
        Assert.NotEmpty(t.Keyframes);
    }

    [Fact]
    public void VisibleRegionAndLocalBoxMapBackToTheWholePicture()
    {
        var (l, _, _) = AiSubjectPickerWindow.ComputeLayout(400, 225, 16.0 / 9.0, 2.0, 0.5, 0.5);
        var r = AiSubjectPickerWindow.VisibleRegion(l);
        Assert.Equal(0.25, r.X0, 6);
        Assert.Equal(0.75, r.X1, 6);
        var (ymin, xmin, ymax, xmax) = AiSubjectPickerWindow.MapLocalBox(r, 0, 0, 1000, 1000);
        Assert.Equal((250, 250, 750, 750), (ymin, xmin, ymax, xmax));
        var small = AiSubjectPickerWindow.MapLocalBox(r, 400, 400, 600, 600);
        Assert.Equal((450, 450, 550, 550), small);
    }

    [Fact]
    public void SourceRules_TrackingLocksTheEditorKeys_OneSplitDialog_FastLocalPictures()
    {
        string src(params string[] p) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src", "FreeVideoStudio.App" }.Concat(p).ToArray()));
        Assert.Contains("if (HandleKeyWhileAiTracking(e.Key)) { e.Handled = true; return; }", src("GranularSpeedEditorWindow.axaml.cs"));
        Assert.Contains("e.Handled || _aiTrackingRunning", src("GranularSpeedEditorWindow.History.cs"));
        string zoom = src("GranularSpeedEditorWindow.AiZoom.cs");
        Assert.DoesNotContain("Block Split Complete", zoom);
        Assert.DoesNotContain("Step 1 of 4", zoom);
        Assert.Contains("StaysOpenForReview = useLocalFreeDiscovery && localTracking", zoom);
        Assert.Contains("ReviewInPickerAsync(", zoom);
        Assert.Contains("Task.WhenAll(", src("Services", "GeminiTrackingService.cs"));
        Assert.Contains("if (userPicks)", src("Services", "LocalTrackingService.cs"));
        Assert.DoesNotContain("Color.FromRgb(255, 18, 18)", src("Controls", "AiSubjectPickerWindow.axaml.cs"));
        Assert.DoesNotContain("yellow box", src("Controls", "AiSubjectPickerWindow.axaml"));
    }
}
