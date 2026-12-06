using System;
using System.IO;
using System.Linq;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class UiSoundLevelTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    [Theory]
    [InlineData(UiCue.Click)]
    [InlineData(UiCue.Mark)]
    [InlineData(UiCue.Open)]
    [InlineData(UiCue.Close)]
    [InlineData(UiCue.Process)]
    [InlineData(UiCue.Error)]
    public void EveryCue_IsLeveledToTheSameShortTermLoudness_WithPeaksKeptLow(UiCue cue)
    {
        var level = UiSoundEffect.CueLevel(cue);
        Assert.NotNull(level);
        Assert.True(level!.Value.PeakDbfs <= UiSoundEffect.PeakCeilingDbfs + 0.05, $"{cue} peak {level.Value.PeakDbfs:0.0} dBFS");
        bool atTarget = Math.Abs(level.Value.ShortTermDbfs - UiSoundEffect.TargetShortTermDbfs) <= 0.3;
        bool peakLimited = Math.Abs(level.Value.PeakDbfs - UiSoundEffect.PeakCeilingDbfs) <= 0.05 && level.Value.ShortTermDbfs < UiSoundEffect.TargetShortTermDbfs;
        Assert.True(atTarget || peakLimited, $"{cue} short-term {level.Value.ShortTermDbfs:0.0} dBFS, peak {level.Value.PeakDbfs:0.0} dBFS");
    }

    [Fact]
    public void Normalization_LiftsQuietCues_AndCapsSharpOnesAtThePeakCeiling()
    {
        var quiet = Enumerable.Range(0, 4410).Select(i => (float)(0.01 * Math.Sin(i * 0.1))).ToArray();
        double g = UiSoundEffect.NormalizationGain(quiet, 44100, 1);
        var lifted = quiet.Select(s => (float)(s * g)).ToArray();
        Assert.Equal(UiSoundEffect.TargetShortTermDbfs, UiSoundEffect.Measure(lifted, 44100, 1).ShortTermDbfs, 1);

        var spike = new float[4410];
        spike[100] = 0.9f;
        double gs = UiSoundEffect.NormalizationGain(spike, 44100, 1);
        Assert.Equal(UiSoundEffect.PeakCeilingDbfs, 20 * Math.Log10(0.9 * gs), 2);

        Assert.Equal(1.0, UiSoundEffect.NormalizationGain(new float[100], 44100, 1));
    }

    [Theory]
    [InlineData(100, 1.0)]
    [InlineData(70, 0.343)]
    [InlineData(50, 0.125)]
    [InlineData(0, 0.0)]
    public void ClickSlider_UsesTheSamePerceptualCurveAsTheOtherVolumeSliders(int percent, double gain)
        => Assert.Equal(gain, UiSoundEffect.SliderGain(percent), 3);

    [Fact]
    public void Clicks_FollowTheAppMaster_AndEachVoiceKeepsItsOwnLevel()
    {
        Assert.Equal(UiSoundEffect.SliderGain(70) * MpvIpcClient.MasterLinearGain, UiSoundEffect.OutputGain(70), 5);
        string src = Read("FreeVideoStudio.App", "UiSoundEffect.cs");
        Assert.Contains("_mixer!.AddMixerInput(new VolumeSampleProvider(new CachedSoundSampleProvider(sound)) { Volume = gain });", src);
        Assert.DoesNotContain("_volume!.Volume = gain;", src);
        Assert.Contains("gain = OutputGain(v);", src);
        Assert.Contains("Play(UiCue.Click, OutputGain(v), style);", src);
    }
}
