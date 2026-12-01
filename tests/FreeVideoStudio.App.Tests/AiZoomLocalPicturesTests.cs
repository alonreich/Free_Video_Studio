using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using SkiaSharp;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiZoomLocalPicturesTests
{
    private static string WriteFrame(string dir, string name)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        using var bitmap = new SKBitmap(640, 360);
        bitmap.Erase(SKColors.DarkSlateGray);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static AiSubjectPickerWindow OpenPicker(int count, double duration)
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "AiZoomLocalPictures", Guid.NewGuid().ToString("N")[..8]);
        var pictures = Enumerable.Range(0, count).Select(k => new PickerPicture(WriteFrame(dir, $"p{k}.png"), duration * (k + 0.5) / count)).ToList();
        var discovery = new AiDiscoveryResult(new List<DiscoveredSubject>(), pictures[0].Path, pictures[1].Path, pictures[2].Path,
            pictures[0].TimeSec, pictures[1].TimeSec, pictures[2].TimeSec, 0) { Pictures = pictures };
        var picker = new AiSubjectPickerWindow(discovery, 0, duration, isLocalFreeMode: true, sourceWidth: 640, sourceHeight: 360)
        {
            Width = 1400,
            Height = 900,
        };
        picker.Show();
        Dispatcher.UIThread.RunJobs();
        return picker;
    }

    [Theory]
    [InlineData(5, 3)]
    [InlineData(30, 3)]
    [InlineData(31, 4)]
    [InlineData(40, 4)]
    [InlineData(55, 6)]
    [InlineData(400, 6)]
    [InlineData(0, 3)]
    public void LongerBlocksGetMorePictures_OnePerTenSeconds_ThreeToSix(double seconds, int expected)
        => Assert.Equal(expected, GeminiTrackingService.LocalPictureCount(seconds));

    [Fact]
    public void PictureTimesAreSpreadEvenlyInsideTheBlock()
    {
        var times = GeminiTrackingService.PictureTimes(10, 40, 4);
        Assert.Equal(new[] { 15.0, 25.0, 35.0, 45.0 }, times.Select(t => Math.Round(t, 6)));
        var three = GeminiTrackingService.PictureTimes(0, 10, 3);
        Assert.Equal(new[] { 1.5, 5.0, 8.5 }, three.Select(t => Math.Round(t, 6)));
    }

    [AvaloniaFact]
    public void Picker_ShowsEveryPicture_InTwoRowsWhenThereAreMoreThanThree()
    {
        var picker = OpenPicker(5, 50);
        Assert.Equal(5, picker.PictureCount);
        for (int f = 1; f <= 5; f++)
        {
            Assert.NotNull(picker.PictureControl($"Frame{f}HitGrid"));
            Assert.NotNull(picker.LayoutOf(f));
        }
        Assert.Null(picker.PictureControl("Frame6HitGrid"));
        var grid = (Grid)picker.FindNameScope()!.Find("PicturesGrid")!;
        Assert.Equal(3, grid.RowDefinitions.Count);
        Assert.Equal(5, grid.ColumnDefinitions.Count);
        picker.CloseSession();
    }

    [AvaloniaFact]
    public void Picker_ZoomButtonsLineUpWithTheSlider_AndOneNextImageButtonRemains()
    {
        var picker = OpenPicker(3, 9);
        foreach (string part in new[] { "ZoomInBtn", "ZoomOutBtn", "ZoomResetBtn", "ZoomSlider", "ZoomBadge" })
            Assert.Equal(HorizontalAlignment.Center, picker.PictureControl("Frame1" + part)!.HorizontalAlignment);
        var slider = (Slider)picker.PictureControl("Frame1ZoomSlider")!;
        var track = slider.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Track>().First();
        var zoomIn = picker.PictureControl("Frame1ZoomInBtn")!;
        double trackCentre = track.TranslatePoint(new Avalonia.Point(track.Bounds.Width / 2, 0), picker)!.Value.X;
        double buttonCentre = zoomIn.TranslatePoint(new Avalonia.Point(zoomIn.Bounds.Width / 2, 0), picker)!.Value.X;
        Assert.InRange(trackCentre - buttonCentre, -1.0, 1.0);
        Assert.True(slider.Bounds.Width >= AiSubjectPickerWindow.VerticalSliderWidth - 0.5);
        Assert.Null(picker.PictureControl("Frame1RefreshBtn"));
        var next = (Button)picker.PictureControl("Frame1NextImageBtn")!;
        Assert.False(next.IsEnabled);
        Assert.Equal(AiSubjectPickerWindow.NoVideoTip, ToolTip.GetTip(next));
        Assert.Contains(AiSubjectPickerWindow.CenteredSliderClass, slider.Classes);
        Assert.Equal(AiSubjectPickerWindow.TrackButtonText, ((Button)picker.FindNameScope()!.Find("ConfirmPickerBtn")!).Content);
        Assert.Equal("PROCEED", AiSubjectPickerWindow.TrackButtonText);
        picker.CloseSession();
    }

    [Fact]
    public void RefreshPicksATimeInsideThatPicturesPartOfTheBlock()
    {
        var rng = new Random(7);
        for (int k = 0; k < 50; k++)
        {
            double t = AiSubjectPickerWindow.RandomTimeInArea(10, 20, 15, rng);
            Assert.InRange(t, 10, 20);
        }
        Assert.Equal(5, AiSubjectPickerWindow.RandomTimeInArea(5, 5.1, 5, rng));
    }

    [AvaloniaFact]
    public void ZoomLevel_StartsAtThreeQuartersOfTheTightestZoomThatKeepsTheTargetInFrame()
    {
        var picker = OpenPicker(3, 9);
        var slider = (Slider)picker.FindNameScope()!.Find("ZoomLevelSlider")!;
        Assert.False(slider.IsEnabled);
        var l = picker.LayoutOf(1)!.Value;
        picker.MarkAt(1, new Avalonia.Point(l.ViewW / 2, l.ViewH / 2));
        Assert.True(slider.IsEnabled);
        var mark = picker.AnchorOf(1)!;
        double expected = AiSubjectPickerWindow.SuggestedZoom(new[] { mark }, false, 16.0 / 9.0, slider.Minimum, slider.Maximum);
        Assert.Equal(expected, slider.Value, 3);
        Assert.False(picker.ZoomLevelTouchedForTesting);
        slider.Value = slider.Minimum;
        Assert.True(picker.ZoomLevelTouchedForTesting);
        picker.CloseSession();
    }

    [AvaloniaFact]
    public void ZoomLevel_ShowsWhereItGetsBlurry()
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "AiZoomLocalPictures", Guid.NewGuid().ToString("N")[..8]);
        var pics = Enumerable.Range(0, 3).Select(k => new PickerPicture(WriteFrame(dir, $"b{k}.png"), k + 1)).ToList();
        var picker = new AiSubjectPickerWindow(new AiDiscoveryResult(new List<DiscoveredSubject>(), pics[0].Path, pics[1].Path, pics[2].Path, 1, 2, 3, 0) { Pictures = pics },
            0, 4, isLocalFreeMode: true, portrait: true, sourceWidth: 1920, sourceHeight: 1080);
        var scope = picker.FindNameScope()!;
        Assert.True(((Grid)scope.Find("ZoomLevelScale")!).IsVisible);
        Assert.Equal("Sharp up to 3.5×", ((TextBlock)scope.Find("ZoomLevelBlurNote")!).Text);
        Assert.Equal(6.0, picker.ZoomLevelMax, 6);
        Assert.Equal(3.5, picker.BlurryFrom, 6);
    }

    [Fact]
    public void SuggestedZoom_IsThreeQuartersOfTheWayToTheFit()
    {
        var small = new DiscoveredSubject { Xmin = 480, Xmax = 520, Ymin = 450, Ymax = 550 };
        double fit = AiSubjectPickerWindow.FitZoom(small, false, 16.0 / 9.0);
        Assert.Equal(1.0 / (0.1 * 1.3), fit, 6);
        Assert.Equal(1.0 + 0.75 * (3.0 - 1.0), AiSubjectPickerWindow.SuggestedZoom(new[] { small }, false, 16.0 / 9.0, 1.0, 3.0), 6);
        var big = new DiscoveredSubject { Xmin = 100, Xmax = 900, Ymin = 50, Ymax = 950 };
        Assert.Equal(1.0, AiSubjectPickerWindow.SuggestedZoom(new[] { big }, false, 16.0 / 9.0, 1.0, 3.0), 6);
    }

    [Fact]
    public void UnsureSpots_OnlyLongLostStretches_NotNearAMark_AtMostThree()
    {
        var frames = new List<TrackedFrame>();
        for (int i = 0; i <= 300; i++)
        {
            double t = i / 10.0;
            bool lost = (t >= 5 && t < 6.5) || (t >= 12 && t < 12.3) || (t >= 20 && t < 21) || (t >= 25 && t < 26.5) || (t >= 1 && t < 2);
            frames.Add(new TrackedFrame(t, new PixelBox(0, 0, 10, 10), !lost, lost ? 0 : 0.9));
        }
        var spots = LocalTrackingMath.UnsureSpots(frames, null, new[] { 1.5 }, null, null);
        Assert.Equal(3, spots.Count);
        Assert.DoesNotContain(spots, s => Math.Abs(s - 1.5) < 1);
        Assert.DoesNotContain(spots, s => Math.Abs(s - 12.1) < 1);
        Assert.Contains(spots, s => Math.Abs(s - 5.7) < 0.2);
        Assert.Contains(spots, s => Math.Abs(s - 25.7) < 0.2);

        var none = LocalTrackingMath.UnsureSpots(frames.Select(f => f with { Visible = true, Score = 0.9 }).ToList(), null, null, null, null);
        Assert.Empty(none);
        var afterCut = LocalTrackingMath.UnsureSpots(frames, null, null, 4.0, null);
        Assert.DoesNotContain(afterCut, s => s > 4);
    }

    [Fact]
    public void ModelChoice_HidesTheOtherButton_ButNeverLeavesNothing()
    {
        Assert.Equal((true, true), AiZoomModels.Visible(AiZoomModels.Both, true, true));
        Assert.Equal((false, true), AiZoomModels.Visible(AiZoomModels.LocalOnly, true, true));
        Assert.Equal((true, false), AiZoomModels.Visible(AiZoomModels.CloudOnly, true, true));
        Assert.Equal((true, false), AiZoomModels.Visible(AiZoomModels.LocalOnly, true, false));
        Assert.Equal(AiZoomModels.Both, AiZoomModels.Normalize(42));
    }

    [AvaloniaFact]
    public async Task StartWindow_LocalOnlyChoiceSkipsTheDialogEvenWithAKey()
    {
        var owner = new Window();
        owner.Show();
        var options = new AiZoomStartOptions(false, false, true, null, "", "find cost", AiMode.Hybrid, ModelChoice: AiZoomModels.LocalOnly);
        Assert.Equal(1, new AiZoomStartWindow(options).ChoiceCount);
        Assert.Equal(AiZoomStartChoice.LocalSelect, (await AiZoomStartWindow.AskAsync(owner, options)).Choice);
        var cloud = new AiZoomStartOptions(false, false, true, null, "", "find cost", AiMode.Hybrid, ModelChoice: AiZoomModels.CloudOnly);
        Assert.Equal(AiZoomStartChoice.FindForMe, (await AiZoomStartWindow.AskAsync(owner, cloud)).Choice);
        owner.Close();
    }

    [Fact]
    public void ExtremeMoment_IsTheTrackedSpotClosestToAnEdge()
    {
        var t = new AiTrajectorySmoother.SmoothedTrajectory
        {
            RawWaypoints = new List<RawSubjectWaypoint>
            {
                new() { Time = 1, Cx = 500, Cy = 500, W = 60, H = 120 },
                new() { Time = 2, Cx = 950, Cy = 500, W = 60, H = 120 },
                new() { Time = 3, Visible = false },
            },
        };
        var m = GranularSpeedEditorWindow.ExtremeMoment(t);
        Assert.NotNull(m);
        Assert.Equal(2, m!.Value.TimeSec);
        Assert.Equal(0, m.Value.Box.FrameIndex);
    }

    [Fact]
    public void EditorButtons_ZoomCropAboveAiZoom_AiCaptionsAboveDeleteParts()
    {
        string axaml = File.ReadAllText(RepoRoot.SourcePath("src", "FreeVideoStudio.App", "GranularSpeedEditorWindow.axaml"));
        int zoomCrop = axaml.IndexOf("Name=\"ZoomSegmentBtn\"", StringComparison.Ordinal);
        int captions = axaml.IndexOf("Name=\"AiCommentaryBtn\"", StringComparison.Ordinal);
        int aiZoom = axaml.IndexOf("Name=\"AiSmartZoomBtn\"", StringComparison.Ordinal);
        int delete = axaml.IndexOf("Name=\"DeletePartsBtn\"", StringComparison.Ordinal);
        Assert.True(zoomCrop < captions && captions < aiZoom && aiZoom < delete);
        Assert.Contains("Content=\"ZOOM/CROP\"", axaml);
        Assert.Contains("Content=\"AI ZOOM\"", axaml);
        Assert.DoesNotContain("SMART ZOOM", axaml);
        Assert.DoesNotContain("ZOOM BY HAND", axaml);
    }
}
