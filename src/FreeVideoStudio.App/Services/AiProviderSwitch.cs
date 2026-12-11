using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using FreeVideoStudio.App.Infrastructure;

namespace FreeVideoStudio.App.Services;

public sealed record AiConnectionOption(AiVendor Vendor, bool Subscription, string Title, string Detail, bool Ready, bool InUse);

public static class AiProviderSwitch
{
    internal const string Tag = "AISWITCH_01";
    internal const string ConsentTag = "AICLICONSENT_01";

    public static readonly AiVendor[] Order = { AiVendor.Anthropic, AiVendor.OpenAI, AiVendor.Google };

    public static ISettingsStore Store { get; set; } = SettingsManagerStore.Instance;

    public static bool HasConsent(AppSettings s) => !string.IsNullOrWhiteSpace(s.AiSubscriptionConsentAt);

    public static AiVendor VendorInUse(AppSettings s) => s.AiDefaultUsage?.Vendor ?? AiVendor.Google;

    public static string Label(AppSettings s)
    {
        if (s.AiMode == AiMode.LocalOnly) return "AI: this PC only";
        AiVendor v = VendorInUse(s);
        if (!s.HasAiCredential(v)) return "AI: not connected";
        string shortName = v switch { AiVendor.Anthropic => "Claude", AiVendor.OpenAI => "ChatGPT", _ => "Gemini" };
        return s.UsesSubscription(v) ? $"AI: {shortName} (my plan)" : $"AI: {shortName}";
    }

    internal const string BrokenKeyTag = "AISETUPONE_01";

    public static IReadOnlyList<AiConnectionOption> Options(AppSettings s, Func<AiCliTool, bool>? installed = null, Func<AiVendor, string, bool>? broken = null)
    {
        installed ??= t => AiCliBridge.Find(t) != null;
        broken ??= (v, k) => AiKeyHealth.Shared.IsNotWorking(v, k);
        AiVendor inUse = VendorInUse(s);
        var list = new List<AiConnectionOption>();
        foreach (AiVendor v in Order)
        {
            AiCliTool tool = AiCliBridge.ToolFor(v);
            bool found = installed(tool);
            list.Add(new AiConnectionOption(v, true,
                $"{AiVisionProviders.DisplayName(v)} — {PlanLabel(v)} via {AiCliBridge.ToolName(tool)}",
                found ? $"Found on this PC. Uses {AiCliBridge.PlanName(tool)}. No key needed." : $"{AiCliBridge.ToolName(tool)} is not installed yet.",
                found, inUse == v && s.UsesSubscription(v)));
            string stored = s.GetStoredApiKey(v);
            bool hasKey = !string.IsNullOrWhiteSpace(stored) || (v == AiVendor.OpenAI && ChatGptAuth.IsSignedIn);
            bool keyBroken = !string.IsNullOrWhiteSpace(stored) && broken(v, stored);
            list.Add(new AiConnectionOption(v, false,
                $"{AiVisionProviders.DisplayName(v)} — {(v == AiVendor.Google ? "free or paid API key" : "API key (pay per use)")}",
                keyBroken ? "The saved key does not work any more. Paste a new one." : hasKey ? "Key saved." : "Paste a key once.",
                hasKey && !keyBroken, inUse == v && !s.UsesSubscription(v)));
        }
        return list;
    }

    public static string PlanLabel(AiVendor v) => v switch
    {
        AiVendor.Anthropic => "my Claude plan",
        AiVendor.OpenAI => "my ChatGPT plan",
        _ => "my Google account",
    };

    public static AiConnectionOption? Recommended(IReadOnlyList<AiConnectionOption> options)
        => options.FirstOrDefault(o => o.Subscription && o.Ready)
           ?? options.FirstOrDefault(o => !o.Subscription && o.Ready);

    public static void Apply(AppSettings s, AiVendor vendor, bool subscription, DateTime nowUtc)
    {
        s.SetUsesSubscription(vendor, subscription);
        if (subscription && !HasConsent(s)) s.AiSubscriptionConsentAt = nowUtc.ToString("o", CultureInfo.InvariantCulture);
        string model;
        if (subscription)
            model = AiCliBridge.DefaultModel(AiCliBridge.ToolFor(vendor));
        else if (s.AiDefaultUsage is { } d && d.Vendor == vendor && !string.IsNullOrWhiteSpace(d.Model) && !AiCliBridge.Models(AiCliBridge.ToolFor(vendor)).Contains(d.Model, StringComparer.OrdinalIgnoreCase))
            model = d.Model;
        else
            model = AiVisionProviders.GetDefaultModel(vendor);
        var def = new AiUsageConfig(vendor, model);
        s.AiDefaultUsage = def.Clone();
        s.AiUsageOverrides = Array.Empty<AiUsage>();
        foreach (AiUsage u in AppSettings.AllAiUsages) s.SetUsageConfig(u, def.Clone());
        s.AiUsageOverrides = Array.Empty<AiUsage>();
        if (vendor == AiVendor.Google && !subscription) s.GeminiModelName = GeminiClient.ResolveModel(model);
        if (s.AiMode == AiMode.NotChosen || s.AiMode == AiMode.LocalOnly) s.AiMode = AiMode.OnlineOnly;
    }

    public static async Task<bool> UseAsync(AiVendor vendor, bool subscription)
    {
        bool ok = await SettingsManager.UpdateOrReportAsync(s => Apply(s, vendor, subscription, DateTime.UtcNow), "Your AI choice").ConfigureAwait(true);
        if (ok)
        {
            AiFallback.Reset();
            RuntimeLog.Info("AI", $"{Tag}: every AI feature now uses {vendor} ({(subscription ? "own plan via CLI" : "API key")}).");
        }
        return ok;
    }
}
