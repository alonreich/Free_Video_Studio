using System;
using System.IO;
using System.Linq;
using FreeVideoStudio.App.Services;
using Xunit;
namespace FreeVideoStudio.App.Tests;
public sealed class DevFactoryResetTests
{
    [Fact]
    public void WipesOnlyTheThreeDevelopmentFoldersNeverProduction()
    {
        var targets = DevFactoryReset.TargetsFor(@"C:\Users\u\AppData\Local\FreeVideoStudio_DEV\data", @"C:\Users\u\AppData\Local\Temp");
        Assert.Equal(new[]
        {
            @"C:\Users\u\AppData\Local\FreeVideoStudio_DEV",
            @"C:\Users\u\AppData\Local\Temp\FreeVideoStudio_DEV",
            @"C:\Users\u\AppData\Local\Temp\Local\FreeVideoStudio_DEV",
        }, targets);
        Assert.All(targets, t => Assert.Equal(DevFactoryReset.DevFolderName, Path.GetFileName(t)));
    }
    [Theory]
    [InlineData(@"C:\Users\u\AppData\Local\FreeVideoStudio")]
    [InlineData(@"C:\Users\u\AppData\Local")]
    [InlineData(@"C:\Users\u\Music")]
    [InlineData(@"C:\Users\u\Videos\FreeVideoStudio")]
    [InlineData(@"C:\Program Files\FreeVideoStudio")]
    [InlineData(@"C:\")]
    public void RefusesAnythingThatIsNotADevelopmentFolder(string path)
        => Assert.NotNull(DevFactoryReset.Refusal(path));
    [Fact]
    public void HelperReallyDeletesTheSandboxFoldersOnlyAfterTheAppExitsAndThenRestarts()
    {
        string root = Path.Combine(FreeVideoStudio.Testing.TestArtifactDirectory.SuiteWork(FreeVideoStudio.Testing.TestOutputSuite.Name), "devreset-run-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(root, "home", DevFactoryReset.DevFolderName);
        string temp = Path.Combine(root, "temp", DevFactoryReset.DevFolderName);
        string keep = Path.Combine(root, "home", "keep-me.txt");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(home, "data")).FullName, "settings.json"), "{\"key\":\"x\"}");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(temp, "data", "logs")).FullName, "a.log"), "log");
        File.WriteAllText(keep, "not dev data");
        string marker = Path.Combine(root, "restarted.txt");
        using var app = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe", "-NoProfile -Command Start-Sleep -Seconds 3") { CreateNoWindow = true, UseShellExecute = false })!;
        var wiper = System.Threading.Tasks.Task.Run(() => DevFactoryReset.Execute(app.Id, new[] { home, temp }, "cmd.exe", $"/c echo restarted> \"{marker}\"", root));
        System.Threading.Thread.Sleep(1200);
        Assert.False(app.HasExited);
        Assert.True(Directory.Exists(home), "deleted while the app was still running");
        Assert.True(wiper.Wait(30000));
        Assert.Equal(0, wiper.Result);
        for (int i = 0; i < 50 && !File.Exists(marker); i++) System.Threading.Thread.Sleep(100);
        Assert.False(Directory.Exists(home));
        Assert.False(Directory.Exists(temp));
        Assert.True(File.Exists(keep));
        Assert.True(File.Exists(marker), "the app was not restarted");
    }

    [Fact]
    public void HelperDeletesNothingWhenTheAppDoesNotExitOrATargetIsNotADevFolder()
    {
        string root = Path.Combine(FreeVideoStudio.Testing.TestArtifactDirectory.SuiteWork(FreeVideoStudio.Testing.TestOutputSuite.Name), "devreset-stay-" + Guid.NewGuid().ToString("N"));
        string home = Directory.CreateDirectory(Path.Combine(root, DevFactoryReset.DevFolderName)).FullName;
        string other = Directory.CreateDirectory(Path.Combine(root, "FreeVideoStudio")).FullName;
        string marker = Path.Combine(root, "restarted.txt");
        Assert.Equal(1, DevFactoryReset.Execute(Environment.ProcessId, new[] { home }, "cmd.exe", $"/c echo x> \"{marker}\"", root, waitMs: 300));
        Assert.Equal(2, DevFactoryReset.Execute(-1, new[] { home, other }, "cmd.exe", $"/c echo x> \"{marker}\"", root));
        Assert.True(Directory.Exists(home));
        Assert.True(Directory.Exists(other));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void ButtonLivesOnTheEmptyStartScreenHiddenUntilADevRunShowsIt()
    {
        string xaml = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "MainWindow.axaml"));
        int overlay = xaml.IndexOf("Name=\"UploadOverlay\"", StringComparison.Ordinal);
        int button = xaml.IndexOf("Name=\"DevFactoryResetButton\"", StringComparison.Ordinal);
        int overlayEnd = xaml.IndexOf("</Border>", xaml.IndexOf("Name=\"UploadDropCard\"", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(overlay > 0 && button > overlay && button < overlayEnd, "the dev button must sit on the start screen, which hides once a video loads");
        string tag = xaml.Substring(button, xaml.IndexOf('>', button) - button);
        Assert.Contains("IsVisible=\"False\"", tag);
        Assert.Contains("HorizontalAlignment=\"Right\"", tag);
        Assert.Contains("VerticalAlignment=\"Top\"", tag);
        Assert.Contains("Classes=\"Danger\"", tag);
        string code = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "MainWindow.QuickStart.cs"));
        Assert.Contains("DevFactoryReset.IsAvailable", code);
        Assert.False(DevFactoryReset.IsAvailable, "an installed or test build must never offer the wipe");
    }
}
