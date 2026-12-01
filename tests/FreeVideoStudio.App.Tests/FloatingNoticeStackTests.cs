using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FreeVideoStudio.App.Controls;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class FloatingNoticeStackTests
{
    [Fact]
    public void StackTops_NewestSitsLowest_OlderOnesAboveWithoutOverlap()
    {
        var tops = FloatingNotice.StackTops(new[] { 40.0, 30.0, 50.0 }, 1000);
        double bottom = 1000 * FloatingNotice.BottomShare;
        Assert.Equal(bottom - 50, tops[2], 6);
        Assert.Equal(tops[2] - FloatingNotice.StackGap - 30, tops[1], 6);
        Assert.Equal(tops[1] - FloatingNotice.StackGap - 40, tops[0], 6);
        Assert.True(tops[0] + 40 <= tops[1] && tops[1] + 30 <= tops[2]);
    }

    [AvaloniaFact]
    public void TwoNoticesAtOnce_MergeIntoOneBubble_DifferentKindsStackInstead()
    {
        var w = new Window { Width = 900, Height = 600, Content = new Grid() };
        NameScope.SetNameScope(w, new NameScope());
        w.Show();
        Dispatcher.UIThread.RunJobs();
        FloatingNotice.Info(w, "Added clip A");
        FloatingNotice.Info(w, "Added clip B");
        Dispatcher.UIThread.RunJobs();
        var live = FloatingNotice.LiveForTesting(w);
        Assert.Single(live);
        Assert.Contains("Added clip A", live[0].Text);
        Assert.Contains("Added clip B", live[0].Text);

        FloatingNotice.Warn(w, "Clip C has no sound");
        Dispatcher.UIThread.RunJobs();
        live = FloatingNotice.LiveForTesting(w);
        Assert.Equal(2, live.Count);
        Assert.True(live[0].Top < live[1].Top, "the older bubble is pushed above the newer one");
        FloatingNotice.Clear(w);
        w.Close();
    }

    [Fact]
    public void CentredNoticesAreSmallerThanBefore()
        => Assert.True(FloatingNotice.CentredFontSize <= 16);
}
