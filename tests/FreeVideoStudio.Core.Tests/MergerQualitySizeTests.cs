using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class MergerQualitySizeTests
{
    [Theory]
    [InlineData(100, 1.00)]
    [InlineData(95, 0.95)]
    [InlineData(90, 0.90)]
    [InlineData(50, 0.50)]
    [InlineData(5, 0.05)]
    public void TheDialPercentIsTheShareOfTheFullSize(int percent, double expected)
        => Assert.Equal(expected, OutputFileSize.MergerQualityRatio(percent), 6);

    [Fact]
    public void EveryFivePercentStepIsTheSameSizeStepAndCqNeverRises()
    {
        for (int p = 5; p < 100; p += 5)
        {
            Assert.Equal(0.05, OutputFileSize.MergerQualityRatio(p + 5) - OutputFileSize.MergerQualityRatio(p), 6);
            Assert.True(OutputFileSize.MergerConstantQuality(p) >= OutputFileSize.MergerConstantQuality(p + 5));
        }
        Assert.Equal(15, OutputFileSize.MergerConstantQuality(100));
        Assert.True(OutputFileSize.MergerConstantQuality(95) > 15);
        Assert.Equal(35, OutputFileSize.MergerConstantQuality(5));
    }

    [Theory]
    [InlineData(100, "Same as your videos")]
    [InlineData(95, "Looks the same")]
    [InlineData(90, "Almost the same")]
    [InlineData(75, "Slightly softer")]
    [InlineData(50, "Softer")]
    [InlineData(30, "Noticeably softer")]
    [InlineData(5, "Low quality")]
    public void WordsCompareWithTheUsersOwnVideos(int percent, string words)
        => Assert.Equal(words, OutputFileSize.MergerQualityWords(percent));
}
