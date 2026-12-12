using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using FreeVideoStudio.Core.Infrastructure;

namespace FvsBuild;

internal static class GitHubReleasePublisher
{
    internal const int StableReleasesKept = 5;

    internal const string UpgradeSmokeWorkflow = "upgrade-smoke.yml";

    private static readonly TimeSpan UpgradeSmokeStartWait = TimeSpan.FromMinutes(3);

    public static bool Publish(string exePath, ReleasePlan plan, BuildLog log)
    {
        if (Cli.FindOnPath("gh.exe") is null || Cli.RunQuiet("gh", ["auth", "status"]) != 0)
        {
            log.Warn("[PUBLISH] GitHub CLI is unavailable or is not signed in. The existing release was not changed.");
            return false;
        }
        if (!Cli.TryCapture("gh", ["repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner"], out var repositories) || repositories.Count != 1)
            return false;
        string repo = repositories[0];
        if (!File.Exists(exePath))
        {
            log.Warn("[PUBLISH] The installer is missing. Nothing was published.");
            return false;
        }

        string aliasDirectory = Path.Combine(Path.GetTempPath(), "fvs-release-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(aliasDirectory);

            string notesFile = Path.Combine(aliasDirectory, "release-notes.md");
            File.WriteAllText(notesFile, WithSigningNotice(plan.Notes));
            string legacyAlias = Path.Combine(aliasDirectory, LegacyProductIdentity.DownloadName);
            if (!HardLink.TryCreate(legacyAlias, exePath)) File.Copy(exePath, legacyAlias, overwrite: true);
            return PublishAssets([.. ReleaseAssets(exePath), legacyAlias], plan, notesFile, repo, exePath, log);
        }
        finally
        {
            try { if (Directory.Exists(aliasDirectory)) Directory.Delete(aliasDirectory, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warn("[PUBLISH] Temporary release alias could not be removed: " + ex.Message);
            }
        }
    }

    private static bool PublishAssets(string[] assets, ReleasePlan plan, string notesFile, string repo, string exePath, BuildLog log)
    {
        if (assets.Any(path => !File.Exists(path)))
        {
            log.Warn("[PUBLISH] A release asset is missing. Nothing was published.");
            return false;
        }
        string tag = plan.Tag;
        if (Cli.TryCapture("gh", ["release", "view", tag, "--repo", repo, "--json", "isDraft", "--jq", ".isDraft"], out var draftState) &&
            draftState.Count == 1 && draftState[0] == "true")
        {
            log.Info($"[PUBLISH] Replacing the unfinished draft of {tag} left by an earlier attempt...");
            if (Cli.RunQuiet("gh", ["release", "delete", tag, "--repo", repo, "--yes"]) != 0)
            {
                log.Warn("[PUBLISH] The old draft could not be removed. Nothing was published.");
                return false;
            }
        }
        List<string> create = ["release", "create", tag];
        create.AddRange(assets);
        create.AddRange(["--repo", repo, "--title", ReleaseTitle(plan), "--notes-file", notesFile, "--draft", "--verify-tag"]);
        if (Cli.RunStreaming("gh", create, log) != 0)
        {
            log.Warn("[PUBLISH] Draft upload failed. The existing latest release is still available.");
            return false;
        }
        if (!Cli.TryCapture("gh", ["release", "view", tag, "--repo", repo, "--json", "assets"], out var response) ||
            !VerifyAssets(assets, string.Join('\n', response)))
        {
            log.Warn("[PUBLISH] Asset verification failed. The draft was kept unpublished for inspection.");
            return false;
        }
        if (!RunUpgradeSmoke(repo, plan, log))
        {
            log.Warn("[PUBLISH] The upgrade test did not pass. The draft was kept unpublished; users still get the previous release.");
            return false;
        }
        if (Cli.RunStreaming("gh", ["release", "edit", tag, "--repo", repo, "--draft=false", "--latest"], log) != 0)
        {
            log.Warn("[PUBLISH] The verified draft could not be published. Previous releases were preserved.");
            return false;
        }
        log.Success($"SUCCESS: verified release {tag} is now latest.");
        log.Info($"Download: https://github.com/{repo}/releases/latest/download/{Path.GetFileName(exePath)}");
        if (Cli.TryCapture("gh", ["api", $"repos/{repo}/releases/latest"], out var latest) &&
            IsConfirmedLatest(string.Join('\n', latest), tag, assets))
        {
            PruneOldReleases(repo, log);
        }
        else
        {
            log.Warn($"[PUBLISH] GitHub does not yet answer {tag} with all its files as the latest release. Older downloads were NOT removed.");
        }
        ReportInstallableReleases(repo, log);
        return true;
    }

    internal static string ReleaseTitle(ReleasePlan plan) => $"Free Video Studio {plan.Tag}";

    internal const string SigningNotice =
        "Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org) "
        + "([code signing policy](https://github.com/alonreich/Free_Video_Studio/blob/main/CODE_SIGNING_POLICY.md)).";

    private const string SigningNoticeSeparator = "\n\n---\n\n";

    internal static string WithSigningNotice(string notes) => WithoutSigningNotice(notes).TrimEnd() + SigningNoticeSeparator + SigningNotice + "\n";

    internal static string WithoutSigningNotice(string body)
    {
        string text = body.Replace("\r\n", "\n", StringComparison.Ordinal);
        int at = text.IndexOf(SigningNotice, StringComparison.Ordinal);
        if (at < 0) return body;
        string before = text[..at].TrimEnd();
        if (before.EndsWith("---", StringComparison.Ordinal)) before = before[..^3].TrimEnd();
        return before;
    }

    internal static bool IsConfirmedLatest(string latestReleaseJson, string tag, IEnumerable<string> assets)
    {
        try
        {
            return string.Equals(JsonNode.Parse(latestReleaseJson)?["tag_name"]?.GetValue<string>(), tag, StringComparison.Ordinal)
                   && VerifyAssets(assets, latestReleaseJson);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool RunUpgradeSmoke(string repo, ReleasePlan plan, BuildLog log)
    {
        if (!Cli.TryCapture("gh", ["release", "view", "--repo", repo, "--json", "tagName", "--jq", ".tagName"], out var previous) ||
            previous.Count != 1 || previous[0].Length == 0 || previous[0] == plan.Tag)
        {
            log.Warn("[PUBLISH] No earlier release to update from, so the upgrade test was skipped.");
            return true;
        }
        string oldTag = previous[0];
        log.Info($"[PUBLISH] Testing on a clean Windows machine that {oldTag} updates to {plan.Tag} (about 15 minutes)...");
        DateTimeOffset requested = DateTimeOffset.UtcNow.AddSeconds(-30);
        if (Cli.RunQuiet("gh", ["workflow", "run", UpgradeSmokeWorkflow, "--repo", repo, "--ref", plan.Branch,
                "-f", "old_tag=" + oldTag, "-f", "new_tag=" + plan.Tag]) != 0)
        {
            log.Warn("[PUBLISH] The upgrade test could not be started (gh workflow run).");
            return false;
        }
        string? runId = null;
        DateTimeOffset giveUp = DateTimeOffset.UtcNow + UpgradeSmokeStartWait;
        while (runId is null && DateTimeOffset.UtcNow < giveUp)
        {
            Thread.Sleep(TimeSpan.FromSeconds(5));
            if (Cli.TryCapture("gh", ["run", "list", "--repo", repo, "--workflow", UpgradeSmokeWorkflow, "--event", "workflow_dispatch",
                    "--limit", "10", "--json", "databaseId,createdAt"], out var runs))
                runId = DispatchedRunId(string.Join('\n', runs), requested);
        }
        if (runId is null)
        {
            log.Warn("[PUBLISH] The upgrade test was requested but did not start within 3 minutes.");
            return false;
        }
        log.Info($"[PUBLISH] Upgrade test: https://github.com/{repo}/actions/runs/{runId}");
        Cli.RunQuiet("gh", ["run", "watch", runId, "--repo", repo, "--interval", "30"]);
        bool passed = Cli.TryCapture("gh", ["run", "view", runId, "--repo", repo, "--json", "conclusion", "--jq", ".conclusion"], out var conclusion) &&
                      conclusion.Count == 1 && conclusion[0] == "success";
        if (passed) log.Success($"[PUBLISH] Upgrade test passed: {oldTag} updated to {plan.Tag}.");
        else log.Warn($"[PUBLISH] Upgrade test failed ({(conclusion.Count == 1 ? conclusion[0] : "unknown")}).");
        return passed;
    }

    internal static string? DispatchedRunId(string runListJson, DateTimeOffset requestedAfter)
    {
        try
        {
            return (JsonNode.Parse(runListJson)?.AsArray() ?? [])
                .Select(r => (Id: r?["databaseId"]?.ToString(), Created: r?["createdAt"]?.GetValue<string>()))
                .Where(r => !string.IsNullOrEmpty(r.Id) &&
                            DateTimeOffset.TryParse(r.Created, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at) &&
                            at >= requestedAfter)
                .OrderByDescending(r => r.Created, StringComparer.Ordinal)
                .Select(r => r.Id)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static void PruneOldReleases(string repo, BuildLog log)
    {
        try
        {
            if (!Cli.TryCapture("gh", ["release", "list", "--repo", repo, "--limit", "100", "--json", "tagName,isDraft,isPrerelease"], out var output))
            {
                log.Warn("[PUBLISH] Could not list releases for retention pruning.");
                return;
            }
            IReadOnlyList<string> doomed = ReleasesToPrune(string.Join("\n", output));
            int pruned = 0;
            foreach (string oldTag in doomed)
            {
                if (!Cli.TryCapture("gh", ["release", "view", oldTag, "--repo", repo, "--json", "assets", "--jq", ".assets[].name"], out var names))
                {
                    log.Warn($"[PUBLISH] Could not list the files of {oldTag}; left as it is.");
                    continue;
                }
                if (names.Count == 0) continue;
                log.Info($"[PUBLISH] Removing the {names.Count} downloadable file(s) of {oldTag} (its page, notes and tag are kept).");
                pruned++;
                foreach (string name in names)
                {
                    int exit = Cli.RunQuiet("gh", ["release", "delete-asset", oldTag, name, "--repo", repo, "--yes"]);
                    if (exit != 0) log.Warn($"[PUBLISH] Could not remove {name} from {oldTag} (exit code {exit}).");
                }
            }
            if (pruned == 0)
                log.Info($"[PUBLISH] Retention policy: files of the newest {StableReleasesKept} releases kept. Nothing to remove.");
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or IOException)
        {
            log.Warn($"[PUBLISH] Release retention pruning encountered an error: {ex.Message}");
        }
    }

    internal static IReadOnlyList<string> ReleasesToPrune(string releaseListJson) =>
        (JsonNode.Parse(releaseListJson)?.AsArray() ?? [])
            .Where(r => r?["isDraft"]?.GetValue<bool>() == false && r?["isPrerelease"]?.GetValue<bool>() == false)
            .Select(r => r?["tagName"]?.GetValue<string>() ?? string.Empty)
            .Where(tag => Version.TryParse(tag.TrimStart('v', 'V'), out _))
            .OrderByDescending(tag => Version.Parse(tag.TrimStart('v', 'V')))
            .Skip(StableReleasesKept)
            .ToList();

    private static void ReportInstallableReleases(string repo, BuildLog log)
    {
        if (!Cli.TryCapture("gh", ["api", $"repos/{repo}/releases?per_page=100"], out var lines))
        {
            log.Warn("[PUBLISH] Could not list the releases to count the downloadable versions.");
            return;
        }
        try
        {
            (int installable, IReadOnlyList<string> missing) = InstallableReleases(string.Join('\n', lines), PreSetupDownloadName);
            foreach (string tag in missing)
                log.Warn($"[PUBLISH] {tag} is one of the newest {StableReleasesKept} releases but has no {PreSetupDownloadName}: users cannot go back to it.");
            if (installable < StableReleasesKept)
                log.Warn($"[PUBLISH] Only {installable} version(s) can be downloaded; the policy keeps {StableReleasesKept}. Earlier releases or tags were deleted by hand.");
            else
                log.Info($"[PUBLISH] {installable} versions can be downloaded (the policy keeps {StableReleasesKept}).");
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            log.Warn("[PUBLISH] The release list could not be read: " + ex.Message);
        }
    }

    internal static (int Installable, IReadOnlyList<string> Missing) InstallableReleases(string releasesApiJson, string installerName)
    {
        var newest = (JsonNode.Parse(releasesApiJson)?.AsArray() ?? [])
            .Where(r => r?["draft"]?.GetValue<bool>() == false && r?["prerelease"]?.GetValue<bool>() == false)
            .Select(r => (Tag: r?["tag_name"]?.GetValue<string>() ?? string.Empty,
                Installer: (r?["assets"]?.AsArray() ?? []).Any(a => a?["name"]?.GetValue<string>() == installerName)))
            .Where(r => Version.TryParse(r.Tag.TrimStart('v', 'V'), out _))
            .OrderByDescending(r => Version.Parse(r.Tag.TrimStart('v', 'V')))
            .Take(StableReleasesKept)
            .ToList();
        return (newest.Count(r => r.Installer), newest.Where(r => !r.Installer).Select(r => r.Tag).ToList());
    }

    internal const string PreSetupDownloadName = "FreeVideoStudio.exe";

    internal static string[] ReleaseAssets(string exePath) =>
    [
        exePath,

        Path.Combine("obj", "ReleaseAssets", RuntimePayloadManifest.FileName),
        .. SmartUpdateBuilder.ReleaseFiles()
    ];

    internal static bool VerifyAssets(IEnumerable<string> paths, string response)
    {
        try
        {
            if (JsonNode.Parse(response)?["assets"] is not JsonArray assets) return false;
            foreach (string path in paths)
            {
                JsonNode?[] matches = assets.Where(a => a?["name"]?.GetValue<string>() == Path.GetFileName(path)).ToArray();
                if (matches.Length != 1) return false;
                string? digest = matches[0]?["digest"]?.GetValue<string>();
                using var stream = File.OpenRead(path);
                string expected = "sha256:" + Convert.ToHexString(SHA256.HashData(stream));
                if (!string.Equals(digest, expected, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or InvalidOperationException)
        {
            return false;
        }
    }
}
