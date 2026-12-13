using System;
using System.IO;
using System.Linq;
using FreeVideoStudio.App;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiAudit14Tests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(RepoRoot.SourcePath(new[] { "src", "FreeVideoStudio.App" }.Concat(parts).ToArray()));

    private static AppSettings ClaudePlan()
    {
        var s = new AppSettings { AiDefaultUsage = new AiUsageConfig(AiVendor.Anthropic, "sonnet") };
        s.SetUsesSubscription(AiVendor.Anthropic, true);
        return s;
    }

    [Fact]
    public void Settings_CountsAConnectedPlanAsReady_WithoutAKey()
    {
        var vm = new SettingsViewModel(ClaudePlan(), "", Array.Empty<string>());
        Assert.True(vm.AiViralReady);
        Assert.True(vm.AiKillTrackerReady);
        Assert.True(vm.AiOnlineReady);
        Assert.False(vm.AiNeedsKey);
        var none = new SettingsViewModel(new AppSettings { AiDefaultUsage = new AiUsageConfig(AiVendor.Anthropic, "sonnet") }, "", Array.Empty<string>());
        Assert.True(none.AiNeedsKey);
    }

    [Fact]
    public void Settings_PicksUpAPlanChosenWhileTheWindowIsOpen()
    {
        var vm = new SettingsViewModel(new AppSettings { AiDefaultUsage = new AiUsageConfig(AiVendor.Anthropic, "sonnet") }, "", Array.Empty<string>());
        Assert.True(vm.AiNeedsKey);
        vm.AdoptStoredAi(ClaudePlan());
        Assert.False(vm.AiNeedsKey);
        Assert.True(vm.AiViralReady);
    }

    [Fact]
    public void EditCaptions_OpensTheKeptLines_AndNeverStartsAnAiRun()
    {
        var kept = new CaptionTrack(Lines: [new CaptionLine(1, 1, 3, "Here we go")]);
        Assert.True(GranularSpeedEditorWindow.OpensKeptCaptions(false, false, kept));
        Assert.False(GranularSpeedEditorWindow.OpensKeptCaptions(true, false, kept));
        Assert.False(GranularSpeedEditorWindow.OpensKeptCaptions(false, true, kept));
        Assert.False(GranularSpeedEditorWindow.OpensKeptCaptions(false, false, null));
        string run = Src("GranularSpeedEditorWindow.AiCommentary.cs");
        Assert.Contains("if (OpensKeptCaptions(_isAiCommentaryPreviewing, _aiCommentaryRunning, _edit.CaptionTrack)) EditKeptCaptions();", run);
        Assert.Contains("_editingKeptCaptions ? WriteNewCaptionsWithAi : null", Src("GranularSpeedEditorWindow.CaptionReview.cs"));
        Assert.Contains("Nothing is sent to the AI", GranularSpeedEditorWindow.EditCaptionsTip);
        Assert.Contains("Write new captions with AI", AiCaptionReviewWindow.WriteNewLabel);
        Assert.Contains("Cancel my changes", AiCaptionReviewWindow.CancelEditLabel);
    }

    [Fact]
    public void CaptionTexts_NoLongerSayNoVoice_WhenSpeakItIsOn()
    {
        Assert.Contains("graphics card", GranularSpeedEditorWindow.VoiceSentNote(true));
        Assert.Equal(string.Empty, GranularSpeedEditorWindow.VoiceSentNote(false));
        Assert.Contains("Speak it", GranularSpeedEditorWindow.NewCaptionsTip);
        foreach (string text in new[] { Src("GranularSpeedEditorWindow.AiCommentary.cs"), Src("GranularSpeedEditorWindow.axaml") })
        {
            Assert.DoesNotContain("no voice created", text);
            Assert.DoesNotContain("does not create a voice", text);
        }
    }

    [Fact]
    public void FirstStart_WithNothingFound_OpensTheFreeKeySteps()
    {
        Assert.True(AiConnectWindow.StartupOpensKeySteps(anyToolFound: false));
        Assert.False(AiConnectWindow.StartupOpensKeySteps(anyToolFound: true));
        Assert.Contains("ConnectFirstTimeAsync(owner);", Src("Controls", "AiConnectWindows.cs"));
    }

    [Fact]
    public void Chooser_NamesTheRealButton_WhenAToolIsMissing()
    {
        string line = AiConnectWindow.InstallFirstLine("Claude Code");
        Assert.Contains("Press Get Claude Code", line);
        Assert.DoesNotContain("Done opens", Src("Controls", "AiConnectWindows.cs"));
    }

    [Fact]
    public void MainKillChip_OffersTryAgain_AfterFailureOrCancel_AndHasARealCancelButton()
    {
        Assert.StartsWith("↻ Try again", MainWindow.TryAgainChipText("AI kill scan cancelled"));
        string src = Src("MainWindow.AiElimination.cs");
        Assert.Contains("OfferKillScanRetry(path, \"AI kill scan cancelled\", false);", src);
        Assert.Contains("OfferKillScanRetry(videoPath, $\"AI kill scan failed:", src);
        Assert.Contains("var cancelBtn = new Button", src);
        Assert.Contains("AutomationProperties.SetName(cancelBtn, CancelScanName);", src);
        Assert.DoesNotContain("Google requests used today: {AiUsageMeter.GoogleRequestsToday()})\"", src);
    }

    [Fact]
    public void MergerTips_DoNotAskForOneClipBlocks()
    {
        Assert.DoesNotContain("inside a single clip", Src("GranularSpeedEditorWindow.AiCommentary.cs"));
        Assert.DoesNotContain("inside a single clip", Src("GranularSpeedEditorWindow.AiZoom.cs"));
        Assert.Contains("split at the clip edge", GranularSpeedEditorWindow.MergeZoomTip);
    }

    [Fact]
    public void CaptionsFeature_HasOneNameOnScreen()
    {
        foreach (string file in new[] { "GranularSpeedEditorWindow.axaml", Path.Combine("Controls", "AiCommentaryDialogWindow.axaml"), Path.Combine("Controls", "SettingsWindow.axaml"), Path.Combine("Controls", "SettingsWindow.LocalAi.cs") })
        {
            string text = Src(file);
            Assert.DoesNotContain("AI COMMENTARY", text);
            Assert.DoesNotContain("AI Commentary", text);
        }
    }

    [Fact]
    public void PlanUsers_AreToldAboutTheirTool_NotAKey()
    {
        Assert.Contains("Claude Code", AiAccountFix.NotWorkingShort(ClaudePlan(), AiVendor.Anthropic));
        var keyed = new AppSettings { GeminiApiKey = "AI" + "za" + new string('x', 35) };
        Assert.Contains("key does not work", AiAccountFix.NotWorkingShort(keyed, AiVendor.Google));
        string wand = Src("CropToolWindow.MagicWand.cs");
        Assert.DoesNotContain("Fix AI key", wand);
        Assert.Contains("AiAccountFix.NotWorkingShort(s, cfg.Vendor)", wand);
    }

    [Fact]
    public void SettingsAi_KeepsAdvancedCardsUnderAdvanced()
    {
        Assert.False(SettingsWindow.AccountsCardOnTop(1));
        Assert.True(SettingsWindow.AccountsCardOnTop(2));
        string xaml = Src("Controls", "SettingsWindow.axaml");
        int advanced = xaml.IndexOf("Name=\"AiAdvancedHost\"", StringComparison.Ordinal);
        Assert.True(advanced > 0);
        Assert.True(xaml.IndexOf("Name=\"AiZoomModelsCard\"", StringComparison.Ordinal) > advanced);
        int killTip = xaml.IndexOf("Name=\"AiEliminationTrackerCheckBox\"", StringComparison.Ordinal);
        int tipStart = xaml.IndexOf("ToolTip.Tip=\"", killTip, StringComparison.Ordinal) + 13;
        Assert.True(xaml.IndexOf('"', tipStart) - tipStart < 260);
    }

    [Fact]
    public void RepeatCaptions_AskOneQuestion_WithTheRunDetails()
    {
        string message = GranularSpeedEditorWindow.ReuseOrSendMessage("Sent to Google Gemini: 10 s of video");
        Assert.Contains("for free", message);
        Assert.Contains("Sent to Google Gemini", message);
        Assert.Contains("!askedAboutRun && !await AiRunApproval.ConfirmAsync(", Src("GranularSpeedEditorWindow.AiCommentary.cs"));
    }
}
