using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

internal static class DevFactoryReset
{
    internal const string Tag = "DEVRESET_01";
    internal const string DevFolderName = "FreeVideoStudio_DEV";

    internal static bool IsAvailable =>
        DevelopmentEnvironment.ShareUserMedia &&
        File.Exists(Path.Combine(AppContext.BaseDirectory, DevelopmentEnvironment.MarkerFileName)) &&
        TryTargets(out _, out _);

    internal static IReadOnlyList<string> TargetsFor(string devDataRoot, string systemTempRoot)
    {
        string devHome = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(devDataRoot))) ?? "";
        string temp = Path.GetFullPath(systemTempRoot);
        return new[]
        {
            devHome,
            Path.Combine(temp, DevFolderName),
            Path.Combine(temp, "Local", DevFolderName),
        }.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string? Refusal(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!string.Equals(Path.GetFileName(full), DevFolderName, StringComparison.OrdinalIgnoreCase))
            return $"{full} is not a development folder.";
        if (Path.GetPathRoot(full) is { } root && string.Equals(Path.TrimEndingDirectorySeparator(root), full, StringComparison.OrdinalIgnoreCase))
            return $"{full} is a drive root.";
        for (string? cursor = full; cursor != null; cursor = Path.GetDirectoryName(cursor))
            if ((File.Exists(cursor) || Directory.Exists(cursor)) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                return $"{cursor} is a link.";
        return null;
    }

    internal static bool TryTargets(out IReadOnlyList<string> targets, out string? problem)
    {
        targets = Array.Empty<string>();
        problem = null;
        if (DevelopmentEnvironment.DataRoot is not { } data) { problem = "Not a development run."; return false; }
        var list = TargetsFor(data, DevelopmentEnvironment.SystemTempRoot);
        problem = list.Select(Refusal).FirstOrDefault(r => r != null);
        if (problem != null) return false;
        targets = list;
        return true;
    }

    internal const string WorkerArgument = "dev-factory-reset";

    internal static int RunWorker(string[] args)
    {
        if (!DevelopmentEnvironment.IsActive || !DevelopmentEnvironment.ShareUserMedia) return 2;
        int at = Array.IndexOf(args, "--wait-pid");
        if (at < 0 || at + 1 >= args.Length || !int.TryParse(args[at + 1], out int pid)) return 2;
        if (!TryTargets(out var targets, out _)) return 2;
        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FreeVideoStudio.exe");
        return Execute(pid, targets, exe, "run-ui", AppContext.BaseDirectory);
    }

    internal static int Execute(int waitPid, IReadOnlyList<string> targets, string relaunchExe, string relaunchArgs, string workingDirectory, int waitMs = 60000)
    {
        if (targets.Any(t => Refusal(t) != null)) return 2;
        if (!WaitForExit(waitPid, waitMs)) return 1;
        Thread.Sleep(800);
        foreach (string target in targets)
            for (int attempt = 0; attempt < 20 && Directory.Exists(target); attempt++)
            {
                try { Directory.Delete(target, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    CoreLogger.Swallowed(ex);
                    Thread.Sleep(500);
                }
            }
        using var _ = Process.Start(new ProcessStartInfo(relaunchExe, relaunchArgs) { UseShellExecute = false, WorkingDirectory = workingDirectory });
        return targets.Any(Directory.Exists) ? 3 : 0;
    }

    private static bool WaitForExit(int pid, int waitMs)
    {
        Process app;
        try { app = Process.GetProcessById(pid); }
        catch (ArgumentException ex)
        {
            CoreLogger.Swallowed(ex);
            return true;
        }
        using (app) return app.WaitForExit(waitMs);
    }

    internal static bool Launch(out string? problem)
    {
        if (!TryTargets(out var targets, out problem)) return false;
        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FreeVideoStudio.exe");
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        start.Environment["TEMP"] = DevelopmentEnvironment.SystemTempRoot;
        start.Environment["TMP"] = DevelopmentEnvironment.SystemTempRoot;
        foreach (string arg in new[] { WorkerArgument, "--wait-pid", Environment.ProcessId.ToString() }) start.ArgumentList.Add(arg);
        try
        {
            using var _ = Process.Start(start);
            RuntimeLog.Info("UI", $"{Tag}: wiping the dev data folders after exit and restarting: {string.Join(" | ", targets)}");
            return true;
        }
        catch (Exception ex)
        {
            problem = ex.Message;
            RuntimeLog.Swallowed(ex);
            return false;
        }
    }
}
