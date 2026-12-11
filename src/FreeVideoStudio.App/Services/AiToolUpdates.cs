using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

public sealed record AiToolUpdate(string Key, string Name, string Installed, string Latest, string Why);

public static class AiToolUpdates
{
    internal const string Tag = "AITOOLUPDATE_01";
    internal const string NodeKey = "nodejs";
    internal const string NodeIndexUrl = "https://nodejs.org/dist/index.json";
    internal const string NodeDownloadUrl = "https://nodejs.org/en/download";
    private static readonly Regex Semver = new(@"(\d+)\.(\d+)\.(\d+)", RegexOptions.CultureInvariant);
    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("FreeVideoStudio-UpdateCheck/1.0");
        return c;
    });

    internal static Func<string, CancellationToken, Task<string>>? FetchOverride { get; set; }

    public static string? ParseVersion(string? text)
    {
        var m = Semver.Match(text ?? string.Empty);
        return m.Success ? $"{m.Groups[1].Value}.{m.Groups[2].Value}.{m.Groups[3].Value}" : null;
    }

    public static bool IsOlder(string? installed, string? latest)
    {
        string? a = ParseVersion(installed), b = ParseVersion(latest);
        if (a == null || b == null) return false;
        int[] x = a.Split('.').Select(int.Parse).ToArray();
        int[] y = b.Split('.').Select(int.Parse).ToArray();
        for (int i = 0; i < 3; i++)
            if (x[i] != y[i]) return x[i] < y[i];
        return false;
    }

    public static bool ShouldShow(AppSettings s, AiToolUpdate u)
        => IsOlder(u.Installed, u.Latest) && !string.Equals(s.SkippedToolVersion(u.Key), u.Latest, StringComparison.OrdinalIgnoreCase);

    public static string KeyFor(AiCliTool tool) => AiCliBridge.BaseName(tool);

    internal static string? LatestNodeLts(string indexJson)
    {
        using var doc = JsonDocument.Parse(indexJson);
        foreach (JsonElement e in doc.RootElement.EnumerateArray())
        {
            if (e.TryGetProperty("lts", out var lts) && lts.ValueKind == JsonValueKind.String && e.TryGetProperty("version", out var v))
                return ParseVersion(v.GetString());
        }
        return null;
    }

    internal static string? LatestNpm(string packageJson)
    {
        using var doc = JsonDocument.Parse(packageJson);
        return doc.RootElement.TryGetProperty("version", out var v) ? ParseVersion(v.GetString()) : null;
    }

    private static Task<string> FetchAsync(string url, CancellationToken ct)
        => FetchOverride?.Invoke(url, ct) ?? Http.Value.GetStringAsync(url, ct);

    public static async Task<IReadOnlyList<AiToolUpdate>> CheckAsync(AppSettings s, CancellationToken ct)
    {
        var found = new List<AiToolUpdate>();
        bool needsNode = false;
        foreach (AiVendor v in AiProviderSwitch.Order)
        {
            if (!s.UsesSubscription(v)) continue;
            AiCliTool tool = AiCliBridge.ToolFor(v);
            AiCliLaunch? launch = AiCliBridge.Find(tool);
            if (launch == null) continue;
            needsNode |= launch.ViaNode;
            try
            {
                string? local = await VersionOfAsync(launch.FileName, launch.PrefixArgs, ct).ConfigureAwait(false);
                string? latest = LatestNpm(await FetchAsync($"https://registry.npmjs.org/{AiCliBridge.PackageName(tool)}/latest", ct).ConfigureAwait(false));
                if (local != null && latest != null)
                    found.Add(new AiToolUpdate(KeyFor(tool), AiCliBridge.ToolName(tool), local, latest, $"Free Video Studio uses {AiCliBridge.ToolName(tool)} to reach {AiCliBridge.PlanName(tool)}."));
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                RuntimeLog.Info("AI", $"{Tag}: version check for {tool} skipped ({ex.GetType().Name}).");
            }
        }
        if (needsNode && AiCliBridge.FindNode(string.Empty) is { } node)
        {
            try
            {
                string? local = await VersionOfAsync(node, Array.Empty<string>(), ct).ConfigureAwait(false);
                string? latest = LatestNodeLts(await FetchAsync(NodeIndexUrl, ct).ConfigureAwait(false));
                if (local != null && latest != null)
                    found.Add(new AiToolUpdate(NodeKey, "Node.js", local, latest, "Node.js runs your AI command-line tool. Old versions can have security holes."));
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                RuntimeLog.Info("AI", $"{Tag}: Node.js version check skipped ({ex.GetType().Name}).");
            }
        }
        return found.Where(u => ShouldShow(s, u)).ToList();
    }

    private static async Task<string?> VersionOfAsync(string file, IReadOnlyList<string> prefix, CancellationToken ct)
    {
        var psi = new ProcessStartInfo { FileName = file, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string p in prefix) psi.ArgumentList.Add(p);
        psi.ArgumentList.Add("--version");
        var (_, output, error) = await FreeVideoStudio.Core.Media.AsyncProcessRunner.RunAsync(psi, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        return ParseVersion(output) ?? ParseVersion(error);
    }

    public static ProcessStartInfo? UpdateCommand(string key, string? nodePath, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        if (key == NodeKey)
        {
            var w = new ProcessStartInfo { FileName = "winget", UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string a in new[] { "upgrade", "--id", "OpenJS.NodeJS.LTS", "--exact", "--silent", "--accept-source-agreements", "--accept-package-agreements" }) w.ArgumentList.Add(a);
            return w;
        }
        AiCliTool? tool = AiCliBridge.AllTools.Cast<AiCliTool?>().FirstOrDefault(t => KeyFor(t!.Value) == key);
        if (tool == null) return null;
        AiCliLaunch? launch = AiCliBridge.Find(tool.Value);
        bool viaNpm = launch != null && !Path.HasExtension(launch.ShownPath);
        if (!viaNpm && tool == AiCliTool.ClaudeCode && launch != null)
        {
            var c = new ProcessStartInfo { FileName = launch.FileName, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            c.ArgumentList.Add("update");
            return c;
        }
        if (!viaNpm || nodePath == null) return null;
        string npmCli = Path.Combine(Path.GetDirectoryName(nodePath) ?? string.Empty, "node_modules", "npm", "bin", "npm-cli.js");
        if (!exists(npmCli)) return null;
        var n = new ProcessStartInfo { FileName = nodePath, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { npmCli, "install", "--global", AiCliBridge.PackageName(tool.Value) + "@latest" }) n.ArgumentList.Add(a);
        return n;
    }

    public static string ManualPage(string key)
    {
        if (key == NodeKey) return NodeDownloadUrl;
        AiCliTool? tool = AiCliBridge.AllTools.Cast<AiCliTool?>().FirstOrDefault(t => KeyFor(t!.Value) == key);
        return tool is { } t ? AiCliBridge.InstallPageUrl(t) : NodeDownloadUrl;
    }

    public static async Task<bool> RunUpdateAsync(string key, CancellationToken ct)
    {
        ProcessStartInfo? psi = UpdateCommand(key, AiCliBridge.FindNode(string.Empty));
        if (psi == null)
        {
            ShellLauncher.TryOpen(ManualPage(key), "AI tool update");
            return false;
        }
        try
        {
            var (code, _, error) = await FreeVideoStudio.Core.Media.AsyncProcessRunner.RunAsync(psi, TimeSpan.FromMinutes(10), ct).ConfigureAwait(false);
            RuntimeLog.Info("AI", $"{Tag}: update of {key} finished with code {code}.");
            AiCliBridge.ForgetDetection();
            if (code != 0)
            {
                CoreLogger.Info("AI", $"{Tag}: update of {key} failed: {FreeVideoStudio.Core.Diagnostics.SecretRedactor.RedactSecrets(error.Length > 400 ? error[..400] : error)}");
                ShellLauncher.TryOpen(ManualPage(key), "AI tool update");
            }
            return code == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            RuntimeLog.Info("AI", $"{Tag}: update of {key} could not start ({ex.GetType().Name}).");
            ShellLauncher.TryOpen(ManualPage(key), "AI tool update");
            return false;
        }
    }
}
