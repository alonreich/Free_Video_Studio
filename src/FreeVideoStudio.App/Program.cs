using System.Text.Json.Nodes;
using FreeVideoStudio.App;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Ipc;
using Avalonia;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Abstractions;

try
{
    DevelopmentEnvironment.InitializeFromRuntimeMarker();
    if (args.FirstOrDefault() == DevFactoryReset.WorkerArgument) return DevFactoryReset.RunWorker(args);
    if (DevelopmentEnvironment.IsActive && args.Any(a =>
        a.StartsWith("--upgrade-", StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("--install", StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("--uninstall", StringComparison.OrdinalIgnoreCase) ||
        a.Equals("--cleanup-worker", StringComparison.OrdinalIgnoreCase) ||
        a.Equals("--complete-user-migration", StringComparison.OrdinalIgnoreCase)))
    {
        Console.Error.WriteLine("Installation and update workers are disabled for a development copy.");
        return 1;
    }
    RuntimeLog.SetDeploymentPhase(true);
    if (args.FirstOrDefault() == "--upgrade-worker")
    {
        NativeHelpers.RestrictDllSearchToSystem32();
        return await UpgradeInstallWorker.RunAsync(args);
    }
    if (args.FirstOrDefault() == "--upgrade-broker") return await UpgradeBrokerHost.RunAsync(args);
    if (args.FirstOrDefault() == "--upgrade-probe") return UpgradeInstallWorker.Probe();
    if (args.FirstOrDefault() == "--upgrade-maintenance") return await UpgradeInstallWorker.MaintainAsync();
    if (args.FirstOrDefault() == FreeVideoStudio.App.ViewModels.ExportViewModel.ApplyRdpGpuPolicyArgument)
        return FreeVideoStudio.App.ViewModels.ExportViewModel.ApplyRdpGpuPolicyElevated();
    if (args.FirstOrDefault() == "--complete-user-migration")
    {
        await UpgradeCoordinator.CompleteUserAsync();
        return 0;
    }

    if (!DevelopmentEnvironment.IsActive && DeploymentLifecycle.ShouldHandle(args))
    {
        return await DeploymentLifecycle.RunAsync(args);
    }

    if (!DevelopmentEnvironment.IsActive && DeploymentFootprint.IsRunningFromInstallPath() && !args.Contains("--upgrade-health"))
    {
        if (UpgradeCoordinator.HasPendingSession || UpgradeCoordinator.HasPendingMachine)
            return await UpgradeCoordinator.LaunchAsync(["--wait-pid", Environment.ProcessId.ToString()], recovery: true);
        await UpgradeCoordinator.CompleteUserAsync();
    }
}
catch (Exception ex)
{
    RuntimeLog.Fail("Startup migration", ex.ToString());
    NativeDialog.ShowError("Startup or update recovery could not finish. Your saved files have been kept.\n\n" + FreeVideoStudio.App.Infrastructure.UserFacingError.Describe(ex),
        "Free Video Studio");
    return 1;
}

RuntimeLog.SetDeploymentPhase(false);

FreeVideoStudio.Core.Infrastructure.CoreLogger.InfoAction = RuntimeLog.Info;
FreeVideoStudio.Core.Infrastructure.CoreLogger.FailAction = RuntimeLog.Fail;
FreeVideoStudio.Core.Infrastructure.CoreLogger.DebugAction = RuntimeLog.Debug;
FreeVideoStudio.Core.Infrastructure.CoreLogger.WarnAction = RuntimeLog.WarnThrottled;
FreeVideoStudio.Core.Infrastructure.CoreLogger.AppendAction = RuntimeLog.AppendRaw;
RuntimeLog.InitializeAppName(args);
RuntimeLog.ResetForProcess();

AppDomain.CurrentDomain.UnhandledException += (s, e) =>
{
    string detail = e.ExceptionObject is Exception ex
        ? $"{ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex}"
        : $"Non-Exception object: {e.ExceptionObject}";
    RuntimeLog.EmergencyWrite("FATAL UNHANDLED", detail);
    RuntimeLog.Fail("FATAL UNHANDLED", detail);
};

TaskScheduler.UnobservedTaskException += (s, e) =>
{
    if (e.Exception?.ToString().Contains("OpenSharedResource failed") == true)
    {
        RuntimeLog.Info("MPV-Interop", "Ignored benign OpenSharedResource Avalonia rendering exception on finalizer thread.");
    }
    else
    {
        RuntimeLog.Fail("FATAL UNOBSERVED TASK", e.Exception ?? new Exception("Unknown unobserved task exception"));
    }
    e.SetObserved();
};
RuntimeLog.Info("PROCESS START", $"pid={Environment.ProcessId}; exe={System.IO.Path.GetFileName(Environment.ProcessPath ?? "FreeVideoStudio.exe")}; args_count={args.Length}");
RuntimeLog.Debug("PROCESS START", $"exe={Environment.ProcessPath}; args={string.Join(" ", args)}");

bool isSiblingProcess = args.Any(a =>
    a.Equals("--merger", StringComparison.OrdinalIgnoreCase) ||
    a.Equals("--crop-tool", StringComparison.OrdinalIgnoreCase) ||
    a.Equals("--install-worker", StringComparison.OrdinalIgnoreCase) ||
    a.Equals("--cleanup-worker", StringComparison.OrdinalIgnoreCase));
if (!isSiblingProcess)
{
    CrashLogDigest.RunAsync().Forget();
    if (!args.Contains("--upgrade-health"))
        _ = Task.Run(FreeVideoStudio.Core.Infrastructure.LegacyResidueSweep.RunForCurrentUser);
    _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(45));
            var report = FreeVideoStudio.Core.Infrastructure.TempHousekeeper.RunAtStartup(FreeVideoStudio.Core.Infrastructure.ApplicationPaths.CreateDefault());
            if (!report.Skipped) RuntimeLog.Info("TEMP CLEANUP", $"Startup cleanup removed {report.Files} files and {report.Folders} folders ({report.Bytes / 1048576.0:F1} MB).");
        }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); }
    });
}

string baseDir = System.IO.Path.GetDirectoryName(System.Environment.ProcessPath) ?? AppContext.BaseDirectory;
NativeHelpers.SetDllDirectory(Path.Combine(baseDir, "frontend"));

int exitCode = await RunAsync(args);
if (!isSiblingProcess)
{
    try
    {
        var report = FreeVideoStudio.Core.Infrastructure.TempHousekeeper.RunAtShutdown(FreeVideoStudio.Core.Infrastructure.ApplicationPaths.CreateDefault());
        if (report.Files > 0) RuntimeLog.Info("TEMP CLEANUP", $"Exit cleanup removed {report.Files} files ({report.Bytes / 1048576.0:F1} MB).");
    }
    catch (Exception ex) { RuntimeLog.Swallowed(ex); }
}
SingleInstanceGuard.Release();
RuntimeLog.Info("PROCESS EXIT", $"exitCode={exitCode}");
return exitCode;

static async Task<int> RunAsync(string[] args)
{
    string command = args.FirstOrDefault() ?? "run-ui";

    if (OpenWithLaunch.IsVideoFilePath(command))
    {
        OpenWithLaunch.PendingVideoPath = System.IO.Path.GetFullPath(command);
        RuntimeLog.Info("OPEN WITH", $"Launched with video file argument: {System.IO.Path.GetFileName(OpenWithLaunch.PendingVideoPath)}");
        RuntimeLog.Debug("OPEN WITH", $"Full launched video path: {OpenWithLaunch.PendingVideoPath}");

        if (!SingleInstanceGuard.TryAcquire(args))
        {
            RuntimeLog.Info("OPEN WITH", "Video path handed to the already-running instance; this process is exiting.");
            return 0;
        }

        return await RunUiAsync(args);
    }

    if (command == "run-ui" && SingleInstanceGuard.AppliesTo(args) && !SingleInstanceGuard.TryAcquire(args))
    {
        RuntimeLog.Info("SingleInstance", "Focused the running instance; this process is exiting.");
        return 0;
    }

    try
    {
        RuntimeLog.Info("COMMAND START", command);
        return command switch
        {
            "run-ui" => await RunUiAsync(args),
            "bootstrap" => await BootstrapAsync(showDialog: true),
            "paths" => PrintPaths(),
            "read-state" => await ReadStateAsync(),
            "write-state" => await WriteStateAsync(args.Skip(1).ToArray()),
            "clear-state" => await ClearStateAsync(),
            "read-crops" => await ReadCropsAsync(),
            "write-crops-defaults" => await WriteCropsDefaultsAsync(),
            "phase1-gate" => await Phase1Gate.RunAsync(),
            "phase1-worker" => await Phase1Gate.RunWorkerAsync(args.Skip(1).ToArray()),
            "phase2-crash" => await Phase2Gate.SimulateCrashAsync(),
            "phase2-check" => await Phase2Gate.CheckRecoveryAsync(),
            "phase3-gate" => await Phase3Gate.RunAsync(),
            "phase4-gate" => await Phase4Gate.RunAsync(),
            "--install" => await RunUiAsync(args),
            "--install-worker" => await RunUiAsync(args),
            "--uninstall" => await RunUiAsync(args),
            "--cleanup-worker" => await RunUiAsync(args),
            "--crop-tool" => await RunUiAsync(args),
            "--merger" => await RunUiAsync(args),
            _ => PrintUsage(command)
        };
    }
    catch (Exception ex)
    {
        RuntimeLog.Fail("UNHANDLED EXCEPTION", ex);
        if (args.Length == 0)
        {
            NativeDialog.ShowError(
                "Free Video Studio failed during startup." + Environment.NewLine +
                $"Log: {RuntimeLog.LogPath}" + Environment.NewLine + Environment.NewLine +
                ex.Message);
        }

        Console.Error.WriteLine($"{ex.GetType().Name}: {ex.Message}");
        return 1;
    }
}

static async Task<int> BootstrapAsync(bool showDialog)
{
    RuntimeLog.Info("BOOTSTRAP", "Resolving application paths.");
    ApplicationPaths paths = ApplicationPaths.CreateDefault();
    RuntimeLog.Success("PATHS RESOLVED", "ProgramData, temp, and log paths resolved.");
    RuntimeLog.Debug("PATHS RESOLVED", $"programData={paths.ProgramDataRoot}; tempLog={RuntimeLog.LogPath}");

    RuntimeLog.Info("BOOTSTRAP", "Ensuring writable ProgramData directories.");
    paths.EnsureWritableDirectories();
    RuntimeLog.Success("PROGRAMDATA READY", "Writable ProgramData directories are ready.");
    RuntimeLog.Debug("PROGRAMDATA READY", $"logs={paths.LogsDirectory}; temp={paths.TempDirectory}");

    RuntimeLog.Info("BOOTSTRAP", "Loading session_state.json through named mutex.");
    JsonObject state = await new StateTransferStore(paths).LoadAsync();
    SessionStateWriter.For(paths).Prime(state);
    RuntimeLog.Success("SESSION STATE READY", $"properties={state.Count}");
    RuntimeLog.Debug("SESSION STATE READY", $"path={paths.SessionStateFile}; properties={state.Count}");

    RuntimeLog.Info("BOOTSTRAP", "Loading crops_coordinations.conf through named mutex.");
    JsonObject crops = await new CropConfigStore(paths).LoadAsync();
    RuntimeLog.Success("CROP CONFIG READY", $"schema={crops["schema_version"]}");
    RuntimeLog.Debug("CROP CONFIG READY", $"path={paths.CropCoordinatesFile}; schema={crops["schema_version"]}");

    RuntimeLog.Info("BOOTSTRAP", "Checking Phase 1 executable health.");
    RuntimeLog.Success("BOOTSTRAP COMPLETE", "Core IPC/config layer is available. Avalonia UI is ready.");

    if (showDialog)
    {
        NativeDialog.ShowInfo(
            "Free Video Studio core bootstrap completed." + Environment.NewLine +
            $"Log: {RuntimeLog.LogPath}");
    }

    return 0;
}

static int PrintPaths()
{
    RuntimeLog.Info("PATHS", "Printing resolved paths.");
    ApplicationPaths paths = ApplicationPaths.CreateDefault();
    paths.EnsureWritableDirectories();

    Console.WriteLine($"programDataRoot={paths.ProgramDataRoot}");
    Console.WriteLine($"sessionState={paths.SessionStateFile}");
    Console.WriteLine($"cropCoordinates={paths.CropCoordinatesFile}");
    Console.WriteLine($"logs={paths.LogsDirectory}");
    Console.WriteLine($"temp={paths.TempDirectory}");
    Console.WriteLine($"installerReport={paths.InstallerReportFile}");
    RuntimeLog.Success("PATHS", "Resolved paths printed successfully.");
    return 0;
}

static async Task<int> ReadStateAsync()
{
    RuntimeLog.Info("READ STATE", "Loading session state.");
    JsonObject state = await new StateTransferStore().LoadAsync();
    Console.WriteLine(state.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    RuntimeLog.Success("READ STATE", $"properties={state.Count}");
    return 0;
}

static async Task<int> WriteStateAsync(string[] args)
{
    string source = args.FirstOrDefault() ?? "manual";
    RuntimeLog.Info("WRITE STATE", $"source={System.IO.Path.GetFileName(source)}");
    RuntimeLog.Debug("WRITE STATE", $"source={source}");
    JsonObject payload = new()
    {
        ["source"] = source,
        ["pid"] = Environment.ProcessId,
        ["written_utc"] = DateTimeOffset.UtcNow.ToString("O")
    };

    await new StateTransferStore().SaveAsync(payload);
    Console.WriteLine("state written");
    RuntimeLog.Success("WRITE STATE", "session_state.json written successfully.");
    return 0;
}

static async Task<int> ClearStateAsync()
{
    RuntimeLog.Info("CLEAR STATE", "Deleting session state.");
    await new StateTransferStore().ClearAsync();
    Console.WriteLine("state cleared");
    RuntimeLog.Success("CLEAR STATE", "session_state.json cleared successfully.");
    return 0;
}

static async Task<int> ReadCropsAsync()
{
    RuntimeLog.Info("READ CROPS", "Loading crop config.");
    JsonObject config = await new CropConfigStore().LoadAsync();
    Console.WriteLine(config.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    RuntimeLog.Success("READ CROPS", $"schema={config["schema_version"]}");
    return 0;
}

static async Task<int> WriteCropsDefaultsAsync()
{
    RuntimeLog.Info("WRITE CROPS", "Writing default crop config.");
    await new CropConfigStore().SaveAsync(CropConfigDefaults.Create());
    Console.WriteLine("crop defaults written");
    RuntimeLog.Success("WRITE CROPS", "crops_coordinations.conf defaults written successfully.");
    return 0;
}

static int PrintUsage(string command)
{
    RuntimeLog.Fail("UNKNOWN COMMAND", command);
    Console.Error.WriteLine($"Unknown command: {command}");
    Console.Error.WriteLine("Commands: bootstrap, paths, read-state, write-state, clear-state, read-crops, write-crops-defaults, phase1-gate, phase2-crash, phase2-check, run-ui");
    return 2;
}

static async Task<int> RunUiAsync(string[] args)
{
    bool isWorker = args.Any(a => a.Equals("--install-worker", StringComparison.OrdinalIgnoreCase) || 
                                  a.Equals("--cleanup-worker", StringComparison.OrdinalIgnoreCase));
    if (isWorker)
    {
        var workerPaths = ApplicationPaths.CreateDefault();
        PurgeStaleSetupUiFolders(workerPaths.TempDirectory, string.Empty);
    }

    RuntimeLog.Info("RUN UI", "Running bootstrapper before UI.");
    await BootstrapAsync(showDialog: false);

    var composed = FreeVideoStudio.App.Infrastructure.AppServices.Initialize(ApplicationPaths.CreateDefault());
    FreeVideoStudio.App.Services.AiCliBridge.WorkRoot = composed.Paths.TempDirectory;
    FreeVideoStudio.App.Services.AiConnections.AccountsRoot = composed.Paths.AiAccountsDirectory;
    FreeVideoStudio.App.Services.AiJobSteps.Root = composed.Paths.AiJobStepsDirectory;
    FreeVideoStudio.App.Services.AiLimitLedger.FilePath = composed.Paths.AiLimitsFile;
    FreeVideoStudio.App.Services.AiLimitLedger.Reset();
    FreeVideoStudio.App.Services.AiFallback.WatchLimits = true;
    FreeVideoStudio.App.Services.AiReadiness.Enabled = true;

    if (OperatingSystem.IsWindows() && !DevelopmentEnvironment.IsActive)
        ShellFileAssociation.EnsureRegistered();

    RuntimeLog.Info("RUN UI", "Starting Avalonia App.");
    RuntimeLog.Info("BUILDTAG", "FVS-SWPREVIEW-BUILDCHECK-2026A :: CPU software-preview + frame-gate build ACTIVE");

    var builder = Avalonia.AppBuilder.Configure<FreeVideoStudio.App.AvaloniaApp>()
        .UsePlatformDetect()
        .WithInterFont();

    builder = builder.LogToTrace(Avalonia.Logging.LogEventLevel.Warning);
    if (RuntimeLog.IsDevMode)
    {
        RuntimeLog.Info("RUN UI",
            "Dev mode: Avalonia logging at Warning (TRACEFLOOD_01 - Verbose calls OutputDebugString per property and freezes the UI thread).");
    }

    int exitCode = StaUiThread.Run(() =>
    {
        RuntimeLog.Info("RUN UI", $"UI thread apartment: {Thread.CurrentThread.GetApartmentState()} ({StaUiThread.Tag}).");
        return builder.StartWithClassicDesktopLifetime(args);
    });

    if (!await SessionStateWriter.FlushAllAsync(TimeSpan.FromSeconds(3)))
        RuntimeLog.Fail("SessionState", "Final session-state flush was not acknowledged; the last window/preference changes may not have been saved.");
    try { NamedPipeStateServer.ActiveInstance?.FlushToDiskSafe(); }
    catch (Exception ex) { RuntimeLog.Swallowed(ex); }

    return exitCode;
}

static void PurgeStaleSetupUiFolders(string tempRoot, string keepFolder)
{
    const string prefix = "FreeVideoStudio_SetupUI_";
    try
    {
        if (!Directory.Exists(tempRoot)) return;

        string currentName = System.Diagnostics.Process.GetCurrentProcess().ProcessName;

        foreach (string folder in Directory.GetDirectories(tempRoot, prefix + "*"))
        {
            try
            {
                if (keepFolder.Length > 0 &&
                    string.Equals(Path.GetFullPath(folder), Path.GetFullPath(keepFolder), StringComparison.OrdinalIgnoreCase))
                    continue;

                string suffix = Path.GetFileName(folder)[prefix.Length..];
                if (int.TryParse(suffix, out int ownerPid) && IsLiveWorker(ownerPid, currentName))
                {
                    RuntimeLog.Info("TEMP CLEANUP", $"Left {Path.GetFileName(folder)} alone — its installer is still running.");
                    continue;
                }

                Directory.Delete(folder, recursive: true);
                RuntimeLog.Info("TEMP CLEANUP", $"Removed leftover installer folder {Path.GetFileName(folder)}.");
            }
            catch (Exception ex)
            {
                RuntimeLog.WarnThrottled("TEMP CLEANUP", $"Could not remove {folder}: {ex.Message}");
            }
        }
    }
    catch (Exception ex)
    {
        RuntimeLog.Debug("TEMP CLEANUP", $"Sweep skipped: {ex.Message}");
    }

    static bool IsLiveWorker(int pid, string currentName)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return string.Equals(p.ProcessName, currentName, StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Exception swallowed)
        {
            global::FreeVideoStudio.App.RuntimeLog.Swallowed(swallowed);
            return false;
        }
    }
}

internal static class NativeHelpers
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    public static extern bool SetDllDirectory(string lpPathName);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetDefaultDllDirectories(uint directoryFlags);

    private const uint LoadLibrarySearchSystem32 = 0x00000800;

    public static void RestrictDllSearchToSystem32()
    {
        if (!OperatingSystem.IsWindows()) return;
        if (!SetDefaultDllDirectories(LoadLibrarySearchSystem32))
            FreeVideoStudio.App.RuntimeLog.Info("Upgrade", "SetDefaultDllDirectories failed: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
    }
}

public partial class Program
{
    [System.Runtime.InteropServices.UnmanagedCallersOnly(EntryPoint = "NvOptimusEnablement")]
    public static uint NvOptimusEnablement() => 1;

    [System.Runtime.InteropServices.UnmanagedCallersOnly(EntryPoint = "AmdPowerXpressRequestHighPerformance")]
    public static int AmdPowerXpressRequestHighPerformance() => 1;
}
