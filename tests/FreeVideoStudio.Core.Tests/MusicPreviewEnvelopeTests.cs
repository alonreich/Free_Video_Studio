using System.Collections.Generic;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class MusicPreviewEnvelopeTests
{
    private static readonly IReadOnlyList<MusicBedSegment> TwoSongs = new List<MusicBedSegment>
    {
        new("a.mp3", 5.0, 40.0, 2.0, 0.0, 0),
        new("b.mp3", 0.0, 30.0, 42.0, 3.0, 1),
    };

    [Fact]
    public void FirstSong_FadesInOverTheExportsEdgeFade()
    {
        var e = MusicPreviewEnvelope.For(TwoSongs, 0);
        Assert.Equal(AudioFilterChain.EdgeFadeSec, e.FadeInSec, 9);
        Assert.Equal(0.0, MusicPreviewEnvelope.GainAt(e, 5.0), 9);
        Assert.Equal(0.5, MusicPreviewEnvelope.GainAt(e, 5.0 + AudioFilterChain.EdgeFadeSec / 2), 9);
        Assert.Equal(1.0, MusicPreviewEnvelope.GainAt(e, 5.0 + AudioFilterChain.EdgeFadeSec), 9);
    }

    [Fact]
    public void OutgoingSong_FadesOutOverTheExportsCrossfade()
    {
        var e = MusicPreviewEnvelope.For(TwoSongs, 0);
        Assert.Equal(MusicCrossfade.OutgoingFadeSec, e.FadeOutSec, 9);
        double end = 5.0 + 40.0;
        Assert.Equal(1.0, MusicPreviewEnvelope.GainAt(e, end - MusicCrossfade.OutgoingFadeSec), 9);
        Assert.Equal(0.5, MusicPreviewEnvelope.GainAt(e, end - MusicCrossfade.OutgoingFadeSec / 2), 9);
        Assert.Equal(MusicBedPlan.OutgoingGainAt(TwoSongs, 2.0 + 40.0 - 2.0), MusicPreviewEnvelope.GainAt(e, end - 2.0), 6);
    }

    [Fact]
    public void LastSong_FadesOutOverTheEdgeFade_AndIsFullWhereThePreviewPicksItUp()
    {
        var e = MusicPreviewEnvelope.For(TwoSongs, 1);
        Assert.Equal(3.0, e.FadeInSec, 9);
        Assert.Equal(AudioFilterChain.EdgeFadeSec, e.FadeOutSec, 9);
        Assert.Equal(1.0, MusicPreviewEnvelope.GainAt(e, 3.0), 9);
        Assert.Equal(0.0, MusicPreviewEnvelope.GainAt(e, 33.0), 9);
    }

    [Fact]
    public void MusicStartingMidVideo_StartsWithoutAFade_LikeTheExport()
    {
        Assert.True(MusicPreviewEnvelope.LeadFadeIn(1_000, 1_000));
        Assert.True(MusicPreviewEnvelope.LeadFadeIn(1_040, 1_000));
        Assert.False(MusicPreviewEnvelope.LeadFadeIn(4_000, 1_000));
        Assert.True(MusicPreviewEnvelope.TailFadeOut(9_000, 9_000));
        Assert.False(MusicPreviewEnvelope.TailFadeOut(12_000, 9_000));
        var e = MusicPreviewEnvelope.For(TwoSongs, 0, leadFadeIn: false);
        Assert.Equal(0.0, e.FadeInSec);
        Assert.Equal(1.0, MusicPreviewEnvelope.GainAt(e, 5.0), 9);
    }

    [Fact]
    public void Expression_IsTheExportsLinearRamp_InFileTime()
    {
        var e = MusicPreviewEnvelope.For(TwoSongs, 0);
        Assert.Equal("clip((t-5)/1.5,0,1)*clip((45-t)/7,0,1)", MusicPreviewEnvelope.Expression(e));
        Assert.Equal("volume=volume='clip((t-5)/1.5,0,1)*clip((45-t)/7,0,1)':eval=frame", MusicPreviewEnvelope.Graph(e));
        var single = new List<MusicBedSegment> { new("a.mp3", 0, 20, 0) };
        Assert.Null(MusicPreviewEnvelope.Expression(MusicPreviewEnvelope.For(single, 0, false, false)));
    }

    [Fact]
    public void ShortSong_FadesNeverOverlapPastHalfItsLength()
    {
        var plan = new List<MusicBedSegment> { new("a.mp3", 0, 2.0, 0), new("b.mp3", 0, 2.0, 2.0, 1.0, 1) };
        var first = MusicPreviewEnvelope.For(plan, 0);
        Assert.Equal(1.0, first.FadeInSec, 9);
        Assert.Equal(1.0, first.FadeOutSec, 9);
    }
}
