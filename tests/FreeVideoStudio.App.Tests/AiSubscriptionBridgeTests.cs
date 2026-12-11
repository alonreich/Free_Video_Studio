using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

[Collection("AI fallback")]
public sealed class AiSubscriptionBridgeTests : IDisposable
{
    private const string SimpleSchema = "{\"type\":\"OBJECT\",\"properties\":{\"word\":{\"type\":\"STRING\"}},\"required\":[\"word\"]}";

    public AiSubscriptionBridgeTests() => AiCliBridge.WorkRoot = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "AiCli");

    public void Dispose()
    {
        AiCliBridge.WorkRoot = null;
        AiCliBridge.FindOverride = null;
        AiCliBridge.ExecOverride = null;
        AiFallback.Asker = null;
        AiFallback.SettingsOverride = null;
        AiFallback.Reset();
        AiToolUpdates.FetchOverride = null;
    }

    private static AiCliLaunch FakeLaunch(AiCliTool t) => new(t, "C:\\fake\\" + AiCliBridge.BaseName(t) + ".exe", Array.Empty<string>(), "C:\\fake", false);

    [Fact]
    public void Marker_MapsEachCompanyToItsOwnTool()
    {
        Assert.Equal(AiCliTool.ClaudeCode, AiCliBridge.ToolFor(AiVendor.Anthropic));
        Assert.Equal(AiCliTool.Codex, AiCliBridge.ToolFor(AiVendor.OpenAI));
        Assert.Equal(AiCliTool.GeminiCli, AiCliBridge.ToolFor(AiVendor.Google));
        foreach (AiVendor v in AiProviderSwitch.Order)
        {
            Assert.True(AiCliBridge.IsMarker(AiCliBridge.MarkerFor(v)));
            Assert.Equal(v, AiCliBridge.VendorFor(AiCliBridge.ToolFor(v)));
        }
        Assert.False(AiCliBridge.IsMarker("sk-ant-api03-notreal"));
        Assert.False(AiCliBridge.IsMarker(ChatGptAuth.CredentialMarker));
    }

    [Fact]
    public void Settings_HandTheMarkerToEveryFeature_WhenTheCompanyUsesTheOwnPlan()
    {
        var s = new AppSettings { AiMode = AiMode.OnlineOnly };
        Assert.False(s.HasAiCredential(AiVendor.Anthropic));
        s.SetUsesSubscription(AiVendor.Anthropic, true);
        Assert.True(s.HasAiCredential(AiVendor.Anthropic));
        Assert.Equal(AiCliBridge.MarkerFor(AiVendor.Anthropic), s.GetApiKey(AiVendor.Anthropic));
        s.SetUsesSubscription(AiVendor.Anthropic, true);
        Assert.Equal("Anthropic", s.AiSubscriptionVendors);
        s.AiMode = AiMode.LocalOnly;
        Assert.Equal(string.Empty, s.GetApiKey(AiVendor.Anthropic));
        s.SetUsesSubscription(AiVendor.Anthropic, false);
        Assert.False(s.UsesSubscription(AiVendor.Anthropic));
    }

    [Fact]
    public void Shim_ForANativeExe_RunsTheExeDirectly_AndAScriptShimRunsThroughNode()
    {
        string claudeShim = "#!/bin/sh\nbasedir=$(dirname \"$0\")\nexec \"$basedir/node_modules/@anthropic-ai/claude-code/bin/claude.exe\"   \"$@\"\n";
        var claude = AiCliBridge.ResolveShim(AiCliTool.ClaudeCode, "C:\\npm\\claude", claudeShim, _ => null);
        Assert.NotNull(claude);
        Assert.EndsWith("claude-code\\bin\\claude.exe", claude!.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.False(claude.ViaNode);

        string geminiShim = "#!/bin/sh\nif [ -x \"$basedir/node\" ]; then\n  exec \"$basedir/node\"  \"$basedir/node_modules/@google/gemini-cli/dist/index.js\" \"$@\"\nelse\n  exec node  \"$basedir/node_modules/@google/gemini-cli/dist/index.js\" \"$@\"\nfi\n";
        var gemini = AiCliBridge.ResolveShim(AiCliTool.GeminiCli, "C:\\npm\\gemini", geminiShim, _ => "C:\\node\\node.exe");
        Assert.NotNull(gemini);
        Assert.Equal("C:\\node\\node.exe", gemini!.FileName);
        Assert.True(gemini.ViaNode);
        Assert.EndsWith("dist\\index.js", gemini.PrefixArgs.Single(), StringComparison.OrdinalIgnoreCase);
        Assert.Null(AiCliBridge.ResolveShim(AiCliTool.GeminiCli, "C:\\npm\\gemini", geminiShim, _ => null));
    }

    [Fact]
    public void Detection_LooksInPath_NativeInstall_Npm_AndTheStoreAlias()
    {
        var c = AiCliBridge.Candidates(AiCliTool.Codex, "C:\\a;C:\\b", "C:\\Users\\u", "C:\\Users\\u\\AppData\\Roaming", "C:\\Users\\u\\AppData\\Local").ToList();
        Assert.Contains("C:\\a\\codex.exe", c);
        Assert.Contains("C:\\b\\codex", c);
        Assert.Contains(Path.Combine("C:\\Users\\u", ".local", "bin", "codex.exe"), c);
        Assert.Contains(Path.Combine("C:\\Users\\u\\AppData\\Roaming", "npm", "codex"), c);
        Assert.Contains(Path.Combine("C:\\Users\\u\\AppData\\Local", "Microsoft", "WindowsApps", "codex.exe"), c);
        Assert.Equal(c.Count, c.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Arguments_KeepTheToolReadOnly_AndAskForTheSchema()
    {
        var claude = AiCliBridge.BuildArgs(AiCliTool.ClaudeCode, "sonnet", "{}", Array.Empty<string>(), "s.json", "a.txt").ToList();
        Assert.Equal("-p", claude[0]);
        Assert.Contains("--json-schema", claude);
        Assert.Equal("Read", claude[claude.IndexOf("--tools") + 1]);
        Assert.Contains("--no-session-persistence", claude);
        Assert.Equal("sonnet", claude[claude.IndexOf("--model") + 1]);

        var codex = AiCliBridge.BuildArgs(AiCliTool.Codex, string.Empty, "{}", new[] { "p1.jpg", "p2.jpg" }, "s.json", "a.txt").ToList();
        Assert.Equal("exec", codex[0]);
        Assert.Equal("read-only", codex[codex.IndexOf("--sandbox") + 1]);
        Assert.Equal("s.json", codex[codex.IndexOf("--output-schema") + 1]);
        Assert.Equal(2, codex.Count(a => a == "--image"));
        Assert.Equal("-", codex[^1]);
        Assert.DoesNotContain("--model", codex);
    }

    [Fact]
    public void Models_OnlyClaudeAliasesOrFullClaudeNamesAreSent()
    {
        Assert.Equal("sonnet", AiCliBridge.ModelToSend(AiCliTool.ClaudeCode, "Sonnet"));
        Assert.Equal("claude-sonnet-5-5", AiCliBridge.ModelToSend(AiCliTool.ClaudeCode, "claude-sonnet-5-5"));
        Assert.Equal(string.Empty, AiCliBridge.ModelToSend(AiCliTool.ClaudeCode, "gpt-6"));
        Assert.Equal(string.Empty, AiCliBridge.ModelToSend(AiCliTool.Codex, "gpt-6.1-sol"));
        Assert.Equal(string.Empty, AiCliBridge.ModelToSend(AiCliTool.GeminiCli, AiCliBridge.DefaultModelChoice));
    }

    [Fact]
    public void ClaudeAnswer_UsesStructuredOutput_AndClassifiesPlanLimits()
    {
        string ok = "[{\"type\":\"system\"},{\"type\":\"result\",\"is_error\":false,\"result\":\"x\",\"structured_output\":{\"word\":\"hello\"},\"usage\":{\"input_tokens\":3,\"output_tokens\":4}}]";
        Assert.Equal("{\"word\":\"hello\"}", AiCliBridge.ParseAnswer(AiVendor.Anthropic, new AiCliRunResult(0, ok, string.Empty, string.Empty)));

        string limit = "[{\"type\":\"result\",\"is_error\":true,\"result\":\"Claude AI usage limit reached|1765000000\"}]";
        var ex = Assert.Throws<AiProviderException>(() => AiCliBridge.ParseAnswer(AiVendor.Anthropic, new AiCliRunResult(1, limit, string.Empty, string.Empty)));
        Assert.Equal(AiProviderErrorKind.QuotaExhausted, ex.Kind);
        Assert.True(AiFallback.ShouldOffer(ex));

        var login = Assert.Throws<AiProviderException>(() => AiCliBridge.ParseAnswer(AiVendor.Anthropic, new AiCliRunResult(1, string.Empty, "Not logged in · Please run /login", string.Empty)));
        Assert.Equal(AiProviderErrorKind.InvalidKey, login.Kind);
    }

    [Fact]
    public void CodexAndGeminiAnswers_AreRead_AndFencesAreRemoved()
    {
        Assert.Equal("{\"word\":\"hi\"}", AiCliBridge.ParseAnswer(AiVendor.OpenAI, new AiCliRunResult(0, "log", string.Empty, "{\"word\":\"hi\"}")));
        string gem = "{\"response\":\"```json\\n{\\\"word\\\":\\\"yo\\\"}\\n```\",\"stats\":{}}";
        Assert.Equal("{\"word\":\"yo\"}", AiCliBridge.ParseAnswer(AiVendor.Google, new AiCliRunResult(0, gem, string.Empty, string.Empty)));
        string err = "{\"error\":{\"type\":\"Error\",\"message\":\"Quota exceeded for quota metric\",\"code\":429}}";
        var ex = Assert.Throws<AiProviderException>(() => AiCliBridge.ParseAnswer(AiVendor.Google, new AiCliRunResult(1, err, string.Empty, string.Empty)));
        Assert.Equal(AiProviderErrorKind.QuotaExhausted, ex.Kind);
        Assert.Equal("[1,2]", AiCliBridge.ExtractJson("Here you go: [1,2] done"));
    }

    [Fact]
    public async Task Generate_WritesPictures_PassesTheirPaths_AndCleansUp()
    {
        string? seenDir = null;
        string? seenPrompt = null;
        AiCliBridge.FindOverride = FakeLaunch;
        AiCliBridge.ExecOverride = (launch, args, stdin, dir, wait, ct) =>
        {
            seenDir = dir;
            seenPrompt = stdin;
            Assert.True(File.Exists(Path.Combine(dir, "picture01.jpg")));
            Assert.True(wait >= AiCliBridge.MinimumWait);
            return Task.FromResult(new AiCliRunResult(0, "{\"response\":\"{\\\"word\\\":\\\"cat\\\"}\"}", string.Empty, string.Empty));
        };
        var images = new[] { new AiImageInput(new byte[] { 1, 2, 3 }, Label: "frame at 00:01") };
        string json = await AiCliBridge.GenerateJsonAsync(AiVendor.Google, "", "Name the animal.", images, null, SimpleSchema, null, null, CancellationToken.None);
        Assert.Equal("{\"word\":\"cat\"}", json);
        Assert.Contains("picture01.jpg", seenPrompt);
        Assert.Contains("frame at 00:01", seenPrompt);
        Assert.Contains("Name the animal.", seenPrompt);
        Assert.False(Directory.Exists(seenDir));
    }

    [Fact]
    public async Task Claude_GetsEveryPictureInsideTheMessage_RightAfterItsOwnTime()
    {
        string? seen = null;
        List<string>? seenArgs = null;
        AiCliBridge.FindOverride = FakeLaunch;
        AiCliBridge.ExecOverride = (launch, args, stdin, dir, wait, ct) =>
        {
            seen = stdin;
            seenArgs = args.ToList();
            string stream = "{\"type\":\"system\",\"subtype\":\"init\"}\n{\"type\":\"assistant\"}\n"
                + "{\"type\":\"result\",\"is_error\":false,\"result\":\"x\",\"structured_output\":{\"word\":\"cat\"}}\n";
            return Task.FromResult(new AiCliRunResult(0, stream, string.Empty, string.Empty));
        };
        var images = Enumerable.Range(0, 20).Select(i => new AiImageInput(new byte[] { (byte)i, 2, 3 }, "image/jpeg", $"[t={i}.0s]")).ToArray();

        string json = await AiCliBridge.GenerateJsonAsync(AiVendor.Anthropic, "sonnet", "Name the animal.", images, null, SimpleSchema, null, null, CancellationToken.None);

        Assert.Equal("{\"word\":\"cat\"}", json);
        Assert.Equal("stream-json", seenArgs![seenArgs.IndexOf("--input-format") + 1]);
        Assert.Equal("stream-json", seenArgs[seenArgs.IndexOf("--output-format") + 1]);
        Assert.Equal(string.Empty, seenArgs[seenArgs.IndexOf("--tools") + 1]);
        Assert.Equal(1, seen!.Count(c => c == '\n'));
        using var doc = System.Text.Json.JsonDocument.Parse(seen!);
        var content = doc.RootElement.GetProperty("message").GetProperty("content").EnumerateArray().ToList();
        Assert.Equal(1 + 20 * 2 + 1, content.Count);
        for (int i = 0; i < 20; i++)
        {
            Assert.Contains($"[t={i}.0s]", content[1 + i * 2].GetProperty("text").GetString());
            Assert.Equal(images[i].Data, content[2 + i * 2].GetProperty("source").GetProperty("data").GetBytesFromBase64());
        }
        Assert.Equal("Name the animal.", content[^1].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Claude_PlanLimitInAStreamedAnswer_IsStillRecognised()
    {
        AiCliBridge.FindOverride = FakeLaunch;
        AiCliBridge.ExecOverride = (launch, args, stdin, dir, wait, ct) => Task.FromResult(new AiCliRunResult(1,
            "{\"type\":\"system\"}\n{\"type\":\"result\",\"is_error\":true,\"result\":\"Claude AI usage limit reached\"}\n", string.Empty, string.Empty));
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => AiCliBridge.GenerateJsonAsync(AiVendor.Anthropic, "sonnet", "p",
            new[] { new AiImageInput(new byte[] { 1 }) }, null, SimpleSchema, null, null, CancellationToken.None));
        Assert.Equal(AiProviderErrorKind.QuotaExhausted, ex.Kind);
    }

    [Fact]
    public async Task Generate_RefusesVideoForToolsThatCannotWatchIt_AndReportsAMissingTool()
    {
        AiCliBridge.FindOverride = FakeLaunch;
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => AiCliBridge.GenerateJsonAsync(AiVendor.Anthropic, "", "p", Array.Empty<AiImageInput>(), new AiVideoInput(new byte[] { 0 }), SimpleSchema, null, null, CancellationToken.None));
        Assert.Equal(AiProviderErrorKind.BadRequest, ex.Kind);
        AiCliBridge.FindOverride = _ => null;
        var missing = await Assert.ThrowsAsync<AiProviderException>(() => AiCliBridge.ListModelsAsync(AiVendor.OpenAI, CancellationToken.None));
        Assert.Equal(AiProviderErrorKind.InvalidKey, missing.Kind);
        Assert.Contains("Codex", missing.Message);
    }

    [Fact]
    public async Task ProvidersHandTheMarkerToTheBridge_InsteadOfTheInternet()
    {
        AiCliBridge.FindOverride = FakeLaunch;
        int calls = 0;
        AiCliBridge.ExecOverride = (l, a, s, d, w, ct) =>
        {
            calls++;
            return Task.FromResult(new AiCliRunResult(0, "{\"response\":\"{\\\"word\\\":\\\"ok\\\"}\"}", string.Empty, "{\"word\":\"ok\"}"));
        };
        foreach (AiVendor v in new[] { AiVendor.OpenAI, AiVendor.Google })
        {
            string json = await AiVisionProviders.Raw(v).GenerateJsonAsync(AiCliBridge.MarkerFor(v), "", "p", Array.Empty<AiImageInput>(), null, SimpleSchema);
            Assert.Contains("ok", json);
        }
        Assert.Equal(2, calls);
        Assert.Equal(AiCliBridge.Models(AiCliTool.ClaudeCode), await AiVisionProviders.Raw(AiVendor.Anthropic).ListModelsAsync(AiCliBridge.MarkerFor(AiVendor.Anthropic)));
    }

    private sealed class FailingProvider : IAiVisionProvider
    {
        public int Calls;
        public AiVendor Vendor => AiVendor.Anthropic;
        public string DefaultModel => "sonnet";
        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images, AiVideoInput? video, string jsonSchema,
            AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null, Action<string>? userLog = null, CancellationToken ct = default)
        {
            Calls++;
            throw new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.QuotaExhausted, "Your Claude plan has used up its AI allowance for now.");
        }
    }

    [Fact]
    public async Task Fallback_AsksOnce_ResendsTheSameRequestToTheChosenAi_AndStaysThereForTheJob()
    {
        var s = new AppSettings { AiMode = AiMode.OnlineOnly };
        s.SetUsesSubscription(AiVendor.Anthropic, true);
        s.SetUsesSubscription(AiVendor.OpenAI, true);
        AiFallback.SettingsOverride = () => s;
        AiCliBridge.FindOverride = FakeLaunch;
        string? resentPrompt = null;
        AiCliBridge.ExecOverride = (l, a, stdin, d, w, ct) =>
        {
            resentPrompt = stdin;
            Assert.Equal(AiCliTool.Codex, l.Tool);
            return Task.FromResult(new AiCliRunResult(0, string.Empty, string.Empty, "{\"word\":\"saved\"}"));
        };
        int asked = 0;
        AiFallbackQuestion? question = null;
        AiFallback.Asker = (q, ct) => { asked++; question = q; return Task.FromResult(AiFallbackAnswer.Use("openai")); };
        var inner = new FailingProvider();
        var safe = new AiFallbackProvider(inner);

        using (AiUsageMeter.BeginTask("Captions", AiVendor.Anthropic))
        {
            string first = await safe.GenerateJsonAsync(AiCliBridge.MarkerFor(AiVendor.Anthropic), "sonnet", "Caption part 3 of 9", Array.Empty<AiImageInput>(), null, SimpleSchema);
            Assert.Equal("{\"word\":\"saved\"}", first);
            Assert.Contains("Caption part 3 of 9", resentPrompt);
            Assert.Contains(question!.Choices, c => c.Vendor == AiVendor.OpenAI);
            Assert.DoesNotContain(question.Choices, c => c.Vendor == AiVendor.Anthropic);

            string second = await safe.GenerateJsonAsync(AiCliBridge.MarkerFor(AiVendor.Anthropic), "sonnet", "Caption part 4 of 9", Array.Empty<AiImageInput>(), null, SimpleSchema);
            Assert.Equal("{\"word\":\"saved\"}", second);
            Assert.Equal(1, asked);
            Assert.Equal(1, inner.Calls);
            Assert.Equal(AiVendor.OpenAI, AiFallback.SwitchedFrom(AiVendor.Anthropic));
        }

        using (AiUsageMeter.BeginTask("Captions", AiVendor.Anthropic))
        {
            Assert.Null(AiFallback.SwitchedFrom(AiVendor.Anthropic));
            await safe.GenerateJsonAsync(AiCliBridge.MarkerFor(AiVendor.Anthropic), "sonnet", "Caption part 1 of 9", Array.Empty<AiImageInput>(), null, SimpleSchema);
            Assert.Equal(2, asked);
        }
    }

    [Fact]
    public async Task Fallback_Declined_ThrowsTheOriginalError_AndDoesNotAskAgainRightAway()
    {
        var s = new AppSettings { AiMode = AiMode.OnlineOnly };
        s.SetUsesSubscription(AiVendor.Anthropic, true);
        s.SetUsesSubscription(AiVendor.OpenAI, true);
        AiFallback.SettingsOverride = () => s;
        AiCliBridge.FindOverride = FakeLaunch;
        int asked = 0;
        AiFallback.Asker = (q, ct) => { asked++; return Task.FromResult(AiFallbackAnswer.Stop); };
        var safe = new AiFallbackProvider(new FailingProvider());
        for (int i = 0; i < 2; i++)
        {
            var ex = await Assert.ThrowsAsync<AiProviderException>(() => safe.GenerateJsonAsync("k", "m", "p", Array.Empty<AiImageInput>(), null, SimpleSchema));
            Assert.Equal(AiProviderErrorKind.QuotaExhausted, ex.Kind);
        }
        Assert.Equal(1, asked);
    }

    [Fact]
    public void Fallback_ForAVideoJob_OffersOnlyAnAiThatCanWatchVideo()
    {
        var s = new AppSettings { AiMode = AiMode.OnlineOnly };
        s.SetUsesSubscription(AiVendor.Anthropic, true);
        s.SetUsesSubscription(AiVendor.OpenAI, true);
        s.SetUsesSubscription(AiVendor.Google, true);
        AiCliBridge.FindOverride = FakeLaunch;
        var choices = AiFallback.Choices(s, AiVendor.Anthropic, needsVideo: true);
        Assert.Equal(new[] { AiVendor.Google }, choices.Select(c => c.Vendor));
        Assert.Equal(2, AiFallback.Choices(s, AiVendor.Anthropic, needsVideo: false).Count);
    }

    [Fact]
    public void Switch_PointsEveryFeatureAtTheChosenAi_AndRecordsTheConsentTime()
    {
        var s = new AppSettings();
        var now = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
        AiProviderSwitch.Apply(s, AiVendor.Anthropic, subscription: true, now);
        Assert.True(s.UsesSubscription(AiVendor.Anthropic));
        Assert.Equal(AiMode.OnlineOnly, s.AiMode);
        Assert.StartsWith("2026-12-07T10:00:00", s.AiSubscriptionConsentAt);
        foreach (AiUsage u in AppSettings.AllAiUsages)
        {
            Assert.Equal(AiVendor.Anthropic, s.GetUsageConfig(u).Vendor);
            Assert.Equal("sonnet", s.GetUsageConfig(u).Model);
        }
        Assert.Equal("AI: Claude (my plan)", AiProviderSwitch.Label(s));

        AiProviderSwitch.Apply(s, AiVendor.Anthropic, subscription: false, now.AddDays(1));
        Assert.False(s.UsesSubscription(AiVendor.Anthropic));
        Assert.Equal(AiVisionProviders.GetDefaultModel(AiVendor.Anthropic), s.AiDefaultUsage!.Model);
        Assert.StartsWith("2026-12-07T10:00:00", s.AiSubscriptionConsentAt);
    }

    [Fact]
    public void Chooser_RecommendsAFoundPlanFirst_ClaudeBeforeChatGpt()
    {
        var s = new AppSettings();
        var options = AiProviderSwitch.Options(s, t => t != AiCliTool.GeminiCli);
        var best = AiProviderSwitch.Recommended(options);
        Assert.NotNull(best);
        Assert.Equal(AiVendor.Anthropic, best!.Vendor);
        Assert.True(best.Subscription);
        Assert.Equal(6, options.Count);
        Assert.Null(AiProviderSwitch.Recommended(AiProviderSwitch.Options(s, _ => false)));
    }

    [Fact]
    public void Consent_SaysTheAccountRiskAndThatWeAreNotResponsible()
    {
        string all = string.Join(" ", AiSubscriptionConsentWindow.Points);
        Assert.Contains("block", all);
        Assert.Contains("own risk", all);
        Assert.Contains("not responsible", all);
        Assert.Contains("official update command", all);
    }

    [Fact]
    public void Updates_CompareVersions_AndASkippedVersionStaysHiddenUntilANewerOne()
    {
        Assert.True(AiToolUpdates.IsOlder("2.1.300 (Claude Code)", "2.1.337"));
        Assert.False(AiToolUpdates.IsOlder("v24.2.0", "22.12.0"));
        Assert.False(AiToolUpdates.IsOlder("garbage", "1.0.0"));
        var s = new AppSettings();
        var u = new AiToolUpdate("claude", "Claude Code", "2.1.300", "2.1.337", "why");
        Assert.True(AiToolUpdates.ShouldShow(s, u));
        s.SkipToolVersion("claude", "2.1.337");
        Assert.False(AiToolUpdates.ShouldShow(s, u));
        Assert.True(AiToolUpdates.ShouldShow(s, u with { Latest = "2.1.338" }));
        Assert.Equal("22.12.0", AiToolUpdates.LatestNodeLts("[{\"version\":\"v25.1.0\",\"lts\":false},{\"version\":\"v22.12.0\",\"lts\":\"Jod\"}]"));
        Assert.Equal("0.9.1", AiToolUpdates.LatestNpm("{\"name\":\"@openai/codex\",\"version\":\"0.9.1\"}"));
    }

    [Fact]
    public void UpdateCommand_ForAnNpmTool_RunsOnlyTheOfficialPackageThroughNpm()
    {
        AiCliBridge.FindOverride = t => new AiCliLaunch(t, "C:\\node\\node.exe", new[] { "C:\\npm\\x.js" }, "C:\\npm\\gemini", true);
        var psi = AiToolUpdates.UpdateCommand("gemini", "C:\\node\\node.exe", _ => true);
        Assert.NotNull(psi);
        Assert.Equal("C:\\node\\node.exe", psi!.FileName);
        Assert.Equal(new[] { Path.Combine("C:\\node", "node_modules", "npm", "bin", "npm-cli.js"), "install", "--global", "@google/gemini-cli@latest" }, psi.ArgumentList);
        Assert.False(psi.UseShellExecute);
        var node = AiToolUpdates.UpdateCommand(AiToolUpdates.NodeKey, null);
        Assert.Equal("winget", node!.FileName);
        Assert.Contains("OpenJS.NodeJS.LTS", node.ArgumentList);
        Assert.Null(AiToolUpdates.UpdateCommand("unknown-tool", "C:\\node\\node.exe", _ => true));
    }

    [Fact]
    public async Task Live_ClaudeCode_ReadsARealPicture_WhenAskedFor()
    {
        if (Environment.GetEnvironmentVariable("FVS_TEST_CLAUDE_CODE") != "1") return;
        if (AiCliBridge.Find(AiCliTool.ClaudeCode) == null) return;
        byte[] png = Convert.FromBase64String(RedPng);
        string schema = "{\"type\":\"OBJECT\",\"properties\":{\"color\":{\"type\":\"STRING\"}},\"required\":[\"color\"]}";
        string json = await AiCliBridge.GenerateJsonAsync(AiVendor.Anthropic, "haiku", "What single colour fills Picture 1? Answer in one lower-case English word.",
            new[] { new AiImageInput(png, "image/png") }, null, schema, null, null, CancellationToken.None);
        Assert.Contains("red", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Codex_is_found_in_its_own_installer_folders()
    {
        var c = AiCliBridge.Candidates(AiCliTool.Codex, "", @"C:\Users\u", @"C:\Users\u\AppData\Roaming", @"C:\Users\u\AppData\Local").ToList();
        Assert.Contains(Path.Combine(@"C:\Users\u", ".codex", "packages", "standalone", "current", "bin", "codex.exe"), c);
        Assert.Contains(Path.Combine(@"C:\Users\u\AppData\Local", "Programs", "OpenAI", "Codex", "bin", "codex.exe"), c);
    }

    [Fact]
    public void Look_again_reads_the_saved_user_path_not_only_the_old_app_path()
    {
        string user = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? string.Empty;
        string fresh = AiCliBridge.FreshPath();
        foreach (string dir in user.Split(';', StringSplitOptions.RemoveEmptyEntries).Take(3))
            Assert.Contains(Environment.ExpandEnvironmentVariables(dir), fresh, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sign_in_status_is_read_for_claude_code_and_codex()
    {
        Assert.Equal(new[] { "auth", "status" }, AiCliBridge.SignInStatusArgs(AiCliTool.ClaudeCode));
        Assert.Equal(new[] { "login", "status" }, AiCliBridge.SignInStatusArgs(AiCliTool.Codex));
        Assert.False(AiCliBridge.ParseSignedIn(AiCliTool.ClaudeCode, new AiCliRunResult(0, "{\n  \"loggedIn\": false,\n  \"authMethod\": \"none\"}", "", "")));
        Assert.True(AiCliBridge.ParseSignedIn(AiCliTool.ClaudeCode, new AiCliRunResult(0, "{\"loggedIn\":true}", "", "")));
        Assert.Null(AiCliBridge.ParseSignedIn(AiCliTool.ClaudeCode, new AiCliRunResult(1, "unknown command", "", "")));
        Assert.True(AiCliBridge.ParseSignedIn(AiCliTool.Codex, new AiCliRunResult(0, "Logged in using ChatGPT", "", "")));
        Assert.False(AiCliBridge.ParseSignedIn(AiCliTool.Codex, new AiCliRunResult(1, "Not logged in", "", "")));
        Assert.Equal(new[] { "/login" }, AiCliBridge.SignInArgs(AiCliTool.ClaudeCode));
        Assert.Equal(new[] { "login" }, AiCliBridge.SignInArgs(AiCliTool.Codex));
    }

    [Fact]
    public void Not_logged_in_answer_tells_the_user_to_sign_in()
    {
        var ex = AiCliBridge.Failure(AiVendor.Anthropic, "Not logged in · Please run /login", 1);
        Assert.Equal(AiProviderErrorKind.InvalidKey, ex.Kind);
        Assert.Contains("not signed in", ex.Message);
    }

    [Fact]
    public void A_busy_connection_check_does_not_stop_the_job_but_a_bad_key_does()
    {
        Assert.True(AiPreflight.IsBusyOnly(new AiProviderException(AiVendor.Google, AiProviderErrorKind.Timeout, "slow")));
        Assert.True(AiPreflight.IsBusyOnly(new AiProviderException(AiVendor.Google, AiProviderErrorKind.Overloaded, "503")));
        Assert.False(AiPreflight.IsBusyOnly(new AiProviderException(AiVendor.Google, AiProviderErrorKind.InvalidKey, "key")));
        Assert.False(AiPreflight.IsBusyOnly(new AiProviderException(AiVendor.Google, AiProviderErrorKind.QuotaExhausted, "quota")));
    }

    private const string RedPng = "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAIAAACQkWg2AAAAF0lEQVR4nGP4z8BAEiJN9aiGUQ1DSgMAkPn/Afnh+ngAAAAASUVORK5CYII=";
}
