using System.IO;
using System.Linq;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class UiSoundDeviceRetryTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    [Fact]
    public void AFailedDevice_IsRetriedAfterTheBackOff_NotDisabledForTheSession()
    {
        var gate = new UiSoundEffect.DeviceRetryGate();
        Assert.True(gate.CanTry(1_000));
        Assert.True(gate.Failed(1_000));
        Assert.False(gate.CanTry(1_000 + UiSoundEffect.DeviceRetryGate.RetryMs - 1));
        Assert.True(gate.CanTry(1_000 + UiSoundEffect.DeviceRetryGate.RetryMs));
    }

    [Fact]
    public void RepeatedFailures_LogOnce_UntilTheDeviceWorksAgain()
    {
        var gate = new UiSoundEffect.DeviceRetryGate();
        Assert.True(gate.Failed(0));
        Assert.False(gate.Failed(20_000));
        gate.Succeeded();
        Assert.True(gate.CanTry(20_001));
        Assert.True(gate.Failed(30_000));
    }

    [Fact]
    public void Engine_NoLongerLatchesAFailureForTheWholeSession()
    {
        string src = Read("FreeVideoStudio.App", "UiSoundEffect.cs");
        Assert.DoesNotContain("_engineFailed", src);
        Assert.DoesNotContain("disabled for this session", src);
        Assert.Contains("_deviceGate.Succeeded();", src);
        Assert.True(src.Split("_deviceGate.CanTry(Environment.TickCount64)").Length - 1 >= 3);
    }
}
