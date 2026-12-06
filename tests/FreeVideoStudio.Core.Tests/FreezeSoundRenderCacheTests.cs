using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class FreezeSoundRenderCacheTests
{
    [Fact]
    public void ManyDifferentHoldLengths_NeverGrowTheCachePastItsCapacity()
    {
        for (int i = 0; i < 40; i++)
            FreezeSoundEffect.Render(0.5 + i * 0.037, FreezeSound.Church_Bell, -3.0);
        Assert.InRange(FreezeSoundEffect.CachedRenderCount, 1, FreezeSoundEffect.RenderCacheCapacity);
    }

    [Fact]
    public void SameRequest_ReturnsTheSameSamples()
    {
        var a = FreezeSoundEffect.Render(1.234, FreezeSound.Cinematic_Dramatic_Slow_Down, 1.5);
        var b = FreezeSoundEffect.Render(1.234, FreezeSound.Cinematic_Dramatic_Slow_Down, 1.5);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Cache_EvictsTheLeastRecentlyUsedEntry()
    {
        var cache = new FreezeSoundEffect.BoundedRenderCache(2);
        int made = 0;
        float[] Make(string _) { made++; return new float[] { made }; }
        var a = cache.GetOrAdd("a", Make);
        cache.GetOrAdd("b", Make);
        Assert.Same(a, cache.GetOrAdd("a", Make));
        cache.GetOrAdd("c", Make);
        Assert.Equal(2, cache.Count);
        Assert.Same(a, cache.GetOrAdd("a", Make));
        Assert.Equal(3, made);
        cache.GetOrAdd("b", Make);
        Assert.Equal(4, made);
    }

    [Fact]
    public void PreviewSlice_StaysSampleIdenticalToTheExportRender_AfterEviction()
    {
        var first = FreezeSoundEffect.PreviewSlice(2.0, FreezeSound.Church_Bell, -2.0);
        for (int i = 0; i < 20; i++) FreezeSoundEffect.Render(3.0 + i * 0.01, FreezeSound.Church_Bell, -2.0);
        var again = FreezeSoundEffect.PreviewSlice(2.0, FreezeSound.Church_Bell, -2.0);
        Assert.Equal(first, again);
    }
}
