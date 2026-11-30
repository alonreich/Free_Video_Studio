using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Testing;
using SkiaSharp;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AuditHardeningAppTests
{
    private static string WorkDir(string name)
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "AuditHardening", name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string WritePng(string path, int width = 64, int height = 36)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private sealed class FakeExtractor : IStillFrameExtractor
    {
        public Exception? Throw { get; init; }

        public Task ExtractAsync(string videoPath, double timeSec, string outputPath, CancellationToken cancellationToken)
        {
            if (Throw != null) throw Throw;
            WritePng(outputPath);
            return Task.CompletedTask;
        }
    }

    [AvaloniaFact]
    public async Task FrameSource_ReplacesAnExistingFrameAndDeletesTheCandidate()
    {
        string dir = WorkDir("replace");
        string existing = WritePng(Path.Combine(dir, "frame1.png"), 8, 8);
        var source = new AiPickerFrameSource(new FakeExtractor(), () => dir);

        PickerFrame? frame = await source.FetchAsync("video.mp4", 1.0, existing, CancellationToken.None);

        Assert.NotNull(frame);
        Assert.Equal(existing, frame!.Path);
        Assert.Empty(Directory.GetFiles(dir, "cand_next_*"));
        Assert.Empty(source.OwnedPaths);
        frame.Bitmap.Dispose();
    }

    [AvaloniaFact]
    public async Task FrameSource_OwnsNewFramesAndDeletesThemOnRequest()
    {
        string dir = WorkDir("own");
        var source = new AiPickerFrameSource(new FakeExtractor(), () => dir);

        PickerFrame? frame = await source.FetchAsync("video.mp4", 2.0, null, CancellationToken.None);

        Assert.NotNull(frame);
        Assert.Single(source.OwnedPaths);
        frame!.Bitmap.Dispose();
        source.DeleteOwned();
        Assert.False(File.Exists(frame.Path));
    }

    [Fact]
    public async Task FrameSource_CleansUpWhenExtractionFailsOrNothingDecodes()
    {
        string dir = WorkDir("fail");
        var failing = new AiPickerFrameSource(new FakeExtractor { Throw = new IOException("ffmpeg failed") }, () => dir);
        await Assert.ThrowsAsync<IOException>(() => failing.FetchAsync("video.mp4", 1.0, null, CancellationToken.None));

        var undecodable = new AiPickerFrameSource(new FakeExtractor(), () => dir, _ => null);
        Assert.Null(await undecodable.FetchAsync("video.mp4", 1.0, null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(dir, "cand_next_*"));
    }

    [Fact]
    public async Task FrameSource_RejectsImpossibleTimesBeforeDoingAnyWork()
    {
        var source = new AiPickerFrameSource(new FakeExtractor(), () => WorkDir("time"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => source.FetchAsync("video.mp4", double.NaN, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => source.FetchAsync("video.mp4", -1, null, CancellationToken.None));
    }

    [AvaloniaFact]
    public void SubjectPicker_DisposesEveryPictureItCreatedWhenItCloses()
    {
        string dir = WorkDir("picker");
        string f1 = WritePng(Path.Combine(dir, "f1.png"), 1280, 720);
        string f2 = WritePng(Path.Combine(dir, "f2.png"), 1280, 720);
        string f3 = WritePng(Path.Combine(dir, "f3.png"), 1280, 720);
        var subjects = new List<DiscoveredSubject>
        {
            new() { Id = 1, Label = "Player", FrameIndex = 1, Xmin = 200, Ymin = 200, Xmax = 350, Ymax = 500 },
        };
        var picker = new AiSubjectPickerWindow(new AiDiscoveryResult(subjects, f1, f2, f3, 1.0, 2.0, 3.0, 0), 0, 4.0, isLocalFreeMode: false);
        Assert.True(picker.OwnedBitmapCountForTesting >= 3);

        typeof(AiSubjectPickerWindow).GetMethod("OnPickerClosed", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(picker, null);

        Assert.Equal(0, picker.OwnedBitmapCountForTesting);
    }

    [Fact]
    public void DiscoveredSubject_IsImmutableAndKeepsReferenceIdentity()
    {
        var a = new DiscoveredSubject { Id = 1, Label = "x", FrameIndex = 1 };
        var b = new DiscoveredSubject { Id = 1, Label = "x", FrameIndex = 1 };
        Assert.NotEqual(a, b);
        var anchor = new DiscoveredSubject { Id = 2 };
        DiscoveredSubject corrected = a.WithAnchor(anchor);
        Assert.Null(a.AdditionalAnchors);
        Assert.Same(anchor, Assert.Single(corrected.AdditionalAnchors!));
        Assert.All(typeof(DiscoveredSubject).GetProperties(), p =>
            Assert.True(p.SetMethod is null || p.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Any(m => m.Name == "IsExternalInit"), p.Name));
    }

    private sealed class FakeStore : ISettingsStore
    {
        public bool Result { get; init; }
        public int Calls { get; private set; }
        public AppSettings Current { get; } = new();
        public bool TryUpdate(Action<AppSettings> patch) { Calls++; return Result; }
    }

    private sealed class FakePack : ILocalAiPackInstaller
    {
        public bool IsPublished => true;
        public bool IsReady => false;
        public Task<LocalAiPackStatus> InstallAsync(Action<LocalAiInstallProgress>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public async Task AiModeSetup_ReportsAFailedSaveInsteadOfPretendingItWorked()
    {
        var store = new FakeStore { Result = false };
        var setup = new AiModeSetupService(store, new FakePack());
        Assert.False(await setup.SaveModeAsync(AiMode.Hybrid));
        Assert.Equal(1, store.Calls);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => setup.SaveModeAsync(AiMode.NotChosen));
        Assert.True(setup.NeedsPcDownload(AiMode.LocalOnly));
        Assert.False(setup.NeedsPcDownload(AiMode.OnlineOnly));
    }

    [Fact]
    public void SettingsNotSavedMessage_SaysWhatStoppedAndWhatStillWorks()
    {
        string text = SettingsManager.NotSavedMessage("Your AI choice");
        Assert.StartsWith("Your AI choice could not be saved", text);
        Assert.Contains("Everything else still works", text);
    }

    [Fact]
    public void VideoView_HasNoFinalizerThatWouldTearDownOnTheWrongThread()
    {
        MethodInfo? finalizer = typeof(MpvVideoView).GetMethod("Finalize", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.Null(finalizer);
    }
}
