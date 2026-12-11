using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class RecoveryMarkerWiringTests
{
    [Fact]
    public void RestoreWhoseMarkerCannotBeWritten_KeepsTheSnapshot_AndSaysSo()
    {
        string wire = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "MainWindow.Wireup.cs")).Replace("\r\n", "\n");
        int restore = wire.IndexOf("if (shouldRestore && _recovery.ActivateSafeMode())", StringComparison.Ordinal);
        int kept = wire.IndexOf("else if (shouldRestore && _recovery.CanRetryRestore)", restore, StringComparison.Ordinal);
        int discard = wire.IndexOf("_recovery.DiscardRecoveryState();", restore, StringComparison.Ordinal);
        Assert.True(restore >= 0 && kept > restore && discard > kept, "the marker-failed branch must come before the discard branch");
        string branch = wire[kept..discard];
        Assert.Contains("RecoveryManager.MarkerFirstTag", branch);
        Assert.Contains("NoticeKind.Error", branch);
        Assert.DoesNotContain("DiscardRecoveryState", branch);
    }
}
