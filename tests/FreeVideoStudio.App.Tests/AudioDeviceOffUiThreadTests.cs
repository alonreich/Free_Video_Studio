using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AudioDeviceOffUiThreadTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    [Fact]
    public async Task FreezeSound_OpensTheAudioDeviceOnAWorker_AndPlayReturnsAtOnce()
    {
        using var release = new ManualResetEventSlim(false);
        int callerThread = Environment.CurrentManagedThreadId, deviceThread = -1;
        using var preview = new FreezeSoundPreview
        {
            DeviceCountOverride = () => { deviceThread = Environment.CurrentManagedThreadId; release.Wait(5000); return 0; },
        };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        preview.Play(1.0, 0.5, FreezeSound.Church_Bell, 0);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"Play blocked the caller for {sw.ElapsedMilliseconds} ms");
        release.Set();
        await preview.LastStart!;
        Assert.NotEqual(-1, deviceThread);
        Assert.NotEqual(callerThread, deviceThread);
    }

    [Fact]
    public async Task StopBeforeTheDeviceIsReady_CancelsThePendingStart()
    {
        using var release = new ManualResetEventSlim(false);
        using var preview = new FreezeSoundPreview { DeviceCountOverride = () => { release.Wait(5000); return 1; } };
        preview.Play(1.0, 0.5, FreezeSound.Church_Bell, 0);
        var pending = preview.LastStart!;
        preview.Stop();
        release.Set();
        await pending;
        Assert.False(preview.HasOutput);
    }

    [Fact]
    public void SilentRequests_NeverStartAWorker()
    {
        using var preview = new FreezeSoundPreview { DeviceCountOverride = () => throw new InvalidOperationException("must not be asked") };
        preview.Play(1.0, 0.0, FreezeSound.Church_Bell, 0);
        preview.Play(0.0, 0.8, FreezeSound.Church_Bell, 0);
        Assert.Null(preview.LastStart);
    }

    [Fact]
    public void MainApp_BuildsVoiceOverTakesOffTheUiThread_AndDropsStaleLoads()
    {
        string main = Read("FreeVideoStudio.App", "MainWindow.axaml.cs");
        Assert.Contains("if (hasWav) LoadVoiceOverPreviewTakesAsync(takes).Forget();", main);
        Assert.Contains("var built = await Task.Run(() => BuildVoiceOverPreviewTakes(takes));", main);
        Assert.Matches(new Regex(@"if \(generation != _voiceOverTakesGeneration\)\s*\{\s*foreach \(var take in built\) Infrastructure\.PreviewAudioSync\.DisposeOffUiThread\(take\.Player, take\.Reader\);"), main);
        Assert.Matches(new Regex(@"private void DisposeVoiceOverPreviewTakes\(\)\s*\{\s*_voiceOverTakesGeneration\+\+;"), main);
        string apply = main[main.IndexOf("private void ApplyVoiceOverState", StringComparison.Ordinal)..main.IndexOf("private async Task LoadVoiceOverPreviewTakesAsync", StringComparison.Ordinal)];
        Assert.DoesNotContain("CreateVoicePlayer()", apply);
        Assert.DoesNotContain(".Init(", apply);
    }

    [Fact]
    public void FreezeSound_WaveOutIsOnlyCreatedInTheWorker()
    {
        string preview = Read("FreeVideoStudio.App", "Services", "FreezeSoundPreview.cs");
        string play = preview[preview.IndexOf("public void Play(", StringComparison.Ordinal)..preview.IndexOf("private void StartOnWorker(", StringComparison.Ordinal)];
        Assert.DoesNotContain("new WaveOut", play);
        Assert.DoesNotContain("WaveOut.DeviceCount", play);
        Assert.Contains("LastStart = System.Threading.Tasks.Task.Run(() => StartOnWorker(generation,", play);
    }
}
