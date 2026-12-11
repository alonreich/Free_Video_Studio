using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AiAudit13Tests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(RepoRoot.SourcePath(new[] { "src", "FreeVideoStudio.App" }.Concat(parts).ToArray()));

    private static IReadOnlyList<AiConnectionOption> FreshOptions(bool toolFound = false)
        => AiProviderSwitch.Options(new AppSettings(), _ => toolFound, (_, _) => false);

    [Fact]
    public void Chooser_DoesNotMarkAnythingInUse_WhenNothingIsConnected()
    {
        var options = FreshOptions();
        Assert.Contains(options, o => o.InUse);
        Assert.DoesNotContain(options, AiConnectWindow.ShowsInUse);
        Assert.Contains("ShowsInUse(o)", Src("Controls", "AiConnectWindows.cs"));
    }

    [Fact]
    public void Chooser_StartsOnTheFreeGoogleKey_WhenNoPlanToolIsFound()
    {
        var options = FreshOptions();
        var start = AiConnectWindow.StartOption(options, firstRun: true, prefer: null, avoid: null);
        Assert.NotNull(start);
        Assert.Equal(AiVendor.Google, start!.Vendor);
        Assert.False(start.Subscription);
        Assert.Contains(AiConnectWindow.FreeStartBadge, AiConnectWindow.WayTitle(start, options));
    }

    [Fact]
    public void Chooser_KeepsTheFoundPlanAsTheDefault_AndDropsTheFreeBadge()
    {
        var options = FreshOptions(toolFound: true);
        var start = AiConnectWindow.StartOption(options, firstRun: true, prefer: null, avoid: null);
        Assert.True(start!.Subscription);
        Assert.Equal(AiVendor.Anthropic, start.Vendor);
        var googleKey = options.First(o => o.Vendor == AiVendor.Google && !o.Subscription);
        Assert.DoesNotContain(AiConnectWindow.FreeStartBadge, AiConnectWindow.WayTitle(googleKey, options));
    }

    [Fact]
    public void Chooser_SpeaksPlainly()
    {
        var options = FreshOptions();
        Assert.Contains("You only do this once", AiConnectWindow.IntroLine);
        foreach (var o in options)
        {
            string title = AiConnectWindow.WayTitle(o, options);
            Assert.DoesNotContain("API", title);
            Assert.DoesNotContain("CLI", title);
            Assert.DoesNotContain("Codex", title);
        }
        Assert.StartsWith("I already pay for Claude", AiConnectWindow.WayTitle(options.First(o => o.Vendor == AiVendor.Anthropic && o.Subscription), options));
    }

    [Fact]
    public void FirstTime_GoesStraightToTheKeySteps_OnlyWhenNothingIsConnectedAndNoToolIsFound()
    {
        var empty = new AppSettings();
        Assert.True(AiConnectWindow.GoesStraightToKey(empty, anyToolFound: false));
        Assert.False(AiConnectWindow.GoesStraightToKey(empty, anyToolFound: true));
        var withKey = new AppSettings();
        withKey.SetApiKey(AiVendor.Google, "AIza" + new string('x', 35));
        Assert.False(AiConnectWindow.GoesStraightToKey(withKey, anyToolFound: false));
        string src = Src("Controls", "AiConnectWindows.cs");
        Assert.Contains("OffersOtherWays = true", src);
        Assert.Contains("if (wizard.WantsOtherWays) return await OpenAsync(owner, firstRun: true);", src);
    }

    [Fact]
    public void Chooser_ReportsTheCompanyWhoseKeyWasReallySaved()
    {
        Func<AiVendor, bool> onlyGoogle = v => v == AiVendor.Google;
        Assert.Equal(AiVendor.Google, AiConnectWindow.KeySavedBy(AiVendor.Google, AiVendor.Anthropic, onlyGoogle));
        Assert.Null(AiConnectWindow.KeySavedBy(null, AiVendor.Anthropic, onlyGoogle));
        Assert.Equal(AiVendor.Anthropic, AiConnectWindow.KeySavedBy(null, AiVendor.Anthropic, _ => true));
    }

    [Fact]
    public void OnlineFeatures_DoNotAskHowAiShouldWork_OnlyPcOnlyModeIsQuestioned()
    {
        Assert.False(AiSetupWizardWindow.OnlineFeatureNeedsModeChange(AiMode.NotChosen));
        Assert.False(AiSetupWizardWindow.OnlineFeatureNeedsModeChange(AiMode.OnlineOnly));
        Assert.False(AiSetupWizardWindow.OnlineFeatureNeedsModeChange(AiMode.Hybrid));
        Assert.True(AiSetupWizardWindow.OnlineFeatureNeedsModeChange(AiMode.LocalOnly));
        string src = Src("Controls", "AiSetupWizardWindow.axaml.cs");
        int start = src.IndexOf("public static async Task<bool> EnsureApiKeyConfiguredAsync", StringComparison.Ordinal);
        int end = src.IndexOf("internal static Task<bool> FixKeyAsync", start, StringComparison.Ordinal);
        Assert.DoesNotContain("EnsureSetUpAsync", src[start..end]);
    }

    [Fact]
    public void ModeWindow_PreselectsTheRecommendedChoice_AndNeverDownloads()
    {
        string src = Src("Controls", "AiModeWindow.cs");
        Assert.Contains("if (Selected() == AiMode.NotChosen) (_pcAvailable ? _both : _online).IsChecked = true;", src);
        Assert.DoesNotContain("DownloadAsync", src);
        Assert.Contains("downloads only when AI Zoom first needs it", src);
    }

    [Fact]
    public void PlanTexts_NoLongerSayAPlanCannotBeUsed()
    {
        Assert.DoesNotContain("cannot", AiSetupWizardWindow.ClaudePlanNote);
        Assert.Contains("I already pay for Claude", AiSetupWizardWindow.ClaudePlanNote);
        Assert.Contains("I already pay for ChatGPT", AiSetupWizardWindow.ChatGptPlanNote);
        foreach (string file in new[] { "AiSetupWizardWindow.axaml", "AiSetupWizardWindow.axaml.cs", "SettingsWindow.axaml" })
        {
            string text = Src("Controls", file);
            Assert.DoesNotContain("cannot be used in other apps", text);
            Assert.DoesNotContain("cannot be used here yet", text);
        }
    }

    [Fact]
    public void KeyWindow_HidesTheCompanyButtons_WhenTheCompanyWasAlreadyChosen()
    {
        string src = Src("Controls", "AiSetupWizardWindow.axaml.cs");
        Assert.Contains("pickRow.IsVisible = !companyFixed;", src);
        Assert.Contains("bool companyFixed = !chooseCompanyFirst;", src);
        Assert.Contains("Name=\"VendorButtonsRow\"", Src("Controls", "AiSetupWizardWindow.axaml"));
    }

    [Fact]
    public void ChatGptSignIn_IsHiddenUntilOpenAiApproves()
    {
        Assert.False(AiSetupWizardWindow.ShowsChatGptCard(canOffer: false, signedIn: false));
        Assert.True(AiSetupWizardWindow.ShowsChatGptCard(canOffer: false, signedIn: true));
        Assert.True(AiSetupWizardWindow.ShowsChatGptCard(canOffer: true, signedIn: false));
        Assert.DoesNotContain("\"Coming soon\"", Src("Controls", "SettingsWindow.AiTracking.cs"));
    }

    [Fact]
    public void Settings_HasOneWayToChooseTheAi_AndSaysWhatIsInUse()
    {
        var s = new AppSettings();
        Assert.Equal("Using: no AI connected yet", SettingsWindow.InUseText(s, onlineOff: false));
        Assert.Contains("this PC only", SettingsWindow.InUseText(s, onlineOff: true));
        s.SetApiKey(AiVendor.Google, "AIza" + new string('y', 35));
        Assert.Equal("Using: Gemini (Google) with a key", SettingsWindow.InUseText(s, onlineOff: false));
        string xaml = Src("Controls", "SettingsWindow.axaml");
        Assert.DoesNotContain("AiDefaultUseRecommendedBtn", xaml);
        Assert.DoesNotContain("three short steps to get a key", xaml);
    }

    [Fact]
    public void CropTool_UsesTheSameAiChooserAsTheOtherScreens()
    {
        string xaml = Src("CropToolWindow.axaml");
        Assert.Contains("<controls:AiChooserButton Name=\"CropToolAiChooserBtn\"", xaml);
        Assert.DoesNotContain("⚙ AI", xaml);
    }

    [Fact]
    public void MergerKillScan_OffersTryAgain_AfterCancelAndFailure()
    {
        string src = Src("VideoMergerWindow.Effects.cs");
        Assert.Contains("OfferRetry(\"AI kill scan cancelled\"", src);
        Assert.Contains("OfferRetry($\"AI kill scan failed:", src);
        Assert.Contains("CreateLinkedTokenSource(editorCts.Token)", src);
        Assert.Equal("↻ Try again", VideoMergerWindow.TryAgainLabel);
    }

    [Fact]
    public void CaptionsIntro_MentionsTheVoiceOnlyWhenItIsOffered()
    {
        Assert.Contains("Speak it", AiCommentaryOptionsViewModel.IntroFor(true));
        Assert.DoesNotContain("voice", AiCommentaryOptionsViewModel.IntroFor(false), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("{Binding IntroText}", Src("Controls", "AiCommentaryDialogWindow.axaml"));
    }

    [Fact]
    public void GoogleKeyCosts_SayFreePlanFirst_OtherCompaniesSayTheirPrice()
    {
        var est = new AiEstimatedUsage(5000, 500, 0.02m);
        string google = AiCostEstimator.PlainCost(est, AiVendor.Google, "gemini-3.8-flash");
        Assert.StartsWith("Free on Google's free plan", google);
        Assert.Contains("if billing is on", google);
        Assert.StartsWith("free on Google's free plan", AiCostEstimator.PlainCostShort(est, AiVendor.Google, "gemini-3.8-flash"));
        Assert.StartsWith("Costs", AiCostEstimator.PlainCost(est, AiVendor.Anthropic, "claude-sonnet-5-5"));
    }

    [Fact]
    public void RewriteNotice_HasNoModelIdOrTokens()
    {
        string notice = GranularSpeedEditorWindow.RewriteNotice(3, AiVendor.Google);
        Assert.Equal("Rewriting line #3 with Gemini (Google)…", notice);
        Assert.DoesNotContain("token", notice);
    }

    [Fact]
    public void SessionLine_IsPlainAndSitsOnTheStatusCard()
    {
        Assert.StartsWith("This session:", AiUsageMeter.SessionPlainLine());
        Assert.DoesNotContain("token", AiUsageMeter.SessionPlainLine());
        string xaml = Src("Controls", "SettingsWindow.axaml");
        Assert.True(xaml.IndexOf("Name=\"AiSessionUsageText\"", StringComparison.Ordinal) < xaml.IndexOf("Name=\"AiModeCard\"", StringComparison.Ordinal));
    }

    [Fact]
    public void AiZoomStart_SaysWhatEachChoiceDoes()
    {
        Assert.Equal("The AI finds who to follow.", AiZoomStartWindow.CloudWhatLine);
        Assert.Equal("You click the player in a few pictures.", AiZoomStartWindow.LocalWhatLine);
        string src = Src("Controls", "AiZoomStartWindow.cs");
        Assert.Contains("findCost, CloudWhatLine);", src);
        Assert.Contains("LocalWhatLine);", src);
    }

    [Fact]
    public async Task StoryOverview_IsAskedOnce_ThenReusedForTheSamePictures()
    {
        byte seed = (byte)Random.Shared.Next(1, 250);
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "AiAudit13Story");
        Directory.CreateDirectory(dir);
        string video = Path.Combine(dir, "story.mp4");
        File.WriteAllBytes(video, new byte[] { 7 });
        var oldStill = CommentaryService.StillSamplerForTests;
        CommentaryService.StillSamplerForTests = (_, t, _) => Task.FromResult<byte[]?>(new byte[] { seed, 9, (byte)(t * 10) });
        try
        {
            var provider = new CountingStoryProvider();
            var request = new CommentaryRequest(video, 0, 60, AiVendor.Anthropic, "m", Provider: provider);
            var first = await CommentaryService.BuildStoryAsync(request, provider, "k", "m", null, null, CancellationToken.None);
            var second = await CommentaryService.BuildStoryAsync(request, provider, "k", "m", null, null, CancellationToken.None);
            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Equal(1, provider.Calls);
            CommentaryService.StillSamplerForTests = (_, t, _) => Task.FromResult<byte[]?>(new byte[] { seed, 8, (byte)(t * 10) });
            await CommentaryService.BuildStoryAsync(request, provider, "k", "m", null, null, CancellationToken.None);
            Assert.Equal(2, provider.Calls);
        }
        finally
        {
            CommentaryService.StillSamplerForTests = oldStill;
        }
    }

    private sealed class CountingStoryProvider : IAiVisionProvider
    {
        public int Calls;
        public AiVendor Vendor => AiVendor.Anthropic;
        public string DefaultModel => "m";
        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images,
            AiVideoInput? video, string jsonSchema, AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null,
            Action<string>? userLog = null, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult("{\"summary\":\"a fight on a hill\",\"beats\":[{\"start\":0,\"end\":30,\"phase\":\"beginning\",\"what\":\"climb\"},{\"start\":30,\"end\":60,\"phase\":\"ending\",\"what\":\"win\"}],\"highlights\":[{\"t\":40,\"why\":\"knock\"}]}");
        }
    }
}
