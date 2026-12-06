using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Ipc;
using FreeVideoStudio.Core.Project;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class QaPersistenceChaosTests
{
    internal const string ArtifactsVariable = "FVS_QA_ARTIFACTS";

    private static string Work(string name)
    {
        string? qa = Environment.GetEnvironmentVariable(ArtifactsVariable);
        string root = string.IsNullOrWhiteSpace(qa)
            ? Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "QaPersistenceChaos")
            : qa;
        string dir = Path.Combine(root, name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static ProjectDocument Doc(string title) => new()
    {
        Source = new SourceClip { FilePath = @"C:\clips\game.mp4", DurationMs = 10_000, Width = 1920, Height = 1080, Fps = 60 },
        Title = title,
    };

    private const int BriefLockMs = 500;

    private const int LongLockMs = 3000;
    [Fact]
    public void WrongFormatLiveFile_RecoverySaveKeepsTheLastReadableBackup()
    {
        string path = Path.Combine(Work("wrong-format"), "montage.fvsproj");
        Assert.True(ProjectStore.Save(Doc("first"), path).Success);
        Assert.True(ProjectStore.Save(Doc("second"), path).Success);
        File.WriteAllText(path, """{"format":"other"}""");
        var recovered = Assert.IsType<ProjectDocument>(ProjectStore.Load(path, out _, out bool fromBackup));
        Assert.True(fromBackup);
        Assert.Equal("first", recovered.Title);
        Assert.True(ProjectStore.Save(recovered with { Title = "recovered edit" }, path).Success);
        var backup = ProjectStore.Load(path + ProjectStore.BackupSuffix, out string? error, out _);
        Assert.True(backup?.Title == "first", "The recovery save destroyed the last readable backup: " + error);
    }
    [Fact]
    public async Task ReadLockedRecentList_OpeningAnotherProjectKeepsEarlierEntries()
    {
        string dir = Work("recent-lock");
        string list = Path.Combine(dir, "recent_projects.json");
        string previous = Path.Combine(dir, "previous.fvsproj");
        var recent = new RecentProjects(list);
        recent.Touch(previous, "Previous");
        Assert.Equal(previous, Assert.Single(recent.Read()).Path);
        await WhileLockedAsync(list, BriefLockMs, () =>
        {
            recent.Touch(Path.Combine(dir, "next.fvsproj"), "Next");
            return Task.FromResult<JsonObject?>(null);
        });
        Assert.Contains(recent.Read(), entry => entry.Path == previous);
    }

    private static async Task<JsonObject?> WhileLockedAsync(string file, int holdMs, Func<Task<JsonObject?>> action)
    {
        string directory = Path.GetDirectoryName(file)!;
        string replacement = Path.GetFileName(file) + ".*.tmp";
        var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            Task<JsonObject?> work = Task.Run(action);
            var clock = Stopwatch.StartNew();
            while (!work.IsCompleted && clock.ElapsedMilliseconds < holdMs && Directory.GetFiles(directory, replacement).Length == 0)
                await Task.Delay(2);
            hold.Dispose();
            try { return await work; }
            catch (IOException) { return null; }
        }
        finally
        {
            hold.Dispose();
        }
    }

    [Fact]
    public void DamagedLiveProject_NextSaveKeepsTheGoodBackup()
    {
        string path = Path.Combine(Work("damaged-backup"), "montage.fvsproj");
        Assert.True(ProjectStore.Save(Doc("v1"), path).Success);
        Assert.True(ProjectStore.Save(Doc("v2"), path).Success);
        File.WriteAllBytes(path, new byte[4096]);
        ProjectDocument? opened = ProjectStore.Load(path, out _, out bool fromBackup);
        Assert.True(fromBackup);
        Assert.Equal("v1", opened!.Title);
        Assert.True(ProjectStore.Save(opened with { Title = "v3" }, path).Success);
        ProjectDocument? backup = ProjectStore.Load(path + ProjectStore.BackupSuffix, out string? backupError, out _);
        Assert.True(backup is { Title: "v1" },
            "06 PROJ-DISK: the backup must stay a readable copy of the last good version; after opening a damaged project and saving once, the .bak holds the damaged bytes (" + backupError + ").");
    }

    [Fact]
    public async Task BrieflyLockedCropLayout_IsNotReplacedByDefaults()
    {
        var paths = new ApplicationPaths(Work("locked-crop"));
        var store = new CropConfigStore(paths);
        JsonObject mine = CropConfigDefaults.Create();
        mine["qa_marker"] = "my-layout";
        await store.SaveAsync(mine);
        JsonObject? loaded = await WhileLockedAsync(paths.CropCoordinatesFile, BriefLockMs, async () => await store.LoadAsync());
        JsonObject? onDisk = AtomicJsonFile.ReadObject(paths.CropCoordinatesFile);
        Assert.True(onDisk?["qa_marker"]?.GetValue<string>() == "my-layout",
            "PROJLOCK_01 class: a file another program held open for a moment is not a damaged file; the user's crop layout on disk was replaced by the shipped defaults.");
        Assert.True(loaded?["qa_marker"]?.GetValue<string>() == "my-layout",
            "A lock shorter than AtomicJsonFile.DefaultAccessPatience must be waited out; the load did not return the user's layout.");
    }

    [Fact]
    public async Task LongLockedCropLayout_IsReportedAndLeftUnchanged()
    {
        var paths = new ApplicationPaths(Work("long-locked-crop"));
        var store = new CropConfigStore(paths);
        JsonObject mine = CropConfigDefaults.Create();
        mine["qa_marker"] = "my-layout";
        await store.SaveAsync(mine);
        JsonObject? loaded = await WhileLockedAsync(paths.CropCoordinatesFile, LongLockMs, async () => await store.LoadAsync());
        Assert.Null(loaded);
        Assert.Equal("my-layout", AtomicJsonFile.ReadObject(paths.CropCoordinatesFile)?["qa_marker"]?.GetValue<string>());
        Assert.Empty(Directory.GetFiles(paths.ProgramDataRoot, "crops_coordinations.conf.bak*"));
    }

    [Fact]
    public async Task BrieflyLockedRecoveryFile_SpeedEditorUpdateKeepsTheEditSnapshot()
    {
        var paths = new ApplicationPaths(Work("locked-recovery"));
        var recovery = new RecoveryManager(paths);
        recovery.SaveState(new JsonObject { ["qa_marker"] = "my-edit" });
        await WhileLockedAsync(paths.RecoveryStateFile, BriefLockMs, () =>
        {
            recovery.UpdateGranularSession(new JsonObject { ["open"] = true });
            return Task.FromResult<JsonObject?>(null);
        });
        JsonObject? onDisk = AtomicJsonFile.ReadObject(paths.RecoveryStateFile);
        Assert.True(onDisk?["qa_marker"]?.GetValue<string>() == "my-edit",
            "05 SYS-RECOVERY: the crash-recovery file lost the main editor snapshot; only the Speed Editor session was written back.");
        Assert.NotNull(onDisk?["granular_session"]);
    }

    [Fact]
    public async Task LongLockedRecoveryFile_SpeedEditorUpdateLeavesTheEditSnapshot()
    {
        var paths = new ApplicationPaths(Work("long-locked-recovery"));
        var recovery = new RecoveryManager(paths);
        recovery.SaveState(new JsonObject { ["qa_marker"] = "my-edit" });
        await WhileLockedAsync(paths.RecoveryStateFile, LongLockMs, () =>
        {
            recovery.UpdateGranularSession(new JsonObject { ["open"] = true });
            return Task.FromResult<JsonObject?>(null);
        });
        JsonObject? onDisk = AtomicJsonFile.ReadObject(paths.RecoveryStateFile);
        Assert.Equal("my-edit", onDisk?["qa_marker"]?.GetValue<string>());
    }

    [Fact]
    public void InterruptedSave_LeftoverTempFileNeverReplacesTheProject()
    {
        string path = Path.Combine(Work("interrupted-save"), "montage.fvsproj");
        Assert.True(ProjectStore.Save(Doc("v1"), path).Success);
        File.WriteAllText(path + "." + Guid.NewGuid().ToString("N") + ".tmp", "{ \"schema_version\": 9, \"title\": \"half");
        ProjectDocument? opened = ProjectStore.Load(path, out string? error, out bool fromBackup);
        Assert.True(opened is { Title: "v1" }, "A half-written temp file from a killed save must not affect opening: " + error);
        Assert.False(fromBackup);
        Assert.True(ProjectStore.Save(Doc("v2"), path).Success);
        Assert.Equal("v2", ProjectStore.Load(path, out _, out _)!.Title);
        Assert.Equal("v1", ProjectStore.Load(path + ProjectStore.BackupSuffix, out _, out _)!.Title);
    }

    [Fact]
    public void PowerCutZeroFilledProject_OpensFromBackupAndSaysSo()
    {
        string path = Path.Combine(Work("zero-filled"), "montage.fvsproj");
        Assert.True(ProjectStore.Save(Doc("v1"), path).Success);
        Assert.True(ProjectStore.Save(Doc("v2"), path).Success);
        File.WriteAllBytes(path, new byte[new FileInfo(path).Length]);
        ProjectDocument? opened = ProjectStore.Load(path, out string? error, out bool fromBackup);
        Assert.True(opened is { Title: "v1" }, "A zero-filled project (power cut) must open from its backup: " + error);
        Assert.True(fromBackup, "Opening the backup must be reported so the user is told.");
        Assert.Null(error);
    }

    [Fact]
    public async Task DamagedCropLayout_IsRestoredFromTheNewestBackup()
    {
        var paths = new ApplicationPaths(Work("damaged-crop"));
        var store = new CropConfigStore(paths);
        JsonObject first = CropConfigDefaults.Create();
        first["qa_marker"] = "older";
        await store.SaveAsync(first);
        JsonObject second = CropConfigDefaults.Create();
        second["qa_marker"] = "newer";
        await store.SaveAsync(second);
        File.WriteAllText(paths.CropCoordinatesFile, "{ \"schema_version\": 4, \"crops_1080p\": ");
        JsonObject loaded = await store.LoadAsync();
        Assert.Equal("older", loaded["qa_marker"]?.GetValue<string>());
        Assert.Equal("older", AtomicJsonFile.ReadObject(paths.CropCoordinatesFile)?["qa_marker"]?.GetValue<string>());
    }
}
