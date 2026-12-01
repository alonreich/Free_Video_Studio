using Avalonia;
using Avalonia.Input;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class ZoomBoxSnapEdgeTests
{
    private static readonly Rect Bounds = new(0, 0, 1000, 500);

    [Fact]
    public void Move_SnapsTheTopOrBottomEdgeToTheHorizontalCentre()
    {
        var top = ZoomBoxSnap.Snap(new Rect(100, 253, 200, 100), Bounds, allowSnap: true);
        Assert.Equal(250, top.Box.Y, 6);
        Assert.Equal(ZoomGuideState.Snapped, top.Horizontal);
        var bottom = ZoomBoxSnap.Snap(new Rect(100, 146, 200, 100), Bounds, allowSnap: true);
        Assert.Equal(250, bottom.Box.Bottom, 6);
    }

    [Fact]
    public void Move_SnapsTheLeftOrRightEdgeToTheVerticalCentre()
    {
        var left = ZoomBoxSnap.Snap(new Rect(512, 20, 200, 100), Bounds, allowSnap: true);
        Assert.Equal(500, left.Box.X, 6);
        Assert.Equal(ZoomGuideState.Snapped, left.Vertical);
        var right = ZoomBoxSnap.Snap(new Rect(291, 20, 200, 100), Bounds, allowSnap: true);
        Assert.Equal(500, right.Box.Right, 6);
    }

    [Fact]
    public void SnapDistance_FollowsTheVideoSize_NotScreenPixels()
    {
        Assert.Equal(20, ZoomBoxSnap.SnapDistance(1000), 6);
        Assert.Equal(40, ZoomBoxSnap.SnapDistance(2000), 6);
        Assert.Equal(ZoomBoxSnap.MinSnapPx, ZoomBoxSnap.SnapDistance(100), 6);
        var far = ZoomBoxSnap.Snap(new Rect(100, 20, 200, 100), Bounds, allowSnap: true);
        Assert.Equal(ZoomGuideState.Hidden, far.Vertical);
    }

    [Fact]
    public void Resize_SnapsTheMovingEdgeAndKeepsTheAnchorCorner()
    {
        var anchor = new Point(300, 100);
        var box = new Rect(300, 100, 194, 194 / 2.0);
        var r = ZoomBoxSnap.SnapResize(box, anchor, 2.0, Bounds, allowSnap: true, minW: 20);
        Assert.Equal(300, r.Box.X, 6);
        Assert.Equal(100, r.Box.Y, 6);
        Assert.Equal(500, r.Box.Right, 6);
        Assert.Equal(ZoomGuideState.Snapped, r.Vertical);
        var off = ZoomBoxSnap.SnapResize(box, anchor, 2.0, Bounds, allowSnap: false, minW: 20);
        Assert.Equal(box, off.Box);
    }

    [Theory]
    [InlineData(KeyModifiers.None, true)]
    [InlineData(KeyModifiers.Alt, false)]
    [InlineData(KeyModifiers.Control, false)]
    [InlineData(KeyModifiers.Shift, true)]
    public void AltOrCtrlTurnsSnappingOffWhileHeld(KeyModifiers mods, bool expected)
        => Assert.Equal(expected, GranularSpeedEditorWindow.SnapAllowed(mods));

    [Fact]
    public void BlurWarning_StartsAtThreeAndAHalfForFullHd_LaterForSharperVideo()
    {
        Assert.Equal(3.5, AiTrajectorySmoother.BlurryFromScale(1080), 6);
        Assert.Equal(7.0, AiTrajectorySmoother.BlurryFromScale(2160), 6);
        Assert.False(GranularSpeedEditorWindow.IsBlurryZoom(3.4, 1080));
        Assert.True(GranularSpeedEditorWindow.IsBlurryZoom(3.5, 1080));
        Assert.False(GranularSpeedEditorWindow.IsBlurryZoom(5.0, 2160));
    }
}
