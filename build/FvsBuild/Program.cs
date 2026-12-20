using System.Globalization;

namespace FvsBuild;

internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitBuildFailed = 1;
    private const int ExitPublishIncomplete = 2;

    private static int Main(string[] args)
    {
        if (args.Contains("--dev-runtime") && args.Length != 1)
        {
            Console.Error.WriteLine("--dev-runtime must be used alone; no release pipeline was started.");
            return ExitBuildFailed;
        }
        bool devMode = args.Any(a => a.Equals("--dev", StringComparison.OrdinalIgnoreCase));
        bool stageOnly = args.Any(a => a.Equals("--stage-only", StringComparison.OrdinalIgnoreCase));
        bool protectRootKey = args.Any(a => a.Equals("--protect-root-key", StringComparison.OrdinalIgnoreCase));
        if (args.Any(a => a.Equals("--help", StringComparison.OrdinalIgnoreCase) || a.Equals("-h", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine("build.cmd      official release: release gate, build, publish to GitHub as latest.");
            Console.WriteLine("               An unfinished earlier release (tag pushed, release missing) is finished first (RELRESUME_02).");
            Console.WriteLine("dev_build.cmd  local build (--dev): sentinels + tests, NativeAOT, installer; git and GitHub untouched.");
            Console.WriteLine("Neither command takes arguments (ONECMD_01). Internal: --stage-only (CI), --dev-runtime (dev.cmd),");
            Console.WriteLine("--protect-root-key (ROOTKEY_01 maintenance).");
            Console.WriteLine("Steps called by the shared RepoBuild (build/app.json): --release-gate <version>, --build-only <version>|--dev, --publish-only.");
            return ExitOk;
        }

        Environment.CurrentDirectory = FindRepoRoot();
        if (args.Length > 0 && args[0] is "--release-gate" or "--build-only" or "--publish-only")
            return RunRepoBuildStep(args);
        if (args.Length == 1 && args[0] == "--dev-runtime")
        {
            string destination = Path.GetFullPath(".dev-run/app");
            Directory.CreateDirectory(destination);
            using BuildLog runtimeLog = new(Path.GetFullPath(".dev-run/staging.log"));
            if (!Staging.StageDependencies(runtimeLog, destination)) return ExitBuildFailed;
            FreeVideoStudio.Core.Infrastructure.RuntimePayloadManifest.FromFolder(destination).Write(destination);
            return ExitOk;
        }
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (IOException) { }

        DateTimeOffset started = DateTimeOffset.Now;
        using BuildLog log = new("build.log");
        if (protectRootKey)
        {
            int protectedExit = CodeSigning.ProtectRootKey(log);
            log.WriteVerdictAndClose(protectedExit, DateTimeOffset.Now - started);
            return protectedExit;
        }
        bool publish = !devMode && !stageOnly;
        if (publish && ReleaseGate.HasUnfinishedRelease(log))
        {
            return RunResume(log, started);
        }
        int exitCode = RunPipeline(log, publish, devMode, stageOnly, started);
        return exitCode;
    }

    private static int RunRepoBuildStep(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (IOException) { }
        DateTimeOffset started = DateTimeOffset.Now;
        using BuildLog log = new("obj/fvsbuild-step.log");
        switch (args[0])
        {
            case "--release-gate" when args.Length == 2:
                return ReleaseGate.Preflight(args[1], log, calledByRepoBuild: true) is null ? ExitBuildFailed : ExitOk;
            case "--build-only" when args.Length == 2:
            {
                bool dev = args[1] == "--dev";
                string version = dev ? ReleaseGate.NewDevVersion(DateTime.UtcNow) : args[1];
                SmartUpdateBuilder.IsDevBuild = dev;
                CodeSigning.DevBuild = dev;
                log.Info($"Build version: {version}  ({(dev ? "Local Dev" : "NativeAOT win-x64")})");
                Staging.TerminateProcesses(log);
                Staging.PrepareCompiledDir(log, dev);
                Staging.CleanAll(log);
                bool built = Cli.EnsureMsvcToolchain(log) && RunNativeAotStages(log, version);
                if (built && !dev && CodeSigning.SignedWithLocalDevCertificate)
                    log.Warn("[PUBLISH] Signed with the repository publisher certificate (SIGNLOCAL_02). New downloaders see SmartScreen's 'unknown publisher' once.");
                return built ? ExitOk : ExitBuildFailed;
            }
            case "--publish-only" when args.Length == 1:
                if (!ReleaseGate.HasUnfinishedRelease(log))
                {
                    log.Error("ERROR: --publish-only needs HEAD to be a pushed release commit whose tag has no published release yet.");
                    return ExitBuildFailed;
                }
                return RunResume(log, started);
            default:
                Console.Error.WriteLine("Usage: --release-gate <version> | --build-only <version>|--dev | --publish-only");
                return ExitBuildFailed;
        }
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FreeVideoStudio.sln")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        return Environment.CurrentDirectory;
    }

    private static int RunPipeline(BuildLog log, bool publish, bool devMode, bool stageOnly, DateTimeOffset started)
    {
        string buildVersion = devMode ? ReleaseGate.NewDevVersion(DateTime.UtcNow) : ReleaseGate.NewVersion(DateTime.UtcNow);
        string tag = "v" + buildVersion;
        string flavor = devMode ? "Local Dev" : "NativeAOT win-x64";
        SmartUpdateBuilder.IsDevBuild = devMode;
        CodeSigning.DevBuild = devMode || stageOnly;
        log.Info($"Build version: {buildVersion}  (tag {tag})");

        ReleasePlan? plan = null;
        if (publish)
        {
            plan = ReleaseGate.Preflight(buildVersion, log);
            if (plan is null)
            {
                log.WriteVerdictAndClose(ExitBuildFailed, DateTimeOffset.Now - started);
                return ExitBuildFailed;
            }
            if (!ReleaseGate.CommitVersion(plan, log)) return FailBuild(log, started);
        }
        else
        {
            log.Info("[VERSION] Not an official release: the repository's version files are left unchanged.");
            if (devMode && !stageOnly)
            {
                log.Info($"[VERSION] Dev build {buildVersion}: ranks below every release, so it is never mistaken for one (DEVVERSION_01).");
                var problems = new List<string>();
                ReleaseGate.RunLocalChecks(problems, log, requireCleanTree: false);
                if (problems.Count > 0)
                {
                    log.Blocked("DEV BUILD BLOCKED - nothing was built", problems);
                    log.WriteVerdictAndClose(ExitBuildFailed, DateTimeOffset.Now - started);
                    return ExitBuildFailed;
                }
            }
        }

        try
        {
            if (stageOnly)
            {
                log.Banner("###########################################################");
                log.Banner("STAGE-ONLY: staging + manifests, then stop. .\\compiled is untouched.");
                log.Banner("###########################################################");
                Staging.PurgeTempArtifacts(log);
                bool staged = Staging.Publish(Staging.StagingDirPath, buildVersion, log, "Publishing raw payload to staging...")
                              && Staging.StageDependencies(log)
                              && Staging.WriteManifests(log);
                if (!staged)
                {
                    return FailBuild(log, started);
                }
                log.Banner("###########################################################");
                log.Success($"SUCCESS: staging diagnostic build completed: {Staging.StagingDirPath}");
                log.Info("Staging folder kept for inspection: .\\obj\\StandaloneTemp\\Staging");
                log.Banner("###########################################################");
                log.WriteVerdictAndClose(ExitOk, DateTimeOffset.Now - started);
                return ExitOk;
            }

            log.Banner("###########################################################");
            log.Banner(devMode ? "PREPARING LOCAL BUILD ENVIRONMENT..." : "PURGING PREVIOUS BUILD ARTIFACTS...");
            log.Banner("###########################################################");
            Staging.TerminateProcesses(log);
            Staging.PrepareCompiledDir(log, devMode);
            Staging.CleanAll(log);

            log.Banner(string.Empty);
            log.Banner("###########################################################");
            log.Banner("CHECKING NATIVE AOT TOOLCHAIN...");
            log.Banner("###########################################################");
            if (!Cli.EnsureMsvcToolchain(log))
            {
                return FailRelease(plan, log, started);
            }

            log.Banner(string.Empty);
            log.Banner("###########################################################");
            log.Banner($"BUILDING Free Video Studio: {flavor}");
            log.Banner("###########################################################");
            if (!RunNativeAotStages(log, buildVersion))
            {
                return FailRelease(plan, log, started);
            }

            log.Banner(string.Empty);
            log.Banner("###########################################################");
            log.Success(devMode
                ? "SUCCESS: Local dev build completed successfully."
                : "SUCCESS: Build completed successfully.");
            log.Banner(string.Empty);
            log.Info($"Native EXE: {Staging.CompiledExePath}");
            log.Info("Log file:  .\\build.log  (first line: OK / WARN / FAIL)");
            log.Banner("###########################################################");

            if (plan is null)
            {
                if (!devMode)
                {
                    log.Info(string.Empty);
                    log.Info("[PUBLISH] Skipped: not an official release. GitHub was not touched.");
                }
                log.WriteVerdictAndClose(ExitOk, DateTimeOffset.Now - started);
                return ExitOk;
            }

            if (CodeSigning.SignedWithLocalDevCertificate)
            {
                log.Banner(string.Empty);
                log.Warn("[PUBLISH] Signed with the repository publisher certificate (SIGNLOCAL_02, publishing by user decision).");
                log.Warn("[PUBLISH] In-app updates verify against the built-in publisher root and install for everyone");
                log.Warn("[PUBLISH] (UPDATEPIN_01). New downloaders still see SmartScreen's 'unknown publisher' once.");
            }

            if (!ReleaseGate.TreeStillClean(log)) return FailRelease(plan, log, started);

            log.Banner(string.Empty);
            log.Banner("###########################################################");
            log.Banner("PUBLISHING RELEASE TO GITHUB...");
            log.Banner("###########################################################");
            if (!ReleaseGate.PushRelease(plan, log))
            {
                ReleaseGate.Undo(plan, log);
                log.Warn("BUILD OK - but nothing was published: the release commit and tag could not be pushed.");
                log.WriteVerdictAndClose(ExitPublishIncomplete, DateTimeOffset.Now - started);
                return ExitPublishIncomplete;
            }
            bool published = GitHubReleasePublisher.Publish(Staging.CompiledExePath, plan, log);
            if (published)
            {
                SmartUpdateBuilder.MarkReleased(buildVersion, log);
                bool notesRecorded = ReleaseGate.RecordReleaseNotes(plan, log);
                ReleaseChecklist.PrepareAndOpen(buildVersion, tag, Staging.CompiledExePath, log);
                return FinishPublished(notesRecorded, tag, log, started);
            }
            log.Banner(string.Empty);
            log.Banner("###########################################################");
            log.Warn("BUILD OK - but the release was NOT published.");
            log.Warn($"The commit and tag {tag} ARE on GitHub; only the release itself is missing (reason above).");
            log.Warn("docs/CHANGELOG.md still has its notes under '## Upcoming'. Run build.cmd again: it finishes THIS release first (RELRESUME_02).");
            log.Warn(".\\compiled\\FreeVideoStudio.exe is good and usable.");
            log.Banner("###########################################################");
            log.WriteVerdictAndClose(ExitPublishIncomplete, DateTimeOffset.Now - started);
            return ExitPublishIncomplete;
        }
        catch (Exception ex)
        {
            log.Error($"ERROR: unhandled build failure: {ex}");
            return FailRelease(plan, log, started);
        }
    }

    private static int RunResume(BuildLog log, DateTimeOffset started)
    {
        ReleaseGate.ResumePlan? resume = ReleaseGate.PreflightResume(log);
        if (resume is null)
        {
            log.WriteVerdictAndClose(ExitBuildFailed, DateTimeOffset.Now - started);
            return ExitBuildFailed;
        }
        ReleasePlan plan = resume.Plan;
        if (resume.State != ReleaseGate.ResumeState.Published)
        {
            log.Banner("PUBLISHING RELEASE TO GITHUB (RESUMED)...");
            if (!GitHubReleasePublisher.Publish(Staging.CompiledExePath, plan, log))
            {
                log.Warn($"The release {plan.Tag} is still not published (reason above). Fix it and run build.cmd again.");
                log.WriteVerdictAndClose(ExitPublishIncomplete, DateTimeOffset.Now - started);
                return ExitPublishIncomplete;
            }
            SmartUpdateBuilder.MarkReleased(plan.Version, log);
        }
        bool notesRecorded = resume.NotesCommitUnpushed ? ReleaseGate.PushReleaseNotes(plan, log)
            : resume.NotesAlreadyPromoted || ReleaseGate.RecordReleaseNotes(plan, log);
        if (resume.State != ReleaseGate.ResumeState.Published)
            ReleaseChecklist.PrepareAndOpen(plan.Version, plan.Tag, Staging.CompiledExePath, log);
        return FinishPublished(notesRecorded, plan.Tag, log, started);
    }

    private static int FinishPublished(bool notesRecorded, string tag, BuildLog log, DateTimeOffset started)
    {
        if (notesRecorded)
        {
            log.WriteVerdictAndClose(ExitOk, DateTimeOffset.Now - started);
            return ExitOk;
        }
        log.Banner(string.Empty);
        log.Banner("###########################################################");
        log.Warn($"RELEASE {tag} IS PUBLISHED - but its release notes are not on GitHub yet (reason above).");
        log.Warn("Run build.cmd again: it saves the notes first, before any new release (RELNOTESPUSH_01).");
        log.Banner("###########################################################");
        log.WriteVerdictAndClose(ExitPublishIncomplete, DateTimeOffset.Now - started);
        return ExitPublishIncomplete;
    }

    private static int FailRelease(ReleasePlan? plan, BuildLog log, DateTimeOffset started)
    {
        if (plan is not null) ReleaseGate.Undo(plan, log);
        return FailBuild(log, started);
    }

    private static bool RunNativeAotStages(BuildLog log, string buildVersion)
    {
        Staging.PurgeTempArtifacts(log);

        if (!Staging.Publish(Staging.StagingDirPath, buildVersion, log, "2. Publishing the program to staging..."))
        {
            return false;
        }
        if (!Staging.StageDependencies(log))
        {
            return false;
        }
        if (!PeIdentity.FixOriginalFilename(Staging.StagedProgramPath, log)) return false;
        if (!CodeSigning.SignIfNeeded(Staging.StagedProgramPath, log)) return false;
        if (!CodeSigning.SignDependenciesWhenPubliclyTrusted(Staging.StagingDirPath, Staging.StagedProgramPath, log)) return false;
        if (!Staging.WriteManifests(log))
        {
            return false;
        }
        if (!SmartUpdateBuilder.Prepare(buildVersion, Staging.StagingDirPath, Staging.InstallerListDirPath, log)) return false;
        if (!InnoInstaller.Build(buildVersion, Staging.StagingDirPath, Staging.InstallerListDirPath, Staging.CompiledDirPath, log))
        {
            return false;
        }
        if (!CodeSigning.SignIfNeeded(Staging.CompiledExePath, log))
        {
            return false;
        }
        if (!SmartUpdateBuilder.Finish(buildVersion, Staging.CompiledExePath, log)) return false;
        if (!Staging.ValidateCompiledOutput(log))
        {
            return false;
        }
        Staging.CleanupTempArtifacts(log);
        return true;
    }

    private static int FailBuild(BuildLog log, DateTimeOffset started)
    {
        log.Banner(string.Empty);
        log.Banner("###########################################################");
        log.Error("BUILD FAILED - nothing was published.");
        log.Error("The existing GitHub release was NOT touched.");
        log.Error("Scroll up for the first ERROR line, or read .\\build.log");
        log.Banner("###########################################################");
        log.WriteVerdictAndClose(ExitBuildFailed, DateTimeOffset.Now - started);
        return ExitBuildFailed;
    }
}
