using System.Globalization;
using System.Text.RegularExpressions;
using FreeVideoStudio.Core.Infrastructure;

namespace FvsBuild;

internal sealed record ReleasePlan(string Version, string Tag, string Branch, string BaseSha, string Notes);

internal static partial class ReleaseGate
{
    internal const string UserChangelogPath = "docs/CHANGELOG.md";
    internal const string TechnicalLogPath = "docs/changes.md";

    internal static readonly string[] VersionFiles =
    [
        "version.txt",
        "Directory.Build.props",
        "src/FreeVideoStudio.App/FreeVideoStudio.App.csproj",
        "src/FreeVideoStudio.Core/FreeVideoStudio.Core.csproj",
        "src/FreeVideoStudio.App/app.manifest",
    ];

    public static ReleasePlan? Preflight(string version, BuildLog log, bool calledByRepoBuild = false)
    {
        string tag = "v" + version;
        var problems = new List<string>();
        log.Info("[RELEASE] Checking that this release can be published exactly...");

        if (Cli.FindOnPath("git.exe") is null && Cli.FindOnPath("git") is null)
        {
            log.Error("ERROR: [RELEASE] git is not on PATH.");
            return null;
        }

        if (!Git(out List<string> status, "status", "--porcelain", "--untracked-files=normal", "--", ".", ":(exclude)developer_tools/test-window.json"))
            problems.Add("`git status` failed - is this a git checkout?");
        else if (status.Count > 0)
            problems.Add("The working tree has uncommitted or untracked files. Commit (or remove) them first:"
                       + Environment.NewLine + string.Join(Environment.NewLine, status.Take(20).Select(l => "           " + l)));

        string branch = Git(out List<string> head, "symbolic-ref", "--short", "HEAD") && head.Count == 1 ? head[0] : string.Empty;
        if (branch.Length == 0) problems.Add("HEAD is detached. Check out a branch first.");
        string defaultBranch = Git(out List<string> originHead, "symbolic-ref", "--short", "refs/remotes/origin/HEAD") && originHead.Count == 1
            ? originHead[0].Replace("origin/", string.Empty, StringComparison.Ordinal) : "main";
        if (branch.Length > 0 && !string.Equals(branch, defaultBranch, StringComparison.Ordinal))
            problems.Add($"A release is cut from '{defaultBranch}' only; this is '{branch}'. Switch to '{defaultBranch}' (git switch {defaultBranch}).");

        string baseSha = string.Empty;
        if (branch.Length > 0)
        {
            if (!Git(out _, "fetch", "--quiet", "origin", branch))
                problems.Add($"`git fetch origin {branch}` failed, so it cannot be proven that '{branch}' is pushed.");
            else if (Git(out List<string> local, "rev-parse", "HEAD") && Git(out List<string> remote, "rev-parse", "origin/" + branch) &&
                     local.Count == 1 && remote.Count == 1)
            {
                baseSha = local[0];
                if (!string.Equals(local[0], remote[0], StringComparison.OrdinalIgnoreCase))
                    problems.Add($"'{branch}' is not identical to 'origin/{branch}'. Push (or pull) first, so the release is built from a commit GitHub has.");
            }
            else problems.Add($"'origin/{branch}' does not exist. Push the branch first.");
        }

        if (Git(out _, "rev-parse", "-q", "--verify", "refs/tags/" + tag))
            problems.Add($"The tag {tag} already exists locally. Wait a minute (the version is the UTC minute) and run again.");
        if (Git(out List<string> remoteTag, "ls-remote", "--tags", "origin", "refs/tags/" + tag) && remoteTag.Count > 0)
            problems.Add($"The tag {tag} already exists on GitHub. Wait a minute and run again.");

        if (Cli.FindOnPath("gh.exe") is null || Cli.RunQuiet("gh", ["auth", "status"]) != 0)
            problems.Add("The GitHub CLI (gh) is missing or not signed in (`gh auth login`).");

        string notes = string.Empty;
        try
        {
            notes = PrepareNotes(problems);
        }
        catch (IOException ex)
        {
            problems.Add("docs/CHANGELOG.md could not be read: " + ex.Message);
        }

        if (!CodeSigning.RootKeyIsProtected())
            problems.Add("The publisher ROOT key (" + CodeSigning.RootKeyPath + ") opens with the password stored next to it. "
                       + "Give it its own passphrase first: dotnet run --project build\\FvsBuild -- --protect-root-key (then keep it offline).");

        RequireChangelogMatchesTags(problems);
        RequireNotesNotAlreadyPublished(notes, problems);

        if (baseSha.Length > 0 && !calledByRepoBuild) RequireGreenCi(baseSha, problems);
        LeakScan.Check(problems, log);
        if (problems.Count == 0 && !calledByRepoBuild) RunLocalChecks(problems, log, requireCleanTree: true);

        if (problems.Count > 0)
        {
            log.Blocked("RELEASE BLOCKED - nothing was built, committed, tagged or published", problems);
            return null;
        }

        var plan = new ReleasePlan(version, tag, branch, baseSha, notes);
        log.Banner("###########################################################");
        log.Banner($"ABOUT TO PUBLISH {tag} TO EVERY USER");
        log.Banner($"From '{branch}' at {baseSha[..Math.Min(12, baseSha.Length)]}. Release notes:");
        foreach (string line in notes.Split('\n').Take(20)) log.Info("    " + line.TrimEnd('\r'));
        log.Banner("###########################################################");
        if (!calledByRepoBuild && !Confirm(log))
        {
            log.Warn("[RELEASE] Cancelled. Nothing was changed.");
            return null;
        }
        return plan;
    }

    internal enum ResumeState
    {
        NotPublished,
        Draft,
        Published,
    }

    internal sealed record ResumePlan(ReleasePlan Plan, ResumeState State, bool NotesAlreadyPromoted, bool NotesCommitUnpushed);

    public static ResumePlan? PreflightResume(BuildLog log)
    {
        var problems = new List<string>();
        log.Info("[RELEASE] The last release was not finished: finishing it first (RELRESUME_02)...");
        string version = File.Exists("version.txt") ? File.ReadAllText("version.txt").Trim() : string.Empty;
        string tag = "v" + version;
        if (!Version.TryParse(version, out _)) problems.Add("version.txt does not hold a release version.");

        if (!Git(out List<string> status, "status", "--porcelain", "--untracked-files=normal", "--", ".", ":(exclude)developer_tools/test-window.json") || status.Count > 0)
            problems.Add("The working tree has uncommitted or untracked files. Commit (or remove) them first.");
        string branch = Git(out List<string> head, "symbolic-ref", "--short", "HEAD") && head.Count == 1 ? head[0] : string.Empty;
        if (branch.Length == 0) problems.Add("HEAD is detached. Check out the branch the release was made from.");
        string headSha = Git(out List<string> h, "rev-parse", "HEAD") && h.Count == 1 ? h[0] : string.Empty;
        string tagSha = Git(out List<string> t, "rev-parse", "-q", "--verify", "refs/tags/" + tag + "^{commit}") && t.Count == 1 ? t[0] : string.Empty;
        bool notesCommitUnpushed = tagSha.Length > 0 && IsUnpushedNotesCommit(tag, tagSha);
        if (tagSha.Length == 0) problems.Add($"The tag {tag} does not exist here, so there is no release to finish.");
        else if (!notesCommitUnpushed && !string.Equals(headSha, tagSha, StringComparison.OrdinalIgnoreCase))
            problems.Add($"HEAD is not the release commit of {tag}. Check out {tag}'s branch at that commit (nothing may be committed after it).");
        if (!(Git(out List<string> remoteTag, "ls-remote", "--tags", "origin", "refs/tags/" + tag) && remoteTag.Count > 0))
            problems.Add($"The tag {tag} is not on GitHub. A release that was never pushed has nothing to finish.");
        if (Cli.FindOnPath("gh.exe") is null || Cli.RunQuiet("gh", ["auth", "status"]) != 0)
            problems.Add("The GitHub CLI (gh) is missing or not signed in (`gh auth login`).");

        ResumeState state = ResumeState.NotPublished;
        if (Cli.TryCapture("gh", ["release", "view", tag, "--json", "isDraft"], out List<string> view))
        {
            try
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(string.Join("\n", view));
                state = node?["isDraft"]?.GetValue<bool>() == true ? ResumeState.Draft : ResumeState.Published;
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
            {
                problems.Add("The GitHub release for " + tag + " could not be read.");
            }
        }

        if (state != ResumeState.Published)
        {
            if (!File.Exists(Staging.CompiledExePath)) problems.Add($"{Staging.CompiledExePath} is missing (a later build may have replaced it). Commit something new and run build.cmd again.");
            else
            {
                string installerVersion = (System.Diagnostics.FileVersionInfo.GetVersionInfo(Staging.CompiledExePath).ProductVersion ?? string.Empty).Split('+')[0].Trim();
                if (!string.Equals(installerVersion, version, StringComparison.OrdinalIgnoreCase))
                    problems.Add($"{Staging.CompiledExePath} is version '{installerVersion}', not {version}. A later build replaced it: commit something new and run build.cmd again.");
            }
            string listPath = Path.Combine("obj", "ReleaseAssets", SmartUpdateManifest.FileName);
            try
            {
                if (!File.Exists(listPath) || SmartUpdateManifest.Parse(File.ReadAllBytes(listPath)).Version != version)
                    problems.Add($"{listPath} is missing or belongs to another version. Commit something new and run build.cmd again.");
            }
            catch (InvalidDataException ex) { problems.Add($"{listPath} is unreadable: {ex.Message}"); }
        }

        bool promoted = File.Exists(UserChangelogPath) &&
                        ReleaseChangelog.Parse(File.ReadAllText(UserChangelogPath)).Releases.Any(r => r.Version == version);
        string notes = string.Empty;
        if (state != ResumeState.Published)
        {
            try { notes = PrepareNotes(problems); }
            catch (IOException ex) { problems.Add("docs/CHANGELOG.md could not be read: " + ex.Message); }
        }
        if (state != ResumeState.Published && notesCommitUnpushed)
            problems.Add($"HEAD is a release-notes commit for {tag}, but {tag} is not published. Check `git log` and the GitHub release.");
        if (state == ResumeState.Published && promoted && !notesCommitUnpushed)
            problems.Add($"{tag} is already published and its notes are recorded. Nothing to resume.");

        if (problems.Count > 0)
        {
            log.Blocked("RELEASE BLOCKED - the unfinished last release cannot be finished safely; nothing was changed", problems);
            return null;
        }

        var plan = new ReleasePlan(version, tag, branch, notesCommitUnpushed ? tagSha : headSha, notes);
        log.Banner("###########################################################");
        log.Banner(state switch
        {
            ResumeState.Published => $"ABOUT TO RECORD THE RELEASE NOTES OF THE PUBLISHED {tag}",
            ResumeState.Draft => $"ABOUT TO REPLACE THE DRAFT OF {tag} AND PUBLISH IT TO EVERY USER",
            _ => $"ABOUT TO PUBLISH {tag} TO EVERY USER (its commit and tag are already on GitHub)",
        });
        log.Banner("###########################################################");
        return Confirm(log) ? new ResumePlan(plan, state, promoted, notesCommitUnpushed) : null;
    }

    internal static string PrepareNotes(List<string> problems)
    {
        if (!File.Exists(UserChangelogPath))
        {
            problems.Add($"{UserChangelogPath} is missing.");
            return string.Empty;
        }
        ReleaseChangelog changelog = ReleaseChangelog.Parse(File.ReadAllText(UserChangelogPath));
        ReleaseChangelog.Section? upcoming = changelog.Find(ReleaseChangelog.UpcomingTitle);
        if (upcoming is null)
        {
            problems.Add($"{UserChangelogPath} has no '## {ReleaseChangelog.UpcomingTitle}' section.");
            return string.Empty;
        }
        foreach (string problem in ReleaseChangelog.LintUserNotes(upcoming.Bullets))
            problems.Add("Release notes: " + problem);
        if (!File.Exists(TechnicalLogPath) ||
            ReleaseChangelog.Parse(File.ReadAllText(TechnicalLogPath)).Find(ReleaseChangelog.UnreleasedTitle) is null)
            problems.Add($"{TechnicalLogPath} has no '## {ReleaseChangelog.UnreleasedTitle}' section (the technical change log).");
        return upcoming.Text;
    }

    internal const string NoPromptTag = "RELNOPROMPT_01";

    private static bool Confirm(BuildLog log)
    {
        log.Warn($"[RELEASE] {NoPromptTag}: publishing now. Running build.cmd is the confirmation; no PUBLISH prompt (owner decision 2026-11-22).");
        return true;
    }

    public static bool CommitVersion(ReleasePlan plan, BuildLog log)
    {
        SynchronizeVersionFiles(plan.Version, log);
        string[] files = VersionFiles.Where(File.Exists).ToArray();
        if (!Git(out _, ["add", "--", .. files]) ||
            !Git(out _, "commit", "--quiet", "-m", $"release: {plan.Tag}", "-m", "Version files stamped by FvsBuild (RELGATE_01).") ||
            !Git(out _, "tag", "-a", plan.Tag, "-m", GitHubReleasePublisher.ReleaseTitle(plan)))
        {
            log.Error("ERROR: [RELEASE] The release commit or tag could not be created.");
            Undo(plan, log);
            return false;
        }
        log.Info($"[RELEASE] Committed the version files and tagged {plan.Tag} (local only until the build succeeds).");
        return true;
    }

    public static void Undo(ReleasePlan plan, BuildLog log, string root = ".")
    {
        Git(out _, "-C", root, "tag", "-d", plan.Tag);
        bool undone = false;
        if (plan.BaseSha.Length > 0 && FirstLine(root, "rev-parse", "HEAD") is { Length: > 0 } head)
        {
            if (head == plan.BaseSha)
            {
                string[] files = VersionFiles.Where(f => File.Exists(Path.Combine(root, f))).ToArray();
                undone = Git(out _, ["-C", root, "restore", "--staged", "--worktree", "--source=" + plan.BaseSha, "--", .. files]);
            }
            else if (FirstLine(root, "rev-parse", "HEAD^") == plan.BaseSha && FirstLine(root, "log", "-1", "--format=%s") == "release: " + plan.Tag)
                undone = Git(out _, "-C", root, "reset", "--keep", "--quiet", plan.BaseSha);
        }
        if (undone)
            log.Info($"[RELEASE] Undone: the checkout is back at {plan.BaseSha[..Math.Min(12, plan.BaseSha.Length)]} and the tag was removed.");
        else
            log.Warn("[RELEASE] Could not return to the starting commit without losing newer work, so the files were left as they are. Check `git status` and `git log`.");
    }

    private static string FirstLine(string root, params string[] args) =>
        Git(out List<string> lines, ["-C", root, .. args]) && lines.Count > 0 ? lines[0].Trim() : string.Empty;

    public static bool TreeStillClean(BuildLog log)
    {
        if (Git(out List<string> status, "status", "--porcelain", "--untracked-files=normal", "--", ".", ":(exclude)developer_tools/test-window.json") && status.Count == 0) return true;
        log.Error("ERROR: [RELEASE] The build changed files that git tracks, so the binary would not match the tagged source:");
        foreach (string line in status.Take(20)) log.Error("    " + line);
        return false;
    }

    public static bool PushRelease(ReleasePlan plan, BuildLog log, string root = ".")
    {
        if (Git(out _, "-C", root, "push", "--atomic", "--quiet", "origin", "HEAD:refs/heads/" + plan.Branch, "refs/tags/" + plan.Tag))
        {
            log.Info($"[RELEASE] Pushed the release commit and tag {plan.Tag}.");
            return true;
        }
        if (FirstLine(root, "rev-parse", "HEAD") is { Length: > 0 } head &&
            FirstLine(root, "ls-remote", "origin", $"refs/tags/{plan.Tag}^{{}}").StartsWith(head + "\t", StringComparison.Ordinal))
        {
            log.Warn("[RELEASE] The push reported an error, but GitHub has the release commit and tag. Continuing.");
            return true;
        }
        log.Error("ERROR: [RELEASE] The release commit and tag could not be pushed (someone else pushed meanwhile, or no network).");
        return false;
    }

    public static bool RecordReleaseNotes(ReleasePlan plan, BuildLog log)
    {
        try
        {
            var date = DateOnly.FromDateTime(DateTime.UtcNow);
            PromoteFile(UserChangelogPath, ReleaseChangelog.UpcomingTitle, plan.Version, date, ReleaseChangelog.PublicReleasesKept,
                UserChangelogArchivePath, "Free Video Studio — Older Release Notes");
            if (File.Exists(TechnicalLogPath))
                PromoteFile(TechnicalLogPath, ReleaseChangelog.UnreleasedTitle, plan.Version, date, ReleaseChangelog.TechnicalReleasesKept,
                    TechnicalLogArchivePath, "Free Video Studio — Older Technical Change Log");
            string[] files = new[] { UserChangelogPath, TechnicalLogPath, UserChangelogArchivePath, TechnicalLogArchivePath }.Where(File.Exists).ToArray();
            if (!Git(out _, ["add", "--", .. files]) ||
                !Git(out _, "commit", "--quiet", "-m", NotesCommitSubject(plan.Tag), "-m", "Upcoming/Unreleased promoted by FvsBuild (RELNOTES_01)."))
            {
                log.Warn("[RELEASE] The release notes were promoted locally but could not be committed. Commit docs/ as '" + NotesCommitSubject(plan.Tag) + "', then run build.cmd again.");
                return false;
            }
            return PushReleaseNotes(plan, log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            log.Warn("[RELEASE] The release notes could not be promoted: " + ex.Message + " Promote '## Upcoming' by hand.");
            return false;
        }
    }

    public static bool PushReleaseNotes(ReleasePlan plan, BuildLog log)
    {
        if (Git(out _, "push", "--quiet", "origin", "HEAD:refs/heads/" + plan.Branch))
        {
            log.Info($"[RELEASE] docs/CHANGELOG.md and docs/changes.md now record {plan.Tag}; a fresh '## Upcoming' is ready.");
            return true;
        }
        log.Warn($"[RELEASE] The release-notes commit for {plan.Tag} is saved here but could not be pushed. Run build.cmd again: it pushes it first.");
        return false;
    }

    internal static string NotesCommitSubject(string tag) => "docs: release notes for " + tag;

    private static bool IsUnpushedNotesCommit(string tag, string tagSha)
    {
        if (!Git(out List<string> parent, "rev-parse", "-q", "--verify", "HEAD^") || parent.Count != 1 ||
            !string.Equals(parent[0], tagSha, StringComparison.OrdinalIgnoreCase)) return false;
        if (!Git(out List<string> subject, "log", "-1", "--format=%s", "HEAD") || subject.Count != 1 ||
            !string.Equals(subject[0], NotesCommitSubject(tag), StringComparison.Ordinal)) return false;
        return !(Git(out List<string> containing, "branch", "-r", "--contains", "HEAD") && containing.Count > 0);
    }

    internal static void PromoteFile(string path, string pendingTitle, string version, DateOnly date, int keep,
        string archivePath, string archiveTitle)
    {
        ReleaseChangelog log = ReleaseChangelog.Parse(File.ReadAllText(path));
        IReadOnlyList<ReleaseChangelog.Section> removed = log.Promote(pendingTitle, version, date, keep);
        if (removed.Count > 0)
            File.WriteAllText(archivePath, ReleaseChangelog.Archive(File.Exists(archivePath) ? File.ReadAllText(archivePath) : null, removed, archiveTitle));
        File.WriteAllText(path, log.ToString());
    }

    internal static void SynchronizeVersionFiles(string buildVersion, BuildLog log)
    {
        log.Info($"[VERSION] Synchronizing version '{buildVersion}' across project files...");
        WriteText("version.txt", buildVersion.Trim() + Environment.NewLine, log);
        WriteText("Directory.Build.props", $"""
<Project>
  <PropertyGroup>
    <Version>{buildVersion}</Version>
    <AssemblyVersion>{buildVersion}</AssemblyVersion>
    <FileVersion>{buildVersion}</FileVersion>
    <InformationalVersion>{buildVersion}</InformationalVersion>
    <ProductVersion>{buildVersion}</ProductVersion>
  </PropertyGroup>
</Project>

""", log);
        UpdateCsprojVersion(VersionFiles[2], buildVersion, log);
        UpdateCsprojVersion(VersionFiles[3], buildVersion, log);
        try
        {
            string manifest = File.ReadAllText(VersionFiles[4]);
            string updated = AssemblyIdentityVersion().Replace(manifest, "${1}" + buildVersion + "${2}");
            if (updated != manifest) File.WriteAllText(VersionFiles[4], updated);
            log.Info($"[VERSION] Updated {VersionFiles[4]}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"[VERSION] Failed to update app.manifest: {ex.Message}");
        }
    }

    private static void WriteText(string path, string text, BuildLog log)
    {
        try
        {
            File.WriteAllText(path, text);
            log.Info($"[VERSION] Updated {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"[VERSION] Failed to update {path}: {ex.Message}");
        }
    }

    private static void UpdateCsprojVersion(string csprojPath, string buildVersion, BuildLog log)
    {
        if (!File.Exists(csprojPath))
        {
            log.Warn($"[VERSION] Project file not found: {csprojPath}");
            return;
        }
        try
        {
            string content = File.ReadAllText(csprojPath);
            foreach (string element in new[] { "Version", "AssemblyVersion", "FileVersion", "InformationalVersion" })
                content = Regex.Replace(content, $"<{element}>.*?</{element}>", $"<{element}>{buildVersion}</{element}>");
            File.WriteAllText(csprojPath, content);
            log.Info($"[VERSION] Updated {csprojPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"[VERSION] Failed to update {csprojPath}: {ex.Message}");
        }
    }

    internal static readonly string[] RequiredChecks = ["Fix sentinels", "Release records", "Build + test (Windows)", "LFS pointers resolve"];

    internal const string AotCheck = "NativeAOT publish";

    private static void RequireGreenCi(string sha, List<string> problems)
    {
        if (!Cli.TryCapture("gh", ["api", "repos/{owner}/{repo}/commits/" + sha + "/check-runs?per_page=100"], out List<string> lines))
        {
            problems.Add("Could not read the CI results for " + sha[..Math.Min(12, sha.Length)] + " from GitHub (gh api). A release needs green CI.");
            return;
        }
        string[] required = [.. RequiredChecks, AotCheck];
        foreach (string problem in CiProblems(string.Join("\n", lines), required))
            problems.Add(problem + " Wait for CI to finish (or fix it) and run again.");
    }

    internal static IReadOnlyList<string> CiProblems(string checkRunsJson, IReadOnlyList<string> required)
    {
        var problems = new List<string>();
        System.Text.Json.Nodes.JsonArray runs;
        try
        {
            runs = System.Text.Json.Nodes.JsonNode.Parse(checkRunsJson)?["check_runs"]?.AsArray() ?? [];
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return ["The CI results from GitHub could not be read."];
        }
        foreach (string name in required)
        {
            System.Text.Json.Nodes.JsonNode? latest = runs
                .Where(r => string.Equals(r?["name"]?.GetValue<string>(), name, StringComparison.Ordinal))
                .OrderByDescending(r => r?["started_at"]?.GetValue<string>() ?? string.Empty, StringComparer.Ordinal)
                .FirstOrDefault();
            if (latest is null) { problems.Add($"CI job '{name}' has not run on this commit."); continue; }
            string status = latest["status"]?.GetValue<string>() ?? "unknown";
            string conclusion = latest["conclusion"]?.GetValue<string>() ?? string.Empty;
            if (status != "completed") problems.Add($"CI job '{name}' is still {status}.");
            else if (conclusion != "success") problems.Add($"CI job '{name}' did not pass ({conclusion}).");
        }
        return problems;
    }

    internal static bool HasUnfinishedRelease(BuildLog log)
    {
        string version = File.Exists("version.txt") ? File.ReadAllText("version.txt").Trim() : string.Empty;
        if (!Version.TryParse(version, out _)) return false;
        string tag = "v" + version;
        string headSha = Git(out List<string> h, "rev-parse", "HEAD") && h.Count == 1 ? h[0] : string.Empty;
        string tagSha = Git(out List<string> t, "rev-parse", "-q", "--verify", "refs/tags/" + tag + "^{commit}") && t.Count == 1 ? t[0] : string.Empty;
        if (headSha.Length == 0 || tagSha.Length == 0) return false;
        if (!string.Equals(headSha, tagSha, StringComparison.OrdinalIgnoreCase) && !IsUnpushedNotesCommit(tag, tagSha)) return false;
        if (!(Git(out List<string> remoteTag, "ls-remote", "--tags", "origin", "refs/tags/" + tag) && remoteTag.Count > 0)) return false;
        log.Info($"[RELEASE] HEAD is the pushed release commit of {tag}: checking whether that release is finished (RELRESUME_02)...");
        return true;
    }

    internal static void RunLocalChecks(List<string> problems, BuildLog log, bool requireCleanTree)
    {
        List<(string What, string Tool, string[] Args)> checks =
        [
            ("Fix sentinels", "dotnet", ["run", "--project", "build/FvsVerify/FvsVerify.csproj", "-c", "Release", "--", Environment.CurrentDirectory]),
            ("Core tests", "dotnet", ["test", "tests/FreeVideoStudio.Core.Tests/FreeVideoStudio.Core.Tests.csproj", "-c", "Release"]),
            ("App tests (architecture ratchets)", "dotnet", ["test", "tests/FreeVideoStudio.App.Tests/FreeVideoStudio.App.Tests.csproj", "-c", "Release"]),
        ];
        if (requireCleanTree) checks.Add(AvGateCheck);
        foreach ((string what, string tool, string[] args) in checks)
        {
            log.Info($"[RELEASE] Running {what} before anything is stamped (RELQA_01)...");
            if (Cli.RunStreaming(tool, args, log) != 0)
            {
                problems.Add($"{what} failed on this machine ({tool} {string.Join(' ', args.Take(4))}). Fix it before releasing.");
                return;
            }
        }
        if (requireCleanTree && !TreeStillClean(log)) problems.Add("Running the checks changed tracked files. Commit or revert them.");
    }

    internal static readonly (string What, string Tool, string[] Args) AvGateCheck =
        ("A/V regression gate (tests\\run-av-tests.cmd, RELAVGATE_01)", "powershell",
         ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "tests/run-av-tests.ps1", "full"]);

    private static void RequireChangelogMatchesTags(List<string> problems)
    {
        if (!File.Exists(UserChangelogPath)) return;
        if (!Git(out List<string> remoteTags, "ls-remote", "--tags", "origin"))
        {
            problems.Add("Could not list the tags on GitHub (git ls-remote --tags origin).");
            return;
        }
        foreach (string missing in HeadingsWithoutTags(File.ReadAllText(UserChangelogPath), remoteTags))
            problems.Add($"{UserChangelogPath} has a '## v{missing}' section but GitHub has no tag v{missing}. Move it to {UserChangelogArchivePath}.");
    }

    internal static IReadOnlyList<string> HeadingsWithoutTags(string changelogText, IEnumerable<string> lsRemoteLines)
    {
        var tags = new HashSet<string>(lsRemoteLines
            .Select(l => l.Split('\t', ' ').LastOrDefault() ?? string.Empty)
            .Select(r => r.Replace("refs/tags/", string.Empty, StringComparison.Ordinal).Replace("^{}", string.Empty, StringComparison.Ordinal)),
            StringComparer.OrdinalIgnoreCase);
        return ReleaseChangelog.Parse(changelogText).Releases
            .Select(r => r.Version!)
            .Where(v => !tags.Contains("v" + v))
            .ToList();
    }

    private static void RequireNotesNotAlreadyPublished(string notes, List<string> problems)
    {
        if (notes.Length == 0) return;
        if (!Cli.TryCapture("gh", ["release", "view", "--json", "tagName,body"], out List<string> lines)) return;
        try
        {
            var latest = System.Text.Json.Nodes.JsonNode.Parse(string.Join("\n", lines));
            string body = latest?["body"]?.GetValue<string>() ?? string.Empty;
            if (SameNotes(body, notes))
                problems.Add($"The '## Upcoming' notes are exactly the notes of the published {latest?["tagName"]?.GetValue<string>()}. "
                           + "Its notes were never promoted: run build.cmd again to finish that release first, then add new notes.");
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            problems.Add("The newest GitHub release could not be read to compare its notes.");
        }
    }

    internal static bool SameNotes(string a, string b)
    {
        static string Norm(string t) => string.Join("\n", t.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Select(l => l.Trim()).Where(l => l.Length > 0));
        return Norm(a).Length > 0 && string.Equals(Norm(a), Norm(b), StringComparison.Ordinal);
    }

    internal const string UserChangelogArchivePath = "docs/CHANGELOG_ARCHIVE.md";

    internal const string TechnicalLogArchivePath = "docs/changes_ARCHIVE.md";

    private static bool Git(out List<string> output, params string[] args) => Cli.TryCapture("git", args, out output);

    internal static string NewVersion(DateTime utcNow) => utcNow.ToString("yyyy.MM.dd.HHmm", CultureInfo.InvariantCulture);

    internal static string NewDevVersion(DateTime utcNow) =>
        string.Create(CultureInfo.InvariantCulture, $"0.{utcNow.Year % 100 * 100 + utcNow.Month}.{utcNow.Day * 100 + utcNow.Hour}.{utcNow.Minute}");

    [GeneratedRegex(@"(<assemblyIdentity\s+version="")[^""]*("")")]
    private static partial Regex AssemblyIdentityVersion();
}
