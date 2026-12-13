using System.Reflection;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using FreeVideoStudio.App.Abstractions;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Models;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Editing;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Project;
using FreeVideoStudio.Core.Undo;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class QaEditorStateTests : IDisposable
{
    private readonly string _root;
    private readonly IDisposable _programData;
    private readonly ApplicationPaths _paths;
    private readonly Picker _picker = new();
    private readonly ScriptedNotifier _notifier = new();
    private readonly Faults _faults = new();
    private readonly Clock _clock = new();

    public QaEditorStateTests()
    {
        string? qa = Environment.GetEnvironmentVariable("FVS_QA_ARTIFACTS");
        string baseDir = string.IsNullOrWhiteSpace(qa)
            ? Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "QaEditorState")
            : qa;
        _root = Path.Combine(baseDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _programData = LiveCaptureDriver.IsolateProgramData(_root);
        _paths = new ApplicationPaths(_root);
    }

    private MainWindow? _window;
    public void Dispose()
    {
        if (_window != null)
        {
            foreach (string field in new[] { "_overlayGestureTimer", "_recoveryWriteBehindTimer" })
                (typeof(MainWindow).GetField(field, InstanceFields)?.GetValue(_window) as Avalonia.Threading.DispatcherTimer)?.Stop();
            var peakProbe = typeof(MainWindow).GetField("_peakProbeCts", InstanceFields)?.GetValue(_window) as CancellationTokenSource;
            try { peakProbe?.Cancel(); } catch (ObjectDisposedException) { }
            WholeVideoFilmstrip.Clear();
            AppServices.ResetForTests();
        }
        _programData.Dispose();
    }

    [AvaloniaFact]
    public void UndoingMarkStart_PutsTheStartBackAtTheBeginning()
    {
        var (session, vm) = NewSession(NewFile("clip.mp4"));
        SetMarks(vm, 0, 20_000);
        session.PushEdit("reset trim");
        vm.Timeline.TrimStartMs = 5_000;
        session.PushEdit("mark start");
        session.Undo();
        ProjectDocument now = session.Capture();
        Assert.True(now.SourceCutStartMs < 0.001,
            $"Ctrl+Z after MARK START must put the start back at 0:00; the editor, the next save and the export still start at {now.SourceCutStartMs / 1000:0.###} s.");
    }

    [AvaloniaFact]
    public async Task OpeningAProjectWithoutMarks_DropsThePreviousVideosMarks()
    {
        string project = Path.Combine(_root, "a.fvsproj");
        var saved = new ProjectDocument
        {
            Source = SourceClip.Probe(NewFile("a.mp4"), 20_000, 1920, 1080, 60),
            Title = "a",
            Cuts = new[] { new OutputTimeline.Cut(2.0, 3.0) },
        };
        Assert.True(ProjectStore.Save(saved, project).Success);
        var (session, vm) = NewSession(NewFile("b.mp4"));
        SetMarks(vm, 4_000, 12_000);
        session.PushEdit("mark start");
        _picker.Opens.Enqueue(project);
        Assert.True(await session.OpenAsync());
        ProjectDocument now = session.Capture();
        double expected = saved.BuildTimeline().TotalOutputSeconds;
        double actual = now.BuildTimeline().TotalOutputSeconds;
        Assert.True(now.SourceCutStartMs < 0.001 && Math.Abs(expected - actual) < 0.01,
            $"a.fvsproj has no marks and exports {expected:0.##} s, but after opening it the editor starts at {now.SourceCutStartMs / 1000:0.##} s and exports {actual:0.##} s: the marks of b.mp4 were carried into a.fvsproj.");
    }

    [Fact]
    public void OpenRecentMenu_DoesNotTouchTheDiskOnTheUiThread()
    {
        string source = File.ReadAllText(Path.Combine(TestArtifactDirectory.FindRepository(), "src", "FreeVideoStudio.App", "MainWindow.Project.cs"));
        Assert.Contains("void OnMenuOpenRecentOpened(", source, StringComparison.Ordinal);
        string[] calls = source.Split('\n').Where(line => Regex.IsMatch(line, @"\bRecentProjectList\b")).ToArray();
        Assert.NotEmpty(calls);
        Assert.All(calls, line => Assert.True(line.Contains("Task.Run(", StringComparison.Ordinal),
            "06 PROJ-DISK THREADING: RecentProjects does synchronous disk I/O (the list file plus File.Exists for every entry) and must not run on the Avalonia dispatcher; an entry on an unplugged drive or an offline network share freezes the window while the menu opens. Offending line: " + line.Trim()));
    }

    [AvaloniaFact]
    public async Task OpenRecentMenu_ListsSavedProjectsAndGreysMissingOnes()
    {
        string kept = NewFile("kept.fvsproj");
        var recent = new RecentProjects(_paths);
        recent.Touch(Path.Combine(_root, "gone.fvsproj"), "gone");
        recent.Touch(kept, "kept");
        AppServices.InitializeForTests(_paths, _clock, new NoActiveWindow(), _notifier, _faults, FileProjectStore.Instance, _picker);
        try
        {
            VideoRenderMode.Initialize();
            var window = new MainWindow(_ => { });
            var menu = new Avalonia.Controls.MenuItem();
            typeof(MainWindow).GetMethod("OnMenuOpenRecentOpened", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(window, new object?[] { menu, new Avalonia.Interactivity.RoutedEventArgs { Source = menu } });
            for (int i = 0; i < 300 && !menu.Items.OfType<Avalonia.Controls.MenuItem>().Any(m => Equals(m.Header, "kept")); i++)
            {
                await Task.Delay(10);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            var items = menu.Items.OfType<Avalonia.Controls.MenuItem>().ToList();
            Assert.Equal(2, items.Count);
            Assert.True(items.Single(m => Equals(m.Header, "kept")).IsEnabled);
            Assert.False(items.Single(m => Equals(m.Header, "gone")).IsEnabled, "06 PROJ-RECENT: a missing project is greyed, not dropped and not openable.");
        }
        finally
        {
            AppServices.ResetForTests();
        }
    }

    [AvaloniaFact]
    public async Task SavedMarksAndCuts_SurviveSaveAndReopen()
    {
        string project = Path.Combine(_root, "marks.fvsproj");
        var (session, vm) = NewSession(NewFile("clip.mp4"));
        SetMarks(vm, 3_000, 9_000);
        vm.Timeline.Cuts.Add(new CutRange(5_000, 6_000));
        session.PushEdit("mark");
        double exported = session.Capture().BuildTimeline().TotalOutputSeconds;
        _picker.NextSave = project;
        Assert.True(await session.SaveAsAsync());
        var (reopened, _) = NewSession(null);
        _picker.Opens.Enqueue(project);
        Assert.True(await reopened.OpenAsync());
        ProjectDocument doc = reopened.Capture();
        Assert.Equal(3_000, doc.SourceCutStartMs, 3);
        Assert.Equal(6_000, doc.TrimmedDurationMs, 3);
        Assert.Single(doc.Cuts);
        Assert.Equal(exported, doc.BuildTimeline().TotalOutputSeconds, 3);
    }

    [AvaloniaFact]
    public void UndoThenRedoOfMarkEnd_RestoresBothEnds()
    {
        var (session, vm) = NewSession(NewFile("clip.mp4"));
        SetMarks(vm, 0, 20_000);
        session.PushEdit("reset trim");
        vm.Timeline.TrimEndMs = 8_000;
        session.PushEdit("mark end");
        session.Undo();
        Assert.Equal(20_000, session.Capture().TrimmedDurationMs, 3);
        session.Redo();
        Assert.Equal(8_000, session.Capture().TrimmedDurationMs, 3);
    }

    [AvaloniaFact]
    public async Task ClosingAfterRemovingLastSavedEdit_HonorsSaveChoice()
    {
        var recovery = new ProjectRecoveryService(_paths);
        var (session, vm) = NewSession(NewFile("only-title.mp4"), editor => recovery.HasUnsavedWork(editor, editor.Timeline, editor.Export));
        vm.ApplyDefaults();
        Assert.False(recovery.HasUnsavedWork(vm, vm.Timeline, vm.Export));
        vm.OverlayText = "Remove me";
        session.PushEdit("add title");
        string project = Path.Combine(_root, "title.fvsproj");
        _picker.NextSave = project;
        Assert.True(await session.SaveAsAsync());
        vm.OverlayText = string.Empty;
        session.PushEdit("remove title");
        _notifier.Choice = ConfirmDialogWindow.SaveChangesChoice.Save;
        Assert.True(await session.ConfirmDiscardAsync("Close"));
        Assert.Equal(string.Empty, ProjectStore.Load(project, out _, out _)?.OverlayText);
    }
    [AvaloniaFact]
    public async Task SaveAndReopen_RestoresTheChosenThumbnail()
    {
        var (session, vm) = NewSession(NewFile("source.mp4"));
        vm.Timeline.ThumbnailPosMs = 6500;
        vm.Timeline.IsThumbnailSet = true;
        session.PushEdit("set thumbnail");
        string project = Path.Combine(_root, "thumbnail.fvsproj");
        _picker.NextSave = project;
        Assert.True(await session.SaveAsAsync());
        var (reopened, editor) = NewSession(null);
        Assert.True(await reopened.OpenAsync(project));
        Assert.Equal((true, 6500d), (editor.Timeline.IsThumbnailSet, editor.Timeline.ThumbnailPosMs));
    }
    [AvaloniaFact]
    public async Task SaveAndReopen_RestoresTheFadeChoice()
    {
        var (session, vm) = NewSession(NewFile("source.mp4"));
        vm.IsEnableFade = false;
        session.PushEdit("turn fades off");
        string project = Path.Combine(_root, "fade.fvsproj");
        _picker.NextSave = project;
        Assert.True(await session.SaveAsAsync());
        var (reopened, editor) = NewSession(null);
        editor.IsEnableFade = true;
        Assert.True(await reopened.OpenAsync(project));
        Assert.False(editor.IsEnableFade, "The saved project had fades turned off.");
    }
    private async Task<string> SaveOverlayEdit()
    {
        var (session, vm) = NewSession(NewFile("clip.mp4"));
        vm.OverlayText = "First cut";
        session.PushEdit("add title");
        string project = Path.Combine(_root, "montage.fvsproj");
        _picker.NextSave = project;
        Assert.True(await session.SaveAsAsync());
        return project;
    }
    [AvaloniaFact]
    public async Task EditDuringRelink_OpeningStopsAndKeepsTheNewEdit()
    {
        var (session, vm) = NewSession(NewFile("current.mp4"));
        string project = Path.Combine(_root, "incoming.fvsproj");
        string moved = NewFile("relocated.mp4");
        var incoming = new ProjectDocument
        {
            Source = new SourceClip { FilePath = Path.Combine(_root, "missing.mp4"), DurationMs = 20000 },
            OverlayText = "incoming title",
        };
        Assert.True(ProjectStore.Save(incoming, project).Success);
        var pickerShown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var selection = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _picker.DeferredOpen = () => { pickerShown.SetResult(true); return selection.Task; };
        Task<bool> opening = session.OpenAsync(project);
        await pickerShown.Task.WaitAsync(TimeSpan.FromSeconds(10));
        vm.OverlayText = "edit completed during relink";
        session.PushEdit("change title");
        selection.SetResult(moved);
        bool opened = await opening;
        Assert.Equal("edit completed during relink", vm.OverlayText);
        Assert.False(opened);
        Assert.True(session.IsDirty);
    }
    [AvaloniaFact]
    public async Task ReplacedProject_RejectsTheOtherVersionsUndo()
    {
        string project = await SaveOverlayEdit();
        ProjectDocument saved = Assert.IsType<ProjectDocument>(ProjectStore.Load(project, out _, out _));
        Assert.True(ProjectStore.Save(saved with { OverlayText = "Replacement" }, project).Success);
        var (reopened, vm) = NewSession(null);
        Assert.True(await reopened.OpenAsync(project));
        Assert.Equal("Replacement", vm.OverlayText);
        reopened.Undo();
        Assert.Equal("Replacement", vm.OverlayText);
    }
    [AvaloniaFact]
    public async Task UnchangedProject_RestoresItsOwnUndoAndRedo()
    {
        string project = await SaveOverlayEdit();
        var (reopened, vm) = NewSession(null);
        Assert.True(await reopened.OpenAsync(project));
        Assert.Equal("add title", reopened.NextUndoLabel);
        reopened.Undo();
        Assert.True(string.IsNullOrEmpty(vm.OverlayText));
        reopened.Redo();
        Assert.Equal("First cut", vm.OverlayText);
    }
    [AvaloniaFact]
    public async Task OpenPlaylistWithoutLegacyPath_SavePreservesTheSongParts()
    {
        string video = NewFile("clip.mp4");
        string song = NewFile("song.wav");
        ProjectMusicSong[] songs = [new(song, 30, 2, 7, true), new(song, 30, 11, 17, true)];
        var doc = new ProjectDocument
        {
            Source = SourceClip.Probe(video, 20000, 1920, 1080, 60),
            Audio = new ProjectAudio { MusicSongs = songs, MusicTimelineEndSec = 11 },
        };
        string project = Path.Combine(_root, "playlist.fvsproj");
        Assert.True(ProjectStore.Save(doc, project).Success);
        var (session, _) = NewSession(null);
        Assert.True(await session.OpenAsync(project));
        Assert.True(await session.SaveAsync());
        ProjectDocument saved = Assert.IsType<ProjectDocument>(ProjectStore.Load(project, out _, out _));
        Assert.Equal(songs, saved.Audio.MusicSongs.ToArray());
    }
    [AvaloniaFact]
    public async Task OpenEditSave_PreservesUnknownRootFields()
    {
        var extra = new JsonObject { ["extension"] = new JsonObject { ["markers"] = new JsonArray(2, 7, 9) } };
        string project = Path.Combine(_root, "extension.fvsproj");
        var doc = new ProjectDocument { Source = SourceClip.Probe(NewFile("clip.mp4"), 20000, 1920, 1080, 60), UnknownFields = extra };
        Assert.True(ProjectStore.Save(doc, project).Success);
        Assert.True(JsonNode.DeepEquals(extra, ProjectStore.Load(project, out _, out _)?.UnknownFields));
        var (session, vm) = NewSession(null);
        Assert.True(await session.OpenAsync(project));
        vm.OverlayText = "edited";
        session.PushEdit("edit title");
        Assert.True(await session.SaveAsync());
        ProjectDocument saved = Assert.IsType<ProjectDocument>(ProjectStore.Load(project, out _, out _));
        Assert.Equal("edited", saved.OverlayText);
        Assert.True(JsonNode.DeepEquals(extra, saved.UnknownFields), "The editor's save removed the extension and its markers.");
    }
    [AvaloniaFact]
    public async Task CloseWhenWorkCheckFails_KeepsTheEditedSessionOpen()
    {
        bool unavailable = false;
        var (session, vm) = NewSession(NewFile("clip.mp4"), _ => unavailable ? throw new IOException("Injected work check failure") : true);
        vm.OverlayText = "Unsaved";
        session.PushEdit("edit title");
        Assert.True(session.IsDirty);
        _notifier.Choice = ConfirmDialogWindow.SaveChangesChoice.BackToEditing;
        unavailable = true;
        Assert.False(await session.ConfirmDiscardAsync("Close"), "Close proceeded after the work check failed.");
    }
    [AvaloniaFact]
    public void UndoFirstStartMark_ClearsTheMarkedState()
    {
        var (session, vm) = NewSession(NewFile("clip.mp4"));
        Assert.False(vm.Timeline.IsTrimStartSet);
        vm.Timeline.TrimStartMs = 4000;
        vm.Timeline.IsTrimStartSet = true;
        session.PushEdit("mark start");
        session.Undo();
        Assert.Equal(0, vm.Timeline.TrimStartMs);
        Assert.False(vm.Timeline.IsTrimStartSet, "Undo left the clip marked even though the original clip had no mark.");
    }
    private const BindingFlags InstanceFields = BindingFlags.NonPublic | BindingFlags.Instance;
    private static object? Invoke(object instance, string method, params object?[] args)
        => instance.GetType().GetMethod(method, InstanceFields)!.Invoke(instance, args);
    private (MainWindow Window, ProjectSession Session, MainViewModel Vm) Editor()
    {
        AppServices.InitializeForTests(_paths, _clock, new NoActiveWindow(), _notifier, _faults, FileProjectStore.Instance, _picker);
        VideoRenderMode.Initialize();
        _window = new MainWindow(_ => { });
        var vm = Assert.IsType<MainViewModel>(_window.DataContext);
        vm.LoadedVideoPath = NewFile("original.mp4");
        vm.Timeline.LoadedVideoDurationMs = 20_000;
        vm.ApplyDefaults();
        var session = Assert.IsType<ProjectSession>(typeof(MainWindow).GetField("_projectSession", InstanceFields)!.GetValue(_window));
        session.BeginHistory();
        _notifier.Choice = ConfirmDialogWindow.SaveChangesChoice.BackToEditing;
        return (_window, session, vm);
    }
    [AvaloniaFact]
    public async Task UploadAfterAutosaveInterval_PreservesPreviousProject()
    {
        var (window, session, vm) = Editor();
        using var ipc = new MpvIpcClient();
        ipc.SetStateForTesting(0, 15, isPaused: true, isEof: false);
        using var host = new MpvVideoView();
        host.SetIpcClientForTesting(ipc);
        window.SetActiveVideoHostForTesting(host);
        SetMarks(vm, 2000, 12000);
        session.PushEdit("mark end");
        string original = vm.LoadedVideoPath!;
        string project = _picker.NextSave = Path.Combine(_root, "original.fvsproj");
        Assert.True(await session.SaveAsAsync());
        _clock.AdvanceToAutosave();
        string next = NewFile("next.mp4");
        await (Task)Invoke(window, "LoadVideoIntoEditorAsync", next, "uploaded")!;
        await session.PendingAutosave;
        Assert.Equal(next, vm.LoadedVideoPath);
        Assert.Null(session.CurrentPath);
        var saved = Assert.IsType<ProjectDocument>(ProjectStore.Load(project, out _, out _));
        Assert.Equal(original, saved.Source.FilePath);
        Assert.Equal(10_000, saved.TrimmedDurationMs);
    }
    [AvaloniaFact]
    public async Task CancelNewFileAfterExport_SaveLeavesPreviousProjectIntact()
    {
        var (window, session, vm) = Editor();
        SetMarks(vm, 2000, 12000);
        session.PushEdit("mark end");
        string project = _picker.NextSave = Path.Combine(_root, "finished.fvsproj");
        Assert.True(await session.SaveAsAsync());
        byte[] before = File.ReadAllBytes(project);
        vm.ExportedCleanSinceLastEdit = true;
        session.MarkExported();
        Invoke(window, "ResetProjectStateToUpload");
        Assert.False(vm.HasLoadedVideo);
        Assert.Null(session.CurrentPath);
        Assert.False(session.CanUndo);
        bool saved = await session.SaveAsync();
        Assert.Equal(before, File.ReadAllBytes(project));
        Assert.False(saved);
    }
    [AvaloniaFact]
    public async Task ReplacementMetadataTimeout_SaveKeepsLastGoodVideoAndTrim()
    {
        var (window, session, vm) = Editor();
        using var ipc = new MpvIpcClient();
        ipc.SetStateForTesting(0, 0, isPaused: true, isEof: false);
        using var host = new MpvVideoView();
        host.SetIpcClientForTesting(ipc);
        window.SetActiveVideoHostForTesting(host);
        SetMarks(vm, 2000, 12000);
        session.PushEdit("trim");
        string original = vm.LoadedVideoPath!;
        string project = _picker.NextSave = Path.Combine(_root, "working.fvsproj");
        Assert.True(await session.SaveAsAsync());
        string broken = NewFile("unreadable.mp4");
        await (Task)Invoke(window, "LoadVideoIntoEditorAsync", broken, "uploaded")!;
        Assert.Equal(0, ipc.Duration);
        Assert.Equal(original, vm.LoadedVideoPath);
        Assert.Equal(project, session.CurrentPath);
        Assert.Equal(10_000, session.Capture().TrimmedDurationMs);
        Assert.True(await session.SaveAsync());
        var saved = Assert.IsType<ProjectDocument>(ProjectStore.Load(project, out _, out _));
        Assert.Equal(original, saved.Source.FilePath);
        Assert.Equal(10_000, saved.TrimmedDurationMs);
        Assert.NotEqual(broken, vm.LoadedVideoPath);
    }
    [AvaloniaFact]
    public async Task CloseImmediatelyAfterTypingOverlay_HonorsBackToEditing()
    {
        var (window, session, vm) = Editor();
        vm.IsPortraitMode = true;
        session.PushEdit("portrait");
        _picker.NextSave = Path.Combine(_root, "portrait.fvsproj");
        Assert.True(await session.SaveAsAsync());
        var text = window.FindControl<TextBox>("PortraitTextInput")!;
        text.Text = "Last line";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("Last line", vm.OverlayText);
        Assert.False(await (Task<bool>)Invoke(window, "ConfirmProjectDiscardOnCloseAsync")!);
        Assert.True(session.IsDirty);
        _notifier.Choice = ConfirmDialogWindow.SaveChangesChoice.Save;
        Assert.True(await (Task<bool>)Invoke(window, "ConfirmProjectDiscardOnCloseAsync")!);
        Assert.Equal("Last line", ProjectStore.Load(_picker.NextSave!, out _, out _)!.OverlayText);
    }
    [AvaloniaFact]
    public async Task ResettingSavedFades_ReplaceVideoHonorsBackToEditing()
    {
        var (window, session, vm) = Editor();
        Assert.False(vm.HasUnsavedWork());
        bool initial = vm.IsEnableFade;
        vm.IsEnableFade = !initial;
        session.PushEdit("toggle fade");
        _picker.NextSave = Path.Combine(_root, "saved-fade.fvsproj");
        Assert.True(await session.SaveAsAsync());
        vm.IsEnableFade = initial;
        session.PushEdit("toggle fade");
        Assert.True(session.IsDirty);
        Assert.False(await (Task<bool>)Invoke(window, "ConfirmReplaceLoadedVideoAsync", NewFile("other.mp4"))!);
    }
    [AvaloniaFact]
    public async Task UndoSecondCut_CrashSnapshotMatchesTheRemainingCut()
    {
        var (window, session, vm) = Editor();
        SetMarks(vm, 1000, 15000);
        vm.Timeline.Cuts.Add(new CutRange(2000, 3000));
        Invoke(window, "SaveRecoveryState", true, true, "first cut", null);
        vm.Timeline.Cuts.Add(new CutRange(6000, 7000));
        Invoke(window, "SaveRecoveryState", true, true, "second cut", null);
        var recovery = new ProjectRecoveryService(_paths);
        Assert.Equal(2, recovery.LoadSnapshot()!.Document!.Cuts.Count);
        session.Undo();
        Assert.Single(vm.Timeline.Cuts);
        for (int i = 0; i < 100 && recovery.LoadSnapshot()?.Document?.Cuts.Count != 1; i++)
            await Task.Delay(25);
        Assert.Equal(session.Capture().Cuts.ToArray(), recovery.LoadSnapshot()!.Document!.Cuts.ToArray());
        session.Redo();
        Assert.Equal(2, vm.Timeline.Cuts.Count);
        for (int i = 0; i < 100 && recovery.LoadSnapshot()?.Document?.Cuts.Count != 2; i++)
            await Task.Delay(25);
        Assert.Equal(session.Capture().Cuts.ToArray(), recovery.LoadSnapshot()!.Document!.Cuts.ToArray());
    }
    [AvaloniaFact]
    public async Task SaveAndReopen_RestoresSecondAudioTrack()
    {
        string clip = NewFile("tracks.mp4");
        try
        {
            AudioTrackChoice.Set(clip, 1);
            var (session, _) = NewSession(clip);
            Assert.Equal(1, session.Capture().Source.AudioTrack);
            string project = _picker.NextSave = Path.Combine(_root, "tracks.fvsproj");
            Assert.True(await session.SaveAsAsync());
            AudioTrackChoice.Set(clip, null);
            var (reopened, _) = NewSession(null);
            Assert.True(await reopened.OpenAsync(project));
            Assert.Equal(1, AudioTrackChoice.Get(clip));
        }
        finally { AudioTrackChoice.Set(clip, null); }
    }
    [AvaloniaFact]
    public async Task RelinkMovedVideo_RestoresSecondAudioTrack()
    {
        string moved = NewFile("moved.mp4");
        string project = Path.Combine(_root, "moved.fvsproj");
        var source = SourceClip.Probe(moved, 20000, 1920, 1080, 60) with
        {
            FilePath = Path.Combine(_root, "old.mp4"),
            AudioTrack = 1,
        };
        Assert.True(ProjectStore.Save(new ProjectDocument { Source = source }, project).Success);
        Assert.Equal(1, ProjectStore.Load(project, out _, out _)!.Source.AudioTrack);
        _picker.Opens.Enqueue(moved);
        var (session, vm) = NewSession(null);
        try
        {
            Assert.True(await session.OpenAsync(project));
            Assert.Equal(moved, vm.LoadedVideoPath);
            Assert.Equal(1, AudioTrackChoice.Get(moved));
            Assert.Equal(1, session.Capture().Source.AudioTrack);
        }
        finally { AudioTrackChoice.Set(moved, null); }
    }
    [AvaloniaFact]
    public async Task MissingFirstSong_ExportKeepsTheSecondSongsWindow()
    {
        var (window, _, vm) = Editor();
        SetMarks(vm, 0, 20000);
        string missing = Path.Combine(_root, "unplugged.wav");
        string available = NewFile("available.wav");
        vm.IsMusicActive = true;
        vm.MusicWizardResult = new MusicWizardResult
        {
            MusicFilePath = missing,
            MusicFilePaths = [missing, available],
            MusicDurationsSeconds = [30, 60],
            MusicStartsSeconds = [1, 12],
            MusicEndsSeconds = [5, 17],
            TimelineEndSeconds = 20,
        };
        var track = Assert.Single(vm.MusicWizardResult.ToBedTracks());
        Assert.Equal((available, 12d, 17d), (track.Path, track.InSec, track.OutSec));
        var payload = await (Task<ExportPayload>)Invoke(window, "ComposeExportPayloadAsync", _root, null, 3, null, null)!;
        var exported = Assert.Single(payload.MusicTracks ?? []);
        Assert.Equal((available, 12d, 5d), (exported.Path, exported.Offset, exported.Duration));
    }
    [AvaloniaFact]
    public async Task MergerRedo_RestoresChosenSlowestSpeed()
    {
        var merger = new VideoMergerWindow();
        try
        {
            merger.FindControl<Button>("SpeedPreset01")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0.1, merger.BaseSpeedForTesting);
            await merger.StepHistoryForTesting(undo: true);
            Assert.Equal(1, merger.BaseSpeedForTesting);
            await merger.StepHistoryForTesting(undo: false);
            Assert.Equal(0.1, merger.BaseSpeedForTesting);
        }
        finally
        {
            merger.IsSafeToClose = true;
            merger.Close();
        }
    }
    [AvaloniaFact]
    public async Task NonFiniteFrameRate_OpensWithEditsAndCanBeSaved()
    {
        string project = await SaveOverlayEdit();
        var json = JsonNode.Parse(File.ReadAllText(project))!.AsObject();
        json["source"]!["fps"] = "NaN";
        File.WriteAllText(project, json.ToJsonString());
        var (session, vm) = NewSession(null);
        Assert.True(await session.OpenAsync(project), string.Join(" | ", _faults.All));
        Assert.Equal("First cut", vm.OverlayText);
        var repaired = Assert.IsType<ProjectDocument>(ProjectStore.Load(project, out _, out _));
        Assert.Equal(0, repaired.Source.Fps);
        Assert.Contains(repaired.LoadRepairs, message => message.Contains("frame rate"));
        Assert.True(await session.SaveAsync());
        Assert.Equal("First cut", ProjectStore.Load(project, out _, out _)?.OverlayText);
    }
    [AvaloniaFact]
    public async Task OpenUnmarkedProject_MainWindowKeepsBothMarksUnset()
    {
        var (_, session, vm) = Editor();
        string project = _picker.NextSave = Path.Combine(_root, "unmarked.fvsproj");
        Assert.True(await session.SaveAsAsync());
        Assert.Equal(0, ProjectStore.Load(project, out _, out _)!.TrimmedDurationMs);
        Assert.True(await session.OpenAsync(project));
        Assert.Equal((false, false), (vm.Timeline.IsTrimStartSet, vm.Timeline.IsTrimEndSet));
        Assert.Equal(0, session.Capture().TrimmedDurationMs);
    }
    [AvaloniaFact]
    public async Task ReopenSpeedBlocks_EnablesSpeedRemoval()
    {
        var (window, session, vm) = Editor();
        var doc = session.Capture() with { Segments = [new SpeedSegment(2000, 5000, 0.5)] };
        string project = Path.Combine(_root, "slow.fvsproj");
        Assert.True(ProjectStore.Save(doc, project).Success);
        Assert.True(await session.OpenAsync(project));
        Assert.Single(vm.Timeline.SpeedSegments);
        Assert.True(vm.IsGranularSpeedActive);
        Assert.False(window.FindControl<SpinningWheelSlider>("MainSpeedSlider")!.IsEnabled);
        Invoke(window, "RemoveSpeedChanges");
        Assert.Empty(vm.Timeline.SpeedSegments);
        Assert.False(vm.IsGranularSpeedActive);
        Assert.True(window.FindControl<SpinningWheelSlider>("MainSpeedSlider")!.IsEnabled);
        session.Undo();
        Assert.Single(vm.Timeline.SpeedSegments);
        Assert.True(vm.IsGranularSpeedActive);
    }
    [Fact]
    public void OversizedFutureSchema_RefusesBothLiveAndOlderBackup()
    {
        string path = Path.Combine(_root, "future.fvsproj");
        var doc = new ProjectDocument { Source = SourceClip.Probe(NewFile("clip.mp4"), 20000, 1920, 1080, 60) };
        Assert.True(ProjectStore.Save(doc, path).Success);
        Assert.True(ProjectStore.Save(doc with { OverlayText = "newer" }, path).Success);
        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json["schema_version"] = 4294967297L;
        File.WriteAllText(path, json.ToJsonString());
        Assert.Null(ProjectStore.Load(path, out string? error, out bool backup));
        Assert.False(backup);
        Assert.Contains("newer", error);
    }
    [AvaloniaFact]
    public async Task RecoverBeforeMetadata_UnmarkedVideoKeepsCuts()
    {
        var (window, session, vm) = Editor();
        using var ipc = new MpvIpcClient();
        ipc.SetStateForTesting(0, 20, isPaused: true, isEof: false);
        using var host = new MpvVideoView();
        host.SetIpcClientForTesting(ipc);
        window.SetActiveVideoHostForTesting(host);
        var saved = session.Capture() with { Cuts = [new OutputTimeline.Cut(2, 5)] };
        var recovery = new ProjectRecoveryService(_paths);
        recovery.SaveState(saved, new JsonObject { ["gameplayLoudnessLufs"] = -16.0 }, sync: true);
        vm.LoadedVideoPath = null;
        vm.Timeline.LoadedVideoDurationMs = 0;
        var document = recovery.LoadSnapshot()!.Document!;
        Assert.Single(document.Cuts);
        await (Task)Invoke(window, "RestoreRecoveryStateAsync")!;
        Assert.Equal(document.Source.FilePath, vm.LoadedVideoPath);
        Assert.Equal(20000, vm.Timeline.LoadedVideoDurationMs);
        Assert.Equal(document.Cuts.ToArray(), session.Capture().Cuts.ToArray());
    }
    [AvaloniaFact]
    public async Task MissingVideoAfterCrash_ProtectsRecoveredEditsOnClose()
    {
        var (window, session, vm) = Editor();
        vm.LoadedVideoPath = null;
        vm.Timeline.LoadedVideoDurationMs = 0;
        var recovery = new ProjectRecoveryService(_paths);
        var saved = new ProjectDocument
        {
            Source = new SourceClip { FilePath = Path.Combine(_root, "unplugged.mp4"), DurationMs = 20000 },
            TrimmedDurationMs = 11000,
            OverlayText = "unsaved text",
        };
        recovery.SaveState(saved, new JsonObject { ["portraitText"] = saved.OverlayText }, sync: true);
        await (Task)Invoke(window, "RestoreRecoveryStateAsync")!;
        Assert.Equal("unsaved text", vm.OverlayText);
        Assert.False(await (Task<bool>)Invoke(window, "ConfirmProjectDiscardOnCloseAsync")!);
        Assert.True(session.IsDirty);
        Assert.False(vm.HasLoadedVideo);
        string copy = _picker.NextSave = Path.Combine(_root, "recovered.fvsproj");
        Assert.True(await session.SaveAsAsync());
        var restored = Assert.IsType<ProjectDocument>(ProjectStore.Load(copy, out _, out _));
        Assert.Equal(saved.Source.FilePath, restored.Source.FilePath);
        Assert.Equal(saved.OverlayText, restored.OverlayText);
        Assert.False(session.IsDirty);
    }
    [AvaloniaFact]
    public void ThumbnailOnSecondOccurrence_StaysOnThatClip()
    {
        var previous = ToolNavigator.ReadMergeQueue();
        var merger = new VideoMergerWindow();
        try
        {
            string path = NewFile("repeated.mp4");
            merger.VideoQueue.Add(path);
            merger.VideoQueue.Add(path);
            var source = new MergeClipSource(path, 10, 0);
            var timeline = MergedTimeline.Build([source, source], scraperEnabled: false, customThumbnail: false);
            merger.SetTimelineForTesting(timeline);
            Assert.Equal((1, 2d), timeline.Locate(12));
            Invoke(merger, "SetThumbnailAtMerged", 12d, false);
            Invoke(merger, "CaptureEdlNow", false);
            var saved = ToolNavigator.ReadMergeQueue()!.Edl!;
            Assert.Equal(saved.Clips[1].ClipId, saved.Thumbnail!.At.ClipId);
            Assert.Equal(2_000_000, saved.Thumbnail.At.SourceUs);
            Assert.Equal(12d, Invoke(merger, "ThumbnailMergedSec"));
            using var worker = new MergerWorker();
            Invoke(merger, "ApplyScraperToWorker", worker);
            Assert.Equal(1, worker.ThumbnailClipIndex);
            Assert.Equal(2d, worker.ThumbnailSourceSec);
            merger.VideoQueue.Move(1, 0);
            Invoke(merger, "CaptureEdlNow", false);
            var moved = ToolNavigator.ReadMergeQueue()!.Edl!;
            Assert.Equal(saved.Thumbnail, moved.Thumbnail);
            Assert.Equal(moved.Clips[0].ClipId, moved.Thumbnail!.At.ClipId);
            merger.VideoQueue.RemoveAt(0);
            Invoke(merger, "CaptureEdlNow", false);
            Assert.Null(ToolNavigator.ReadMergeQueue()!.Edl!.Thumbnail);
        }
        finally
        {
            merger.IsSafeToClose = true;
            merger.Close();
            ToolNavigator.RestoreMergeQueue(previous);
        }
    }
    [AvaloniaFact]
    public async Task SwitchCropProfile_SaveWritesOldProfileThenLoadsNewOne()
    {
        string last = SettingsManager.Instance.LastEditedCropProfile;
        MaskOverlayManager.EnsureDefaults();
        string source = Path.Combine(MaskOverlayManager.ProfilesDirectory, "Fortnite.json");
        string target = Path.Combine(MaskOverlayManager.ProfilesDirectory, "Alternate.json");
        File.Copy(source, target);
        byte[] originalTarget = File.ReadAllBytes(target);
        SettingsManager.ReplaceInstanceForTests(s => s.LastEditedCropProfile = "Fortnite");
        var crop = new CropToolWindow();
        var edit = (CropEditSession)typeof(CropToolWindow).GetField("_edit", InstanceFields)!.GetValue(crop)!;
        try
        {
            typeof(CropToolWindow).GetField("_isMpvStarted", InstanceFields)!.SetValue(crop, true);
            crop.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal("Fortnite", edit.ActiveProfile);
            var layer = edit.Layers.First(l => l.Width < 1000);
            int newX = layer.X == 20 ? 40 : 20;
            layer.X = newX;
            edit.Dirty = true;
            var combo = crop.FindControl<ComboBox>("CropToolMaskOverlayCombo")!;
            combo.SelectedItem = "Alternate";
            var dialog = Assert.Single(crop.OwnedWindows.OfType<ConfirmDialogWindow>());
            var save = dialog.FindControl<Button>("YesBtn")!;
            Assert.Equal("Save changes", save.Content);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var switching = typeof(CropToolWindow).GetField("_changingProfile", InstanceFields)!;
            for (int i = 0; i < 200 && (bool)switching.GetValue(crop)!; i++)
                await Task.Delay(10);
            Assert.False((bool)switching.GetValue(crop)!);
            Assert.Equal(newX, AtomicJsonFile.ReadObject(source)!["overlays"]![layer.RoleKey]!["x"]!.GetValue<int>());
            Assert.Equal("Alternate", edit.ActiveProfile);
            Assert.Equal("Alternate", combo.SelectedItem);
            Assert.False(edit.Dirty);
            Assert.Equal(originalTarget, File.ReadAllBytes(target));
        }
        finally
        {
            edit.Dirty = false;
            crop.Close();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            SettingsManager.ReplaceInstanceForTests(s => s.LastEditedCropProfile = last);
        }
    }
    [Fact]
    public async Task ExportWriteFailure_RetryUsesANewTokenAndCompletesOnce()
    {
        var coordinator = new ExportCoordinator(_faults);
        var completed = new List<ExportOutcome>();
        coordinator.Completed += (_, e) => completed.Add(e.Outcome);
        var writes = new List<CancellationToken>();
        var request = new ExportRequest("test", new DelegateExportRunner(token =>
        {
            writes.Add(token);
            if (writes.Count == 1) throw new IOException("Injected write failure");
            return Task.FromResult(ExportOutcome.Succeeded);
        }));
        var failure = await coordinator.StartAsync(request);
        Assert.Equal(ExportOutcome.Failed, failure.Outcome);
        Assert.IsType<IOException>(failure.Error);
        Assert.Equal(ExportState.Idle, coordinator.State);
        Assert.Equal(ExportOutcome.Succeeded, (await coordinator.StartAsync(request)).Outcome);
        Assert.Equal(2, writes.Count);
        Assert.NotEqual(writes[0], writes[1]);
        Assert.False(writes[1].IsCancellationRequested);
        Assert.Equal(new[] { ExportOutcome.Failed, ExportOutcome.Succeeded }, completed);
        Assert.Equal(ExportState.Idle, coordinator.State);
    }
    [AvaloniaFact]
    public async Task LockedSaveDuringClose_ReleaseAndRetryKeepsEdits()
    {
        var (session, vm) = NewSession(NewFile("locked.mp4"));
        string path = _picker.NextSave = Path.Combine(_root, "locked.fvsproj");
        vm.OverlayText = "original";
        session.PushEdit("title");
        Assert.True(await session.SaveAsync());
        vm.OverlayText = "revised";
        session.PushEdit("edit title");
        _notifier.Choice = ConfirmDialogWindow.SaveChangesChoice.Save;
        using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(await session.ConfirmDiscardAsync("Close"));
        Assert.True(session.IsDirty);
        Assert.Equal("original", ProjectStore.Load(path, out _, out _)?.OverlayText);
        Assert.True(await session.ConfirmDiscardAsync("Close"));
        Assert.False(session.IsDirty);
        Assert.Equal("revised", ProjectStore.Load(path, out _, out _)?.OverlayText);
        Assert.Equal("original", ProjectStore.Load(path + ProjectStore.BackupSuffix, out _, out _)?.OverlayText);
    }
    [AvaloniaFact]
    public async Task ConcurrentOpenAndCancelledPicker_KeepCurrentProjectAndHistory()
    {
        var (session, vm) = NewSession(NewFile("current.mp4"));
        vm.OverlayText = "kept";
        session.PushEdit("title");
        string path = _picker.NextSave = Path.Combine(_root, "current.fvsproj");
        Assert.True(await session.SaveAsync());
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _picker.DeferredOpen = () => pending.Task;
        Task<bool> opening = session.OpenAsync();
        Assert.False(await session.OpenAsync(path));
        pending.SetResult(null);
        Assert.False(await opening);
        Assert.Equal(path, session.CurrentPath);
        Assert.Equal("kept", vm.OverlayText);
        Assert.True(session.CanUndo);
        Assert.True(await session.SaveAsync());
    }
    private (ProjectSession Session, MainViewModel Vm) NewSession(string? video, Func<MainViewModel, bool>? hasUnsavedWork = null)
    {
        var vm = new MainViewModel(_paths) { LoadedVideoPath = video };
        vm.Timeline.LoadedVideoDurationMs = 20_000;
        var session = new ProjectSession(
            FileProjectStore.Instance,
            _picker,
            _notifier,
            _faults,
            _clock,
            vm,
            probeVideoMetrics: static () => (1920, 1080, 60.0),
            hasUnsavedWork: () => hasUnsavedWork?.Invoke(vm) ?? true,
            sidecar: new UndoSidecarStore(Path.Combine(_root, "History")),
            recentProjects: new RecentProjects(Path.Combine(_root, "recent_projects.json")));
        session.BeginHistory();
        return (session, vm);
    }

    private static void SetMarks(MainViewModel vm, double startMs, double endMs)
    {
        vm.Timeline.TrimStartMs = startMs;
        vm.Timeline.IsTrimStartSet = true;
        vm.Timeline.TrimEndMs = endMs;
        vm.Timeline.IsTrimEndSet = true;
    }

    private string NewFile(string name)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllBytes(path, new byte[] { 0, 0, 0, 24 });
        return path;
    }

    private sealed class Picker : IFilePickerService
    {
        public string? NextSave;
        public Func<Task<string?>>? DeferredOpen;
        public readonly Queue<string> Opens = new();
        public Task<string?> SaveFileAsync(FilePickerRequest request) => Task.FromResult(NextSave);
        public Task<string?> OpenFileAsync(FilePickerRequest request) => DeferredOpen?.Invoke() ?? Task.FromResult<string?>(Opens.Count > 0 ? Opens.Dequeue() : null);
    }

    private sealed class ScriptedNotifier : IUserNotifier
    {
        public ConfirmDialogWindow.SaveChangesChoice Choice = ConfirmDialogWindow.SaveChangesChoice.Discard;
        public readonly List<string> Notices = new();
        public void Notify(string text, NoticeKind kind = NoticeKind.Info) { lock (Notices) Notices.Add(text); }
        public void Alert(string title, string message) { lock (Notices) Notices.Add(title + ": " + message); }
        public Task<bool> ConfirmAsync(string title, string message, string confirmText, string cancelText) => Task.FromResult(false);
        public Task<ConfirmDialogWindow.SaveChangesChoice> AskSaveChangesAsync(string title, string message)
            => Task.FromResult(Choice);
    }

    private sealed class Faults : IFaultSink
    {
        public readonly List<Fault> All = new();
        public void Report(Fault fault) { lock (All) All.Add(fault); }
    }

    private sealed class Clock : IClock
    {
        public DateTimeOffset UtcNow { get; private set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public void AdvanceToAutosave() => UtcNow = UtcNow.AddSeconds(ProjectSession.AutosaveIntervalSeconds + 1);
    }

    private sealed class NoActiveWindow : IActiveWindowProvider
    {
        public Avalonia.Controls.Window? ActiveWindow => null;
    }
}
