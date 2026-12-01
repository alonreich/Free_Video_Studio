using Avalonia;
using FreeVideoStudio.App.Infrastructure;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class ZoomBoxGrabTests
{
    private static readonly Rect Bounds = new(0, 0, 1000, 500);
    private const double Aspect = 2.0;
    private const double MinW = 40;

    private static void AssertRect(Rect expected, Rect actual)
    {
        Assert.Equal(expected.X, actual.X, 6);
        Assert.Equal(expected.Y, actual.Y, 6);
        Assert.Equal(expected.Width, actual.Width, 6);
        Assert.Equal(expected.Height, actual.Height, 6);
    }

    [Fact]
    public void RightHandle_KeepsTheLeftEdgeAndTheVerticalCentre_AndTheAspect()
    {
        var r = ZoomBoxSnap.ResizeFromSide(new Rect(100, 100, 200, 100), ZoomSide.Right, new Point(500, 0), Bounds, Aspect, MinW);
        AssertRect(new Rect(100, 50, 400, 200), r);
    }

    [Fact]
    public void LeftHandle_KeepsTheRightEdge()
    {
        var r = ZoomBoxSnap.ResizeFromSide(new Rect(400, 200, 200, 100), ZoomSide.Left, new Point(300, 0), Bounds, Aspect, MinW);
        AssertRect(new Rect(300, 175, 300, 150), r);
        Assert.Equal(600, r.Right, 6);
    }

    [Fact]
    public void TopHandle_KeepsTheBottomEdgeAndTheHorizontalCentre()
    {
        var r = ZoomBoxSnap.ResizeFromSide(new Rect(400, 200, 200, 100), ZoomSide.Top, new Point(0, 100), Bounds, Aspect, MinW);
        AssertRect(new Rect(300, 100, 400, 200), r);
    }

    [Fact]
    public void BottomHandle_DraggedPastTheFrame_StopsAtTheFrame()
    {
        var r = ZoomBoxSnap.ResizeFromSide(new Rect(400, 200, 200, 100), ZoomSide.Bottom, new Point(0, 5000), Bounds, Aspect, MinW);
        AssertRect(new Rect(200, 200, 600, 300), r);
        Assert.True(r.Bottom <= Bounds.Bottom + 1e-6);
    }

    [Fact]
    public void SideHandle_NearTheTopEdge_IsLimitedByRoomAboveTheCentre()
    {
        var r = ZoomBoxSnap.ResizeFromSide(new Rect(100, 10, 100, 50), ZoomSide.Right, new Point(900, 0), Bounds, Aspect, MinW);
        AssertRect(new Rect(100, 0, 140, 70), r);
    }

    [Fact]
    public void SideHandle_DraggedAcrossTheOppositeEdge_StopsAtTheQualityFloor()
    {
        var r = ZoomBoxSnap.ResizeFromSide(new Rect(100, 100, 200, 100), ZoomSide.Right, new Point(50, 0), Bounds, Aspect, MinW);
        AssertRect(new Rect(100, 140, MinW, MinW / Aspect), r);
    }

    [Fact]
    public void SideHandle_AtTheFrameEdge_CanOnlyShrink_AndBadInputLeavesTheBoxAlone()
    {
        var start = new Rect(900, 100, 100, 50);
        AssertRect(start, ZoomBoxSnap.ResizeFromSide(start, ZoomSide.Right, new Point(5000, 0), Bounds, Aspect, MinW));
        AssertRect(new Rect(900, 102.5, 90, 45), ZoomBoxSnap.ResizeFromSide(start, ZoomSide.Right, new Point(990, 0), Bounds, Aspect, MinW));
        AssertRect(start, ZoomBoxSnap.ResizeFromSide(start, ZoomSide.Right, new Point(990, 0), Bounds, 0, MinW));
        AssertRect(start, ZoomBoxSnap.ResizeFromSide(start, ZoomSide.Right, new Point(990, 0), new Rect(0, 0, 0, 0), Aspect, MinW));
    }

    [Fact]
    public void Nudge_MovesAndStaysInsideTheFrame()
    {
        AssertRect(new Rect(110, 95, 200, 100), ZoomBoxSnap.Nudge(new Rect(100, 100, 200, 100), Bounds, 10, -5));
        AssertRect(new Rect(0, 100, 200, 100), ZoomBoxSnap.Nudge(new Rect(100, 100, 200, 100), Bounds, -500, 0));
        AssertRect(new Rect(800, 400, 200, 100), ZoomBoxSnap.Nudge(new Rect(790, 390, 200, 100), Bounds, 50, 50));
    }

    [Fact]
    public void ScaleAroundCentre_KeepsTheCentreAndTheAspect()
    {
        var r = ZoomBoxSnap.ScaleAroundCentre(new Rect(400, 200, 200, 100), Bounds, 1.5, Aspect, MinW);
        AssertRect(new Rect(350, 175, 300, 150), r);
    }

    [Fact]
    public void ScaleAroundCentre_StopsAtTheQualityFloorAndTheWholeFrame()
    {
        AssertRect(new Rect(480, 240, MinW, MinW / Aspect),
            ZoomBoxSnap.ScaleAroundCentre(new Rect(450, 225, 100, 50), Bounds, 0.01, Aspect, MinW));
        AssertRect(new Rect(0, 0, 1000, 500),
            ZoomBoxSnap.ScaleAroundCentre(new Rect(800, 400, 200, 100), Bounds, 100, Aspect, MinW));
    }

    [Fact]
    public void ScaleAroundCentre_NearAnEdge_IsPushedBackInside()
    {
        var r = ZoomBoxSnap.ScaleAroundCentre(new Rect(800, 400, 200, 100), Bounds, 1.5, Aspect, MinW);
        AssertRect(new Rect(700, 350, 300, 150), r);
    }

    [Fact]
    public void GrabAndKeySettings_MatchTheSpec()
    {
        Assert.Equal(10, GranularSpeedEditorWindow.ZoomEdgeGrabPx);
        Assert.Equal(0.75, GranularSpeedEditorWindow.ZoomUntouchedOpacity);
        Assert.Equal(0.01, GranularSpeedEditorWindow.ZoomKeyStep);
        Assert.Equal(0.05, GranularSpeedEditorWindow.ZoomKeyBigStep);
        Assert.Equal(0.05, GranularSpeedEditorWindow.ZoomKeyResizeStep);
        Assert.Equal("DRAG THE BOX TO AIM · DRAG A HANDLE TO RESIZE", GranularSpeedEditorWindow.ZoomTutorialText);
    }
}
