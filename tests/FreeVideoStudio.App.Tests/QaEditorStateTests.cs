using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using FreeVideoStudio.App.Abstractions;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Abstractions;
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

    public void Dispose() => _programData.Dispose();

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
        public DateTimeOffset UtcNow { get; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class NoActiveWindow : IActiveWindowProvider
    {
        public Avalonia.Controls.Window? ActiveWindow => null;
    }
}
