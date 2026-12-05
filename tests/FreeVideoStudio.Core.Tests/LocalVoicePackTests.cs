using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Testing;
using NAudio.Wave;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class LocalVoicePackTests
{
    private static string Work(string name)
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "LocalVoicePack", name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void VoicePack_SharesTheExactRuntimePinsOfThePcTrackingPack()
    {
        foreach (string name in LocalVoicePackManifest.RuntimeFiles)
        {
            var voice = LocalVoicePackManifest.Files.Single(f => f.Name == name);
            var track = LocalAiPackManifest.Files.Single(f => f.Name == name);
            Assert.Equal(track, voice);
        }
    }

    [Fact]
    public void VoicePack_PinsEveryRequiredFile_WithAHashAndASize()
    {
        foreach (string name in LocalVoicePackManifest.RequiredNames.Append(LocalAiPackManifest.DirectMlFile))
        {
            var f = Assert.Single(LocalVoicePackManifest.Files, x => x.Name == name);
            Assert.True(f.Length > 0);
            Assert.Matches("^[0-9A-F]{64}$", f.Sha256);
            Assert.StartsWith("https://github.com/alonreich/Free_Video_Studio/releases/download/", f.Url);
        }
        Assert.Equal(LocalVoicePackManifest.Files.Count, LocalVoicePackManifest.Files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void VoicePack_InstallsBesideThePcTrackingPack_NeverInTheProgramFolder()
    {
        var paths = new ApplicationPaths(Work("paths"));
        Assert.Equal(Path.Combine(paths.LocalAiDirectory, "voice-v" + LocalVoicePackManifest.PackVersion), LocalVoicePack.InstallFolder(paths));
        Assert.NotEqual(LocalAiPack.InstallFolder(paths), LocalVoicePack.InstallFolder(paths));
    }

    [Fact]
    public void Check_NamesTheVoicePack_AndKeepsTheTrackingPackTextUnchanged()
    {
        string folder = Work("names");
        Assert.Contains("AI Voice pack has not been published", LocalAiPack.Check(folder, Array.Empty<LocalAiPackFile>(), LocalVoicePackManifest.PackName).Message);
        Assert.Equal("The Local AI pack has not been published yet. AI features keep using your online AI.", LocalAiPack.Check(folder, Array.Empty<LocalAiPackFile>()).Message);
        var one = new[] { new LocalAiPackFile("x.bin", "https://example.invalid/x.bin", 3, new string('0', 64)) };
        File.WriteAllBytes(Path.Combine(folder, "x.bin"), new byte[] { 1, 2, 3 });
        Assert.Contains("An AI Voice file (x.bin) is damaged", LocalAiPack.Check(folder, one, LocalVoicePackManifest.PackName).Message);
        Assert.Contains("A Local AI file (x.bin) is damaged", LocalAiPack.Check(folder, one).Message);
    }

    [Fact]
    public void ReusesRuntimeDlls_OnlyFromAVerifiedReadyTrackingPack()
    {
        string folder = Work("reuse");
        foreach (string name in LocalVoicePackManifest.RuntimeFiles) File.WriteAllBytes(Path.Combine(folder, name), new byte[] { 0 });
        Assert.Empty(LocalVoicePack.ReusableRuntimeFiles(new LocalAiPackStatus(LocalAiPackState.Ready, folder, "dev", Verified: false)));
        Assert.Empty(LocalVoicePack.ReusableRuntimeFiles(new LocalAiPackStatus(LocalAiPackState.Damaged, folder, "bad", Verified: true)));
        var reused = LocalVoicePack.ReusableRuntimeFiles(new LocalAiPackStatus(LocalAiPackState.Ready, folder, "ok", Verified: true));
        Assert.Equal(LocalVoicePackManifest.RuntimeFiles.OrderBy(n => n), reused.OrderBy(n => n));
        File.Delete(Path.Combine(folder, LocalAiPackManifest.DirectMlFile));
        Assert.Single(LocalVoicePack.ReusableRuntimeFiles(new LocalAiPackStatus(LocalAiPackState.Ready, folder, "ok", Verified: true)));
    }

    [Fact]
    public void DownloadSize_DropsTheSharedRuntimeWhenItIsReused()
    {
        long all = LocalVoicePackManifest.BytesToDownload(new HashSet<string>());
        long reuse = LocalVoicePackManifest.BytesToDownload(new HashSet<string>(LocalVoicePackManifest.RuntimeFiles));
        long runtime = LocalVoicePackManifest.Files.Where(f => LocalVoicePackManifest.RuntimeFiles.Contains(f.Name)).Sum(f => f.Length);
        Assert.Equal(LocalVoicePackManifest.TotalBytes, all);
        Assert.Equal(all - runtime, reuse);
        Assert.InRange(reuse / (1024.0 * 1024.0), 150, 190);
    }

    [Fact]
    public void WriteWav_IsA24kMono16BitFileThatNAudioReads()
    {
        string path = Path.Combine(Work("wav"), "line.wav");
        float[] samples = Enumerable.Range(0, 2400).Select(i => (float)Math.Sin(i * 0.05) * 0.5f).Append(float.NaN).Append(3f).ToArray();
        KokoroSynthesizer.WriteWav(path, samples);
        Assert.False(File.Exists(path + ".part"));
        using var reader = new WaveFileReader(path);
        Assert.Equal(24000, reader.WaveFormat.SampleRate);
        Assert.Equal(1, reader.WaveFormat.Channels);
        Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        Assert.Equal(samples.Length, reader.SampleCount);
        var frames = new byte[reader.Length];
        reader.ReadExactly(frames);
        Assert.Equal(0, BitConverter.ToInt16(frames, 2400 * 2));
        Assert.Equal(short.MaxValue, BitConverter.ToInt16(frames, 2401 * 2));
    }
}
