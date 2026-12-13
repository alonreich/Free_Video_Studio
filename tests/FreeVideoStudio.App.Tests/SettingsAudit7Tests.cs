using System.IO;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class SettingsAudit7Tests
{
    private static string Xaml() =>
        File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "Controls", "SettingsWindow.axaml"));

    [Fact]
    public void SettingsCopy_SaysWhatTheControlsReallyDo()
    {
        string x = Xaml();
        Assert.Contains("Closing with unsaved work always asks", x);
        Assert.DoesNotContain("asks first before closing with work in progress", x);
        Assert.DoesNotContain("phone format, teammates and fades", x);
        Assert.Contains("Teammates are set with the other overlay parts above.", x);
        Assert.Contains("The AI model, which AI ZOOM choices to offer, AI accounts, the PC AI and the AI Voice.", x);
        Assert.DoesNotContain("Usage this session and the PC AI", x);
        Assert.Contains("Switch it on with Change mode… above.", x);
        Assert.DoesNotContain("Change… at the top of this tab", x);
        Assert.Contains("With a paid key, a scan estimated under about 5 cents starts by itself.", x);
        Assert.DoesNotContain("a scan under about 5 cents always starts by itself", x);
        Assert.DoesNotContain("Text=\"What you record\"", x);
        Assert.Contains("Text=\"Mask profile\"", x);
    }

    [Fact]
    public void SettingsPages_DropHintsThatRepeatTheHeading()
    {
        string x = Xaml();
        string[] gone =
        {
            "The sound that plays while a frame is frozen.",
            "When your video has music: how much the music gives way to your game sounds.",
            "AI keys are never put in the backup.\"",
            "Writes a title, caption and hashtags for each video you export.",
            "Puts a red ✕ on the timeline at each of your kills.",
            "Shows what is sent and the price before an AI run starts.",
        };
        Assert.All(gone, g => Assert.DoesNotContain(g, x));
        Assert.Contains("Your AI keys are left out on purpose.", x);
        Assert.True(x.Split("Classes=\"Info\"").Length - 1 >= 10);
        Assert.Contains(x.Split('\n'), l => l.Contains("AiEliminationTrackerCheckBox"));
    }
}
