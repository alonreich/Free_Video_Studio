using System.IO;
using System.Linq;
using FreeVideoStudio.App.Infrastructure;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class WindowsVolumeMixerSyncTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    [Theory]
    [InlineData(100, 1.0f)]
    [InlineData(79, 0.493039f)]
    [InlineData(50, 0.125f)]
    [InlineData(0, 0.0f)]
    public void AppPosition_IsTheCubeOfTheSessionLevel(int position, float level)
    {
        Assert.Equal(level, SessionVolumeMirror.LevelFor(position), 4);
        Assert.Equal(position, SessionVolumeMirror.PositionFor(SessionVolumeMirror.LevelFor(position)));
    }

    [Fact]
    public void NewSession_IsHealedToTheAppVolume_SoAnOldWindowsLevelCanNeverQuietlyWin()
    {
        var m = new SessionVolumeMirror();
        var push = m.Acquired(0.2f, false, 70, false);
        Assert.Equal(SessionVolumeMirror.LevelFor(70), push.Level!.Value, 5);
        Assert.Null(push.Muted);
        Assert.False(m.Acquired(SessionVolumeMirror.LevelFor(70), false, 70, false).Any);
        Assert.True(m.Acquired(SessionVolumeMirror.LevelFor(70), true, 70, false).Muted is false);
    }

    [Fact]
    public void AppSlider_MovesTheMixer_OnlyWhenItReallyChanged()
    {
        var m = new SessionVolumeMirror();
        m.Acquired(1f, false, 100, false);
        Assert.False(m.AppWants(100, 0).Any);
        var push = m.AppWants(50, -1);
        Assert.Equal(0.125f, push.Level!.Value, 5);
        Assert.Null(push.Muted);
        Assert.True(m.AppWants(-1, 1).Muted is true);
        Assert.False(m.AppWants(50, 1).Any);
    }

    [Fact]
    public void Mixer_MovesTheAppSlider_AndItsMute()
    {
        var m = new SessionVolumeMirror();
        m.Acquired(1f, false, 100, false);
        var change = m.Read(0.5f, false, voiceCaptureActive: false);
        Assert.Equal(79, change.AppPosition);
        Assert.Null(change.AppMuted);
        Assert.False(m.Read(0.5f, false, false).Any);
        Assert.True(m.Read(0.5f, true, false).AppMuted is true);
        Assert.False(m.AppWants(79, 1).Any);
    }

    [Fact]
    public void ReadingBackOurOwnLevel_IsNotTreatedAsAMixerMove()
    {
        var m = new SessionVolumeMirror();
        m.Acquired(1f, false, 100, false);
        m.AppWants(63, -1);
        Assert.False(m.Read(SessionVolumeMirror.LevelFor(63) + 0.001f, false, false).Any);
    }

    [Fact]
    public void WhileRecording_ADriverDuckIsUndone_NotCopiedIntoTheAppSlider()
    {
        var m = new SessionVolumeMirror();
        m.Acquired(1f, false, 80, false);
        var change = m.Read(0.1f, false, voiceCaptureActive: true);
        Assert.Null(change.AppPosition);
        Assert.Equal(SessionVolumeMirror.LevelFor(80), change.RestoreLevel!.Value, 5);
        Assert.Equal(90, m.Read(SessionVolumeMirror.LevelFor(90), false, voiceCaptureActive: true).AppPosition);
    }

    [Fact]
    public void Sync_CarriesTheMaster_InsteadOfPinningTheSessionToFullVolume()
    {
        string src = Read("FreeVideoStudio.App", "Infrastructure", "WindowsAudioSessionSync.cs");
        Assert.DoesNotContain("setMaster(volume, 1.0f, &ctx);", src);
        Assert.Contains("MarkSystemApplied(true);", src);
        Assert.Contains("if (volume != IntPtr.Zero && !Heal(volume, mirror)) DropSession(ref volume);", src);
        Assert.Contains("!string.Equals(now, deviceId, StringComparison.Ordinal)", src);
        Assert.Contains("Interlocked.Exchange(ref _suppressPosition, p);", src);
        Assert.Contains("_sessionControl = SessionControl(manager);", src);
    }

    [Fact]
    public void WithTheSessionCarryingTheMaster_PlayersAndSoundsApplyOnlyTheirBalance()
    {
        Assert.Contains("GlobalMuted ? 0.0 : MasterAppliedBySystem ? 1.0 : PerceptualGain(GlobalMasterVolume);",
            File.ReadAllText(RepoRoot.SourcePath("src", "FreeVideoStudio.Core", "Media", "MpvIpcClient.cs")));
    }
}
