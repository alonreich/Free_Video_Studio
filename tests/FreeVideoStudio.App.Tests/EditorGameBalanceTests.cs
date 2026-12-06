using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FreeVideoStudio.App.Models;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class EditorGameBalanceTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    private static EditorPreviewLayers WithMusic(double videoVolume, string path = "song.mp3") =>
        new(new MusicWizardResult { MusicFilePath = path, VideoVolume = videoVolume, MusicVolume = 1.0 }, null);

    [Fact]
    public void NoMusic_GameAtFullLevel()
    {
        Assert.Equal(1.0, EditorPreviewLayers.None.GameBalance);
        Assert.Equal(1.0, WithMusic(0.3, path: "").GameBalance);
    }

    [Theory]
    [InlineData(0.4, 0.4)]
    [InlineData(0.0, 0.0)]
    [InlineData(1.0, 1.0)]
    [InlineData(1.7, 1.0)]
    [InlineData(-0.2, 0.0)]
    [InlineData(double.NaN, 1.0)]
    public void WithMusic_GameFollowsTheVideoFader(double fader, double expected)
    {
        Assert.Equal(expected, WithMusic(fader).GameBalance, 9);
    }

    [Fact]
    public void SpeedEditor_PlaysTheGameAtTheVideoFader_OnLoadLayersAndMasterChanges()
    {
        string src = Read("FreeVideoStudio.App", "GranularSpeedEditorWindow.axaml.cs");
        Assert.Contains("internal double SpeedEditorGameBalance => _previewLayers.GameBalance;", src);
        Assert.Contains("_videoHost?.IpcClient?.ApplyPreviewGainAsync(SpeedEditorGameBalance).Forget();", src);
        Assert.DoesNotContain("ApplyPreviewGainAsync().Forget()", src);
        Assert.Matches(new Regex(@"_musicBed\.Result = _previewLayers\.Music;\s*ApplySpeedEditorGameVolume\(\);"), src);
        Assert.Matches(new Regex(@"SetPropertyAsync\(""pause"", ""yes""\);\s*ApplySpeedEditorGameVolume\(\);"), src);
        Assert.Contains("private void OnGlobalMasterVolumeChanged(int masterVolumePercentage) => ApplySpeedEditorGameVolume();", src);
    }

    [Fact]
    public void VoiceOverStudio_GameIsTheVideoFaderTimesTheVoiceDip()
    {
        string src = Read("FreeVideoStudio.App", "VoiceOverWindow.PreviewProtection.cs");
        Assert.Contains("double baseGain = _previewLayers.GameBalance;", src);
        Assert.Contains("gain = baseGain * (1.0 - AudioFilterChain.VoiceDuckDepth * AudioFilterChain.VoiceProtectionPulseAt(outputSec, takes));", src);
        Assert.Matches(new Regex(@"_musicBed\.Result = _previewLayers\.Music;\s*UpdatePreviewVoiceProtection\(\);"), Read("FreeVideoStudio.App", "VoiceOverWindow.axaml.cs"));
    }

    [Fact]
    public void MainApp_UsesTheSameVideoFader_SoEveryScreenHearsOneBalance()
    {
        string main = Read("FreeVideoStudio.App", "MainWindow.axaml.cs");
        Assert.Contains("videoBase = _musicWizardResult.VideoVolume;", main);
        Assert.Contains("private double MergerGameBalance() => _previewMuted ? 0.0 : _musicResult?.VideoVolume ?? 1.0;", Read("FreeVideoStudio.App", "VideoMergerWindow.EdlPreview.cs"));
    }
}
