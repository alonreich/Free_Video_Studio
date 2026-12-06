using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AudioTrackAndDuckingTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    [AvaloniaFact]
    public void TrackPicker_ShowsOneButtonPerTrack_AndTheCurrentOneIsTheDefault()
    {
        var w = new AudioTrackDialogWindow();
        w.SetTracks(new[]
        {
            new AudioStreamInfo(0, 2, "eng", "Game", true),
            new AudioStreamInfo(1, 1, null, "Microphone", false),
            new AudioStreamInfo(2, 6, null, null, false),
        }, current: 1);
        Assert.Equal(new[] { "Game (stereo, eng)", "Microphone (mono)", "Track 3 (6 channels)" }, w.Rows.Select(r => r.Label));
        Assert.Equal(new[] { false, true, false }, w.Rows.Select(r => r.IsCurrent));
        Assert.Equal("Use sound track 3", w.Rows[2].AutomationName);
        Assert.Equal(-1, w.ChosenTrack);
        w.Rows[2].Choose.Execute(null);
        Assert.Equal(2, w.ChosenTrack);
    }

    [Fact]
    public void MainApp_AsksOnceForMultiTrackVideos_BeforeTheProjectHistoryStarts()
    {
        string main = Read("FreeVideoStudio.App", "MainWindow.axaml.cs");
        Assert.Matches(new Regex(@"ResetEditingStateForNewVideo\(\);\s*FreeVideoStudio\.Core\.Media\.AudioTrackChoice\.Set\(path, null\);"), main);
        Assert.Matches(new Regex(@"await ChooseAudioTrackAsync\(path\);\s*BeginProjectHistory\(\);"), main);
        Assert.Contains("if (streams.Count < 2 || !string.Equals(_loadedVideoPath, path, StringComparison.OrdinalIgnoreCase)) return;", main);
        Assert.Contains("_videoHost?.IpcClient?.SetPropertyAsync(\"aid\", FreeVideoStudio.Core.Media.AudioTrackChoice.MpvAid(path)).Forget();", main);
    }

    [Fact]
    public void ChosenTrack_IsSavedWithTheProject_AndRestoredBeforeThePlayerLoads()
    {
        Assert.Contains("public int? AudioTrack { get; init; }", Read("FreeVideoStudio.Core", "Project", "ProjectDocument.cs"));
        string session = Read("FreeVideoStudio.App", "Services", "ProjectSession.cs");
        Assert.Contains("AudioTrack = FreeVideoStudio.Core.Media.AudioTrackChoice.Get(path),", session);
        Assert.Matches(new Regex(@"AudioTrackChoice\.Set\(document\.Source\.FilePath, document\.Source\.AudioTrack\);\s*Apply\(document\);"), session);
        string restore = Read("FreeVideoStudio.App", "MainWindow.Restore.cs");
        int set = restore.IndexOf("AudioTrackChoice.Set(videoPath, document.Source.AudioTrack);", StringComparison.Ordinal);
        int load = restore.IndexOf("await ActiveVideoHost.IpcClient.LoadFileAsync(videoPath);", StringComparison.Ordinal);
        Assert.True(set > 0 && set < load, "the restored track must be pinned before the video loads");
        Assert.Contains("AudioTrackIndex = FreeVideoStudio.Core.Media.AudioTrackChoice.Get(_loadedVideoPath),", Read("FreeVideoStudio.App", "MainWindow.Export.cs"));
        Assert.Contains("worker.AudioTrackIndex = payload.AudioTrackIndex;", Read("FreeVideoStudio.App", "Services", "MainMediaController.cs"));
    }

    [Fact]
    public void CallDucking_IsOnlyRefused_WhileTheVoiceStudioIsOpen()
    {
        Assert.False(WindowsAudioSessionSync.WantsDuckingOptOut(voiceCaptureActive: false));
        Assert.True(WindowsAudioSessionSync.WantsDuckingOptOut(voiceCaptureActive: true));
        string sync = Read("FreeVideoStudio.App", "Infrastructure", "WindowsAudioSessionSync.cs");
        Assert.DoesNotContain("setDucking(control2, 1);", sync);
        Assert.Contains("ApplyDuckingPreference(WantsDuckingOptOut(capture));", sync);
        Assert.Contains("set { _voiceCaptureActive = value ? 1 : 0; Wake.Set(); }", sync);
        Assert.Contains("Wake.WaitOne(PollMs);", sync);
        string vo = Read("FreeVideoStudio.App", "VoiceOverWindow.axaml.cs");
        Assert.Contains("Infrastructure.WindowsAudioSessionSync.IsVoiceCaptureActive = true;", vo);
        Assert.Contains("Infrastructure.WindowsAudioSessionSync.IsVoiceCaptureActive = false;", vo);
    }
}
