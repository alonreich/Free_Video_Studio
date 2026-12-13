using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using FreeVideoStudio.App.Abstractions;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.ViewModels;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Project;
using FreeVideoStudio.Core.Undo;

namespace FreeVideoStudio.App.Services;

public sealed class ProjectSession
{
    public const int AutosaveIntervalSeconds = 30;

    private readonly IProjectStore _store;
    private readonly IFilePickerService _picker;
    private readonly IUserNotifier _notifier;
    private readonly IFaultSink _faults;
    private readonly IClock _clock;
    private readonly MainViewModel _viewModel;
    private readonly Func<(int Width, int Height, double Fps)> _probeVideoMetrics;

    private readonly Func<ProjectMask?> _readLiveMask;

    private readonly Func<ProjectMerge?> _readMergeQueue;

    private readonly UndoSidecarStore _sidecar;

    private readonly RecentProjects _recent;

    private readonly Func<bool> _hasUnsavedWork;
    private readonly Func<ProjectMask?> _readLiveMaskFast;

    private (string Path, long Size, long Modified)? _probedSource;

    private UndoStack<ProjectDocument>? _history;
    private DateTimeOffset _lastAutosaveUtc;

    private long _editGeneration;

    private Task? _autosaveIo;

    private Task? _autosaveCompletion;

    private Task _ioTail = Task.CompletedTask;
    private bool _explicitIoPending;
    private readonly bool _hasFastMask;
    private long _writeSequence;
    private long _publishedSequence;
    private long _sessionGeneration;
    private long _navigationGeneration;

    private bool _applying;

    private ProjectDocument? _exportedDocument;

    public const string ExportMatchTag = "EXPORTMATCH_01";

    public ProjectSession(
        IProjectStore store,
        IFilePickerService picker,
        IUserNotifier notifier,
        IFaultSink faults,
        IClock clock,
        MainViewModel viewModel,
        Func<(int Width, int Height, double Fps)> probeVideoMetrics,
        Func<bool> hasUnsavedWork,
        Func<ProjectMask?>? readLiveMask = null,
        Func<ProjectMerge?>? readMergeQueue = null,
        UndoSidecarStore? sidecar = null,
        Func<ProjectMask?>? readLiveMaskFast = null,
        RecentProjects? recentProjects = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _picker = picker ?? throw new ArgumentNullException(nameof(picker));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _faults = faults ?? throw new ArgumentNullException(nameof(faults));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _probeVideoMetrics = probeVideoMetrics ?? throw new ArgumentNullException(nameof(probeVideoMetrics));
        _hasUnsavedWork = hasUnsavedWork ?? throw new ArgumentNullException(nameof(hasUnsavedWork));

        _readLiveMask = readLiveMask ?? (static () => null);
        _readLiveMaskFast = readLiveMaskFast ?? (static () => null);
        _hasFastMask = readLiveMaskFast is not null;
        _readMergeQueue = readMergeQueue ?? (static () => null);

        _sidecar = sidecar ?? UndoSidecarStore.CreateDefault(Core.Infrastructure.ApplicationPaths.CreateDefault());
        _recent = recentProjects ?? new RecentProjects(Core.Infrastructure.ApplicationPaths.CreateDefault());

        _lastAutosaveUtc = _clock.UtcNow;
    }

    public string? CurrentPath { get; private set; }

    private bool _dirty;

    public bool IsDirty => _dirty && (HasUnsavedWorkSafely() || DiffersFromSavedFile());

    private ProjectDocument? _savedDocument;

    private JsonObject? _unknownFields;

    private DateTimeOffset? _createdUtc;

    public bool CanUndo => _history?.CanUndo == true;
    public bool CanRedo => _history?.CanRedo == true;
    public string? NextUndoLabel => _history?.NextUndoLabel;
    public string? NextRedoLabel => _history?.NextRedoLabel;

    public event EventHandler? StateChanged;

    public event EventHandler<ProjectDocument>? DocumentApplied;

    public event EventHandler<string>? ProjectVideoChanged;

    public IReadOnlyList<RecentProject> RecentProjectList()
    {
        try { return _recent.Read(); }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); return Array.Empty<RecentProject>(); }
    }

    internal (long Session, long Edit) Revision => (_sessionGeneration, _editGeneration);
    internal bool CanRecordEdit => !_applying && _history != null;
    private void ResetHistory()
    {
        _sessionGeneration++;
        CurrentPath = null;
        _dirty = false;
        _history = null;
        _probedSource = null;
        _savedDocument = null;
        _exportedDocument = null;
        _unknownFields = null;
        _createdUtc = null;
    }
    internal void EndHistory()
    {
        ResetHistory();
        Raise();
    }
    public void BeginHistory()
    {
        ResetHistory();
        _history = new UndoStack<ProjectDocument>(Capture());
        _history.Changed += (_, _) => Raise();
        Raise();
    }

    public void PushEdit(string label, string? gestureKey = null)
    {
        if (_applying || _history is null) return;

        ProjectDocument before = _history.Current;
        bool pushed = _history.Apply(Capture(), label, gestureKey);
        if (pushed || !ReferenceEquals(before, _history.Current))
        {
            _dirty = true;
            _editGeneration++;
            Raise();
        }
    }

    public void EndGesture() => _history?.EndGesture();

    public void MarkExported() => _exportedDocument = _history?.Current;

    internal bool MatchesExport()
    {
        if (_exportedDocument is null || _history is null) return false;
        ProjectDocument current = _history.Current;
        return ReferenceEquals(current, _exportedDocument) || current.Equals(_exportedDocument with { Source = current.Source });
    }

    private void RefreshExportedClean()
    {
        if (_exportedDocument is null) return;
        bool clean = MatchesExport();
        if (clean == _viewModel.ExportedCleanSinceLastEdit) return;
        _viewModel.ExportedCleanSinceLastEdit = clean;
        RuntimeLog.Info("RECOVERY", $"{ExportMatchTag}: undo/redo {(clean ? "is back on the exported video, so closing will not ask" : "moved away from the exported video")}.");
    }

    public void MarkRecovered()
    {
        _dirty = true;
        _editGeneration++;
        Raise();
    }

    public event Action<bool>? HistoryStepped;

    public void Undo()
    {
        if (_history is null) return;

        ProjectDocument? previous = _history.Undo();
        if (previous is null)
        {
            _notifier.Notify("Nothing left to undo", NoticeKind.Info);
            return;
        }

        Apply(previous);
        HistoryStepped?.Invoke(true);
        RefreshExportedClean();
        _notifier.Notify($"Undid: {_history.NextRedoLabel ?? "last change"} — Ctrl+Y to redo", NoticeKind.Info);
    }

    public void Redo()
    {
        if (_history is null) return;

        ProjectDocument? next = _history.Redo();
        if (next is null)
        {
            _notifier.Notify("Nothing left to redo", NoticeKind.Info);
            return;
        }

        Apply(next);
        HistoryStepped?.Invoke(false);
        RefreshExportedClean();
        _notifier.Notify($"Redid: {_history.NextUndoLabel ?? "last change"}", NoticeKind.Info);
    }

    public Task<bool> SaveAsync() => RunCommandAsync(SaveCoreAsync);

    private async Task<bool> SaveCoreAsync()
    {
        if (string.IsNullOrWhiteSpace(_viewModel.LoadedVideoPath) || string.IsNullOrWhiteSpace(CurrentPath)) return await SaveAsCoreAsync();
        return await WriteToAsync(CurrentPath!, announce: true);
    }

    public Task<bool> SaveAsAsync() => RunCommandAsync(SaveAsCoreAsync);

    private async Task<bool> SaveAsCoreAsync()
    {
        if (string.IsNullOrWhiteSpace(_viewModel.LoadedVideoPath))
        {
            _notifier.Notify("Load a video before saving a project.", NoticeKind.Warning);
            return false;
        }

        long session = _sessionGeneration;
        string suggested = SuggestFileName();

        string? chosen = await _picker.SaveFileAsync(new FilePickerRequest(
            Title: "Save project",
            SuggestedFileName: suggested,
            ExtensionLabel: "Free Video Studio project",
            Extension: "fvsproj",
            StartDirectoryKey: "last_project_dir.txt"));

        if (chosen is null || session != _sessionGeneration) return false;

        return await WriteToAsync(_store.NormalizeExtension(chosen), announce: true);
    }

    public Task<bool> OpenAsync() => RunCommandAsync(() => OpenCoreAsync(null));

    public Task<bool> OpenAsync(string path) => RunCommandAsync(() => OpenCoreAsync(path));

    private async Task<bool> OpenCoreAsync(string? requested)
    {
        long navigation = ++_navigationGeneration;
        if (!await ConfirmDiscardAsync("Open another project")) return false;
        long session = _sessionGeneration, generation = _editGeneration;

        string? chosen = requested ?? await _picker.OpenFileAsync(new FilePickerRequest(
            Title: "Open project",
            SuggestedFileName: null,
            ExtensionLabel: "Free Video Studio project",
            Extension: "fvsproj",
            StartDirectoryKey: "last_project_dir.txt"));

        if (chosen is null) return false;

        var loaded = await EnqueueIo(() =>
        {
            ProjectDocument? value = _store.Load(chosen, out string? problem, out bool backup);
            if (value is not null) TouchRecent(chosen, value.Title);
            return (Document: value, Error: problem, FromBackup: backup,
                Integrity: value?.CheckSource() ?? SourceIntegrity.Unknown,
                History: value is null ? null : _sidecar.Load(chosen, HistoryFingerprint(value)));
        });
        if (navigation != _navigationGeneration || session != _sessionGeneration || generation != _editGeneration)
        {
            _notifier.Notify("The editor changed while that project was opening. Open it again when you are ready.", NoticeKind.Warning);
            return false;
        }
        var (document, error, fromBackup, check, history) = loaded;

        if (document is null)
        {
            _faults.Fatal("PROJECT",
                "That project file could not be opened, so nothing was changed." +
                Environment.NewLine + Environment.NewLine + (error ?? "The file is not readable."));
            return false;
        }

        if (fromBackup)
        {
            _notifier.Notify(
                "The main project file was damaged, so the backup was opened instead. " +
                "Any changes made after that backup are not in this version.",
                NoticeKind.Warning);
        }

        bool relinked = false;
        if (check == SourceIntegrity.Missing)
        {
            string? located = await LocateMovedVideoAsync(document.Source.FilePath);
            if (navigation != _navigationGeneration || session != _sessionGeneration || generation != _editGeneration)
            {
                _notifier.Notify("The editor changed while you were choosing the video, so the project was not opened and your edit is kept. Open it again when you are ready.", NoticeKind.Warning);
                RuntimeLog.Info("PROJECT", "QAFIX_03: an edit landed while the relink picker was open; opening stopped.");
                return false;
            }
            if (located is not null)
            {
                SourceClip old = document.Source;
                document = document with { Source = RefreshSource(old, located) };
                relinked = true;
                _notifier.Notify($"Linked the project to {Path.GetFileName(located)}. Save to keep the new location.", NoticeKind.Info);
            }
            else
            {
                _notifier.Notify(
                    "The video this project was built from is no longer at " + document.Source.FilePath +
                    ". Your edits are open; move the video back, or open the project again and choose where it is now.",
                    NoticeKind.Warning);
            }
        }

        if (check == SourceIntegrity.Changed)
        {
            _notifier.Notify(
                "The source video has changed since this project was saved — cuts and speed ramps " +
                "may no longer line up with the footage.",
                NoticeKind.Warning);
        }

        _sessionGeneration++;
        _probedSource = (document.Source.FilePath, document.Source.SizeBytes, document.Source.ModifiedUtcSeconds);
        string? previousVideo = _viewModel.LoadedVideoPath;
        _viewModel.LoadedVideoPath = document.Source.FilePath;
        if (document.Source.DurationMs > 0) _viewModel.Timeline.LoadedVideoDurationMs = document.Source.DurationMs;
        _unknownFields = document.UnknownFields;
        _createdUtc = document.CreatedUtc;
        FreeVideoStudio.Core.Media.AudioTrackChoice.Set(document.Source.FilePath, document.Source.AudioTrack);
        Apply(document);
        ReportLoadRepairs(document);
        CurrentPath = chosen;
        _savedDocument = document;
        _dirty = relinked;
        _history = new UndoStack<ProjectDocument>(document);
        _history.Changed += (_, _) => Raise();

        if (history is not null)
        {
            _history.Restore(history.Undo, history.Redo);
            RuntimeLog.Info("UNDO",
                $"Restored {history.Undo.Count} undo / {history.Redo.Count} redo step(s) from the sidecar (UNDO_24).");
        }

        Raise();

        if (!string.Equals(previousVideo, document.Source.FilePath, StringComparison.OrdinalIgnoreCase)
            && File.Exists(document.Source.FilePath))
        {
            try { ProjectVideoChanged?.Invoke(this, document.Source.FilePath); }
            catch (Exception ex) { _faults.Recoverable("PROJECT", "The project's video could not be shown in the player. Your edits are open.", ex); }
        }

        _notifier.Notify($"Opened {Path.GetFileNameWithoutExtension(chosen)}", NoticeKind.Success);
        return true;
    }

    private async Task<string?> LocateMovedVideoAsync(string missingPath)
    {
        string extension = "mp4";
        string? suggested = null;
        try
        {
            string ext = Path.GetExtension(missingPath);
            if (!string.IsNullOrWhiteSpace(ext)) extension = ext.TrimStart('.');
            suggested = Path.GetFileName(missingPath);
        }
        catch (ArgumentException ex) { RuntimeLog.Swallowed(ex); }
        string? located = await _picker.OpenFileAsync(new FilePickerRequest(
            Title: "Where is this project's video now?",
            SuggestedFileName: suggested,
            ExtensionLabel: "Video",
            Extension: extension));
        return located is not null && File.Exists(located) ? located : null;
    }

    private void TouchRecent(string path, string title)
    {
        try { _recent.Touch(path, string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(path) : title); }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); }
    }

    public void AutosaveTick()
    {
        if (!IsDirty || string.IsNullOrWhiteSpace(CurrentPath)) return;
        if ((_clock.UtcNow - _lastAutosaveUtc).TotalSeconds < AutosaveIntervalSeconds) return;
        if (_autosaveIo is { IsCompleted: false }) return;

        _lastAutosaveUtc = _clock.UtcNow;

        string savePath = CurrentPath!;
        long generation = _editGeneration, session = _sessionGeneration;
        ProjectDocument snapshot = Capture(forExplicitSave: false);

        bool withHistory = false;
        UndoEntry<ProjectDocument>[]? undo = null;
        UndoEntry<ProjectDocument>[]? redo = null;
        if (_history is { } history)
        {
            withHistory = true;
            undo = history.UndoEntries.ToArray();
            redo = history.RedoEntries.ToArray();
        }

        SynchronizationContext? ui = SynchronizationContext.Current;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _autosaveCompletion = completion.Task;
        Task<ProjectIoResult> io = EnqueueIo(() =>
        {
            ProjectIoResult result = SaveSnapshot(snapshot, savePath);
            if (result.Success && withHistory) _sidecar.Save(savePath, HistoryFingerprint(snapshot), undo!, redo!);
            return result;
        });
        _autosaveIo = io;

        io.ContinueWith(t =>
        {
            ProjectIoResult result = t.Status == TaskStatus.RanToCompletion
                ? t.Result
                : ProjectIoResult.Fail(t.Exception?.GetBaseException().Message ?? "The autosave was interrupted.");

            void Finish()
            {
                try { CompleteAutosave(result, savePath, generation, session, snapshot); }
                catch (Exception ex) { RuntimeLog.Swallowed(ex); }
                finally { completion.TrySetResult(); }
            }

            if (ui is null) Finish();
            else ui.Post(static state => ((Action)state!)(), (Action)Finish);
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void ReportLoadRepairs(ProjectDocument document)
    {
        if (document.LoadRepairs.Count == 0) return;
        _faults.Degraded("PROJECT",
            "Some values in this project could not be used, so they were fixed while opening:" + Environment.NewLine
          + string.Join(Environment.NewLine, document.LoadRepairs) + Environment.NewLine
          + "Your other edits opened unchanged.");
    }

    private void CompleteAutosave(ProjectIoResult result, string savePath, long generation, long session, ProjectDocument snapshot)
    {
        if (!result.Success)
        {
            _faults.Fatal("PROJECT",
                "Your project could not be autosaved, so nothing was written." + Environment.NewLine +
                Environment.NewLine + (result.Error ?? "The file could not be written."));
            return;
        }

        if (session != _sessionGeneration || generation != _editGeneration) return;
        if (!string.Equals(CurrentPath, savePath, StringComparison.OrdinalIgnoreCase)) return;

        _savedDocument = snapshot;
        _dirty = false;
        Raise();
    }

    internal Task PendingAutosave => _autosaveCompletion ?? Task.CompletedTask;

    public bool OpenDocument(ProjectDocument document, bool allowMissingSource = false)
    {
        ArgumentNullException.ThrowIfNull(document);

        SourceIntegrity check = document.CheckSource();
        if (check == SourceIntegrity.Missing)
        {
            if (!allowMissingSource)
            {
                _faults.Fatal("PROJECT",
                    "The video this project was built from is no longer at:" + Environment.NewLine +
                    document.Source.FilePath + Environment.NewLine + Environment.NewLine +
                    "Move it back, or load the video first and re-apply your edits.");
                return false;
            }
            global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Info("Project", "Recovered project's source clip is missing; applying the edit state without video.");
        }

        if (check == SourceIntegrity.Changed)
        {
            _notifier.Notify(
                "The source video has changed since this project was saved — cuts and speed ramps " +
                "may no longer line up with the footage.",
                NoticeKind.Warning);
        }

        _sessionGeneration++;
        _probedSource = (document.Source.FilePath, document.Source.SizeBytes, document.Source.ModifiedUtcSeconds);
        _viewModel.LoadedVideoPath = document.Source.FilePath;
        _viewModel.Timeline.LoadedVideoDurationMs = document.Source.DurationMs;
        FreeVideoStudio.Core.Media.AudioTrackChoice.Set(document.Source.FilePath, document.Source.AudioTrack);
        _unknownFields = document.UnknownFields;
        _createdUtc = document.CreatedUtc;
        Apply(document);
        ReportLoadRepairs(document);
        CurrentPath = null;
        _savedDocument = null;
        _dirty = false;
        _history = new UndoStack<ProjectDocument>(document);
        _history.Changed += (_, _) => Raise();
        Raise();
        return true;
    }

    public async Task<bool> ConfirmDiscardAsync(string action)
    {
        try
        {
            try { await _ioTail; }
            catch (Exception ex) { RuntimeLog.Swallowed(ex); }
            await PendingAutosave;
            if (!IsDirty) return true;

            var choice = await _notifier.AskSaveChangesAsync(
                "Save your changes?",
                $"You have changes that are not saved. Save them before you {action.ToLowerInvariant()}?");

            return choice switch
            {
                ConfirmDialogWindow.SaveChangesChoice.Discard => true,
                ConfirmDialogWindow.SaveChangesChoice.Save => await SaveForExitAsync() && !IsDirty,
                _ => false
            };
        }
        catch (Exception ex)
        {
            _faults.Fatal("PROJECT", $"Your work could not be saved before '{action}'. The editor remains open; retry or explicitly discard changes.", ex);
            global::FreeVideoStudio.App.RuntimeLog.Swallowed(ex);
            return false;
        }
    }

    private async Task<bool> SaveForExitAsync()
    {
        if (!string.IsNullOrWhiteSpace(CurrentPath))
            return await WriteToAsync(CurrentPath!, announce: true);
        string? video = _viewModel.LoadedVideoPath;
        if (string.IsNullOrWhiteSpace(video)) return true;
        return await WriteToAsync(null, announce: true, closeVideo: video);
    }

    private bool HasUnsavedWorkSafely()
    {
        try
        {
            return _hasUnsavedWork();
        }
        catch (Exception ex)
        {
            _faults.Recoverable("PROJECT", $"{WorkCheckTag}: the unsaved-work check failed, so the editor treats the edit as unsaved: {ex.Message}", ex);
            global::FreeVideoStudio.App.RuntimeLog.Swallowed(ex);
            return true;
        }
    }

    public const string WorkCheckTag = "QAFIX_08";

    public const string SavedFileTag = "QAFIX_01";

    private bool DiffersFromSavedFile()
    {
        if (CurrentPath is null || _savedDocument is null || _history is null) return false;
        if (_viewModel.ExportedCleanSinceLastEdit) return false;
        ProjectDocument current = _history.Current;
        return !current.Equals(_savedDocument with { Source = current.Source });
    }

    public ProjectDocument Capture() => Capture(forExplicitSave: false);

    public ProjectDocument Capture(bool forExplicitSave)
    {
        var timeline = _viewModel.Timeline;
        string path = _viewModel.LoadedVideoPath ?? string.Empty;
        (int width, int height, double fps) = ProbeMetricsSafely();

        double cutStartMs = timeline.IsTrimStartSet ? timeline.TrimStartMs : 0;
        double trimmedMs = timeline.IsTrimEndSet && timeline.TrimEndMs > cutStartMs
            ? timeline.TrimEndMs - cutStartMs
            : 0;

        MusicWizardResult? music = _viewModel.MusicWizardResult;
        VoiceOverWindow.VoiceOverResult? voice = _viewModel.VoiceOverResult;

        return new ProjectDocument
        {
            Source = ProbeSourceCached(path, timeline.LoadedVideoDurationMs, width, height, fps),
            BaseSpeed = timeline.BaseSpeed,
            SourceCutStartMs = cutStartMs,
            TrimmedDurationMs = trimmedMs,
            Segments = timeline.SpeedSegments.ToArray(),
            Cuts = CutRange.ToClipRelative(timeline.Cuts, cutStartMs).ToArray(),
            Memes = timeline.MemePlacements.ToArray(),
            Audio = new ProjectAudio
            {
                MusicFilePath = _viewModel.IsMusicActive ? music?.MusicFilePath : null,
                MusicStartSec = music?.OffsetSeconds ?? 0,
                MusicVolume = music?.MusicVolume ?? 1.0,
                VideoVolume = music?.VideoVolume ?? 1.0,
                SidechainDucking = music?.EnableDucking ?? false,
                MusicSongs = _viewModel.IsMusicActive && music != null ? ProjectMusicSongs(music) : Array.Empty<ProjectMusicSong>(),
                MusicTimelineStartSec = music?.TimelineStartSeconds ?? 0,
                MusicTimelineEndSec = music?.TimelineEndSeconds ?? 0,
                MusicLoop = music?.LoopMusic ?? false,
                MusicCarving = music?.EnableCarving ?? false,
                VoiceOverFilePath = voice?.VoiceOverWavPath,
                VoiceOverAtOutputSec = voice?.VoiceOverStartTimestampSec ?? 0,
                VoiceOverVolume = 1.0,
                VoiceOverTakes = voice?.VoiceOverTakes.ToArray() ?? [],
                VoiceOverDuckAudio = voice?.DuckAudio ?? false,
                VoiceOverProtectFromMusic = voice?.ProtectFromMusic ?? true,
            },
            Export = new ProjectExport
            {
                QualityIndex = _viewModel.QualitySliderValue,
                PortraitMode = _viewModel.IsPortraitMode,
                HardwareMode = "Auto",
            },
            Mask = ReadLiveMaskFastSafely(),
            Merge = ReadMergeQueueSafely(),
            Captions = _viewModel.CaptionTrack,
            FreezeTimeMs = timeline.FreezeTimeMs,
            FreezeDurationS = timeline.FreezeDurationS,
            OverlayText = _viewModel.OverlayText ?? string.Empty,
            HudToggles = _viewModel.HudToggles.Count > 0 ? _viewModel.HudToggleState : null,
            ThumbnailMs = timeline.IsThumbnailSet && double.IsFinite(timeline.ThumbnailPosMs) && timeline.ThumbnailPosMs >= 0 ? timeline.ThumbnailPosMs : -1,
            EnableFade = _viewModel.IsEnableFade,
            UnknownFields = _unknownFields,
            CreatedUtc = _createdUtc ?? _clock.UtcNow,
            Title = string.IsNullOrWhiteSpace(path) ? "Untitled" : Path.GetFileNameWithoutExtension(path),
            ModifiedUtc = _clock.UtcNow,
        };
    }

    private void Apply(ProjectDocument document)
    {
        _applying = true;
        try
        {
            var timeline = _viewModel.Timeline;

            timeline.BaseSpeed = document.BaseSpeed;

            timeline.SpeedSegments.Clear();
            timeline.SpeedSegments.AddRange(document.Segments);

            timeline.Cuts.Clear();
            foreach (OutputTimeline.Cut cut in document.Cuts)
            {
                timeline.Cuts.Add(new CutRange(
                    document.SourceCutStartMs + (cut.StartSec * 1000.0),
                    document.SourceCutStartMs + (cut.EndSec * 1000.0)));
            }

            timeline.MemePlacements.Clear();
            timeline.MemePlacements.AddRange(document.Memes);

            ApplyTrimMarks(timeline, document);
            timeline.MarkMemesAnchored();
            timeline.FreezeTimeMs = document.FreezeTimeMs;
            timeline.FreezeDurationS = document.FreezeDurationS;
            _viewModel.OverlayText = document.OverlayText ?? string.Empty;
            _viewModel.ApplyHudToggleState(document.HudToggles);
            if (document.ThumbnailMs >= 0)
            {
                timeline.ThumbnailPosMs = document.ThumbnailMs;
                timeline.IsThumbnailSet = true;
            }
            else
            {
                timeline.IsThumbnailSet = false;
            }
            if (document.EnableFade is bool fades) _viewModel.IsEnableFade = fades;

            _viewModel.IsPortraitMode = document.Export.PortraitMode;
            if (document.Export.QualityIndex >= 0)
                _viewModel.QualitySliderValue = document.Export.QualityIndex;

            _viewModel.IsMusicActive = !string.IsNullOrWhiteSpace(document.Audio.MusicFilePath) || document.Audio.MusicSongs.Count > 0;
            _viewModel.MusicWizardResult = document.Audio.MusicSongs.Count > 0
                ? MusicResultFromProject(document.Audio)
                : !string.IsNullOrWhiteSpace(document.Audio.MusicFilePath)
                    ? LegacyMusicResult(document)
                    : null;
            _viewModel.VoiceOverResult = document.Audio.VoiceOverTakes.Count > 0 || document.Audio.VoiceOverFilePath != null
                ? new VoiceOverWindow.VoiceOverResult
                {
                    VoiceOverWavPath = document.Audio.VoiceOverFilePath,
                    VoiceOverStartTimestampSec = document.Audio.VoiceOverAtOutputSec,
                    VoiceOverTakes = document.Audio.VoiceOverTakes.ToList(),
                    DuckAudio = document.Audio.VoiceOverDuckAudio,
                    ProtectFromMusic = document.Audio.VoiceOverProtectFromMusic
                } : null;
            _viewModel.CaptionTrack = document.Captions;
        }
        finally
        {
            _applying = false;
        }

        ReportMaskDriftIfAny(document);

        _dirty = true;
        _editGeneration++;
        DocumentApplied?.Invoke(this, document);
        Raise();
    }

    private static void ApplyTrimMarks(TimelineViewModel timeline, ProjectDocument document)
    {
        if (document.SourceCutStartMs > 0.001)
        {
            timeline.TrimStartMs = document.SourceCutStartMs;
            timeline.IsTrimStartSet = true;
        }
        else
        {
            timeline.TrimStartMs = 0;
            timeline.IsTrimStartSet = false;
        }

        if (document.TrimmedDurationMs > 0.001)
        {
            timeline.TrimEndMs = document.SourceCutStartMs + document.TrimmedDurationMs;
            timeline.IsTrimEndSet = true;
        }
        else
        {
            timeline.TrimEndMs = 0;
            timeline.IsTrimEndSet = false;
        }
    }

    internal static ProjectMusicSong[] ProjectMusicSongs(MusicWizardResult music)
    {
        var paths = music.OrderedPaths();
        var songs = new ProjectMusicSong[paths.Count];
        for (int i = 0; i < paths.Count; i++)
        {
            double full = i < music.MusicDurationsSeconds.Count ? music.MusicDurationsSeconds[i] : (i == 0 ? music.MusicDurationSeconds : 0);
            double inSec = i < music.MusicStartsSeconds.Count ? music.MusicStartsSeconds[i] : (i == 0 ? music.OffsetSeconds : 0);
            double outSec = i < music.MusicEndsSeconds.Count ? music.MusicEndsSeconds[i] : 0;
            songs[i] = new ProjectMusicSong(paths[i], Math.Max(0, full), Math.Max(0, inSec), Math.Max(0, outSec), true);
        }
        return songs;
    }

    internal static MusicWizardResult LegacyMusicResult(ProjectDocument document)
    {
        ProjectAudio audio = document.Audio;
        double startSec = document.SourceCutStartMs / 1000.0;
        double endMs = document.TrimmedDurationMs > 0
            ? document.SourceCutStartMs + document.TrimmedDurationMs
            : document.Source.DurationMs;
        double offset = Math.Max(0, audio.MusicStartSec);
        return new MusicWizardResult
        {
            MusicFilePath = audio.MusicFilePath!,
            MusicFilePaths = new List<string> { audio.MusicFilePath! },
            MusicStartsSeconds = new List<double> { offset },
            OffsetSeconds = offset,
            TimelineStartSeconds = startSec,
            TimelineEndSeconds = Math.Max(startSec, endMs / 1000.0),
            EnableDucking = audio.SidechainDucking,
            EnableCarving = audio.MusicCarving,
            VideoVolume = audio.VideoVolume,
            MusicVolume = audio.MusicVolume,
            LoopMusic = audio.MusicLoop,
        };
    }

    internal static MusicWizardResult MusicResultFromProject(ProjectAudio audio)
    {
        var songs = audio.MusicSongs;
        return new MusicWizardResult
        {
            MusicFilePath = songs[0].Path,
            MusicFilePaths = songs.Select(s => s.Path).ToList(),
            MusicDurationsSeconds = songs.Select(s => s.FullSec).ToList(),
            MusicStartsSeconds = songs.Select(s => s.InSec).ToList(),
            MusicEndsSeconds = songs.Select(s => s.OutSec).ToList(),
            OffsetSeconds = songs[0].InSec,
            MusicDurationSeconds = songs[0].FullSec,
            TimelineStartSeconds = audio.MusicTimelineStartSec,
            TimelineEndSeconds = audio.MusicTimelineEndSec,
            EnableDucking = audio.SidechainDucking,
            EnableCarving = audio.MusicCarving,
            VideoVolume = audio.VideoVolume,
            MusicVolume = audio.MusicVolume,
            LoopMusic = audio.MusicLoop,
        };
    }

    private void ReportMaskDriftIfAny(ProjectDocument document)
    {
        if (document.Mask is not { } saved) return;

        ProjectMask? live = ReadLiveMaskFastSafely();

        if (live is null) return;

        if (saved.MatchesLive(live.Config)) return;

        bool renamed = !string.Equals(saved.ProfileName, live.ProfileName, StringComparison.OrdinalIgnoreCase);

        _faults.Degraded("PROJECT",
            renamed
                ? $"This project was built with the \"{saved.ProfileName}\" HUD mask, but \"{live.ProfileName}\" "
                + "is active now — the export will look different. Editing and export still work; switch the "
                + "mask in the Crop Tool if you want the original look."
                : $"The \"{saved.ProfileName}\" HUD mask has been edited since this project was saved, so the "
                + "export will look different. Editing and export still work; the project remembers the mask "
                + "it was built with.",
            technicalDetail: $"saved fingerprint {saved.Fingerprint}, live {live.Fingerprint}");
    }

    private SourceClip ProbeSourceCached(string path, double durationMs, int width, int height, double fps)
    {
        var cached = _probedSource;
        bool matches = cached.HasValue && string.Equals(cached.Value.Path, path, StringComparison.OrdinalIgnoreCase);
        return new SourceClip
        {
            FilePath = path, DurationMs = durationMs, Width = width, Height = height, Fps = fps,
            SizeBytes = matches ? cached!.Value.Size : 0,
            ModifiedUtcSeconds = matches ? cached!.Value.Modified : 0,
            AudioTrack = FreeVideoStudio.Core.Media.AudioTrackChoice.Get(path),
        };
    }

    private ProjectMask? ReadLiveMaskFastSafely()
        => _faults.GuardValue<ProjectMask?>(
            "PROJECT",
            "The HUD mask could not be read, so this save will not record which mask you were using. "
          + "Your edit is saved and export still works — reopening will just use whichever mask is active then.",
            _readLiveMaskFast,
            fallback: null);

    private static SourceClip RefreshSource(SourceClip source, string path) =>
        SourceClip.Probe(path, source.DurationMs, source.Width, source.Height, source.Fps) with { AudioTrack = source.AudioTrack };
    private async Task<bool> WriteToAsync(string? path, bool announce, string? closeVideo = null)
    {
        ProjectDocument document = Capture();
        long session = _sessionGeneration, generation = _editGeneration, sequence = ++_writeSequence;
        var undo = _history?.UndoEntries.ToArray();
        var redo = _history?.RedoEntries.ToArray();
        string? fingerprint = _history is { } history ? HistoryFingerprint(history.Current) : null;
        var saved = await EnqueueIo(() =>
        {
            string? target = path;
            string? reserved = null;
            try
            {
                if (target is null)
                {
                    string directory = Path.GetDirectoryName(closeVideo!) ?? ".";
                    string stem = Path.GetFileNameWithoutExtension(closeVideo!);
                    for (int i = 1; i <= 1000; i++)
                    {
                        string candidate = Path.Combine(directory, stem + (i == 1 ? "" : $" ({i})") + ProjectDocument.FileExtension);
                        try
                        {
                            using var claim = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                            reserved = target = candidate;
                            break;
                        }
                        catch (IOException ex) when (File.Exists(candidate)) { RuntimeLog.Swallowed(ex); }
                    }
                    if (target is null) throw new IOException("No unused project name was available beside the video.");
                }
                SourceClip source = document.Source;
                ProjectDocument refreshed = document with
                {
                    Source = RefreshSource(source, source.FilePath),
                    Mask = _hasFastMask ? document.Mask : ReadLiveMaskSafely(),
                };
                ProjectIoResult result = SaveSnapshot(refreshed, target);
                if (result.Success)
                {
                    reserved = null;
                    TouchRecent(result.Path ?? target, refreshed.Title);
                    if (fingerprint is not null) _sidecar.Save(target, HistoryFingerprint(refreshed), undo!, redo!);
                }
                return (Result: result, Document: refreshed);
            }
            catch (Exception ex)
            {
                RuntimeLog.Swallowed(ex);
                return (Result: ProjectIoResult.Fail(ex.Message), Document: document);
            }
            finally
            {
                if (reserved is not null)
                {
                    try { if (new FileInfo(reserved).Length == 0) File.Delete(reserved); }
                    catch (Exception ex) { RuntimeLog.Swallowed(ex); }
                }
            }
        });
        if (!saved.Result.Success)
        {
            _faults.Fatal("PROJECT", "Your project could not be saved. Your edits remain open." + Environment.NewLine + saved.Result.Error);
            return false;
        }
        if (session == _sessionGeneration && sequence >= _publishedSequence)
        {
            _publishedSequence = sequence;
            CurrentPath = saved.Result.Path;
            _probedSource = (saved.Document.Source.FilePath, saved.Document.Source.SizeBytes, saved.Document.Source.ModifiedUtcSeconds);
            _savedDocument = saved.Document;
            if (generation == _editGeneration) _dirty = false;
            _lastAutosaveUtc = _clock.UtcNow;
            Raise();
        }
        if (announce) _notifier.Notify($"Saved {Path.GetFileNameWithoutExtension(saved.Result.Path)}", NoticeKind.Success);
        return true;
    }

    private ProjectIoResult SaveSnapshot(ProjectDocument document, string path)
    {
        try { return _store.Save(document, path); }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); return ProjectIoResult.Fail(ex.Message); }
    }

    private async Task<bool> RunCommandAsync(Func<Task<bool>> command)
    {
        if (_explicitIoPending)
        {
            _notifier.Notify("A project operation is still running. Please try again when it finishes.", NoticeKind.Info);
            return false;
        }
        _explicitIoPending = true;
        try { return await command(); }
        catch (Exception ex)
        {
            _faults.Fatal("PROJECT", "The project operation could not finish. Your edits remain open.", ex);
            return false;
        }
        finally { _explicitIoPending = false; }
    }

    private Task<T> EnqueueIo<T>(Func<T> work)
    {
        Task previous = _ioTail;
        Task<T> next = Task.Run(async () =>
        {
            try { await previous.ConfigureAwait(false); }
            catch (Exception ex) { RuntimeLog.Swallowed(ex); }
            return work();
        });
        _ioTail = next;
        return next;
    }

    private string SuggestFileName()
    {
        string? video = _viewModel.LoadedVideoPath;
        string stem = string.IsNullOrWhiteSpace(video) ? "Untitled" : Path.GetFileNameWithoutExtension(video);
        return stem + ProjectDocument.FileExtension;
    }

    public const string HistoryFingerprintTag = "QAFIX_04";

    internal static string HistoryFingerprint(ProjectDocument document)
    {
        JsonObject written = ProjectSerializer.Write(ProjectSerializer.Read(ProjectSerializer.Write(document), out _) ?? document);
        written.Remove("modified_utc");
        written.Remove("created_utc");
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(written.ToJsonString()));
        return "v2|" + Convert.ToHexString(hash);
    }

    private ProjectMask? ReadLiveMaskSafely()
        => _faults.GuardValue<ProjectMask?>(
            "PROJECT",
            "The HUD mask could not be read, so this save will not record which mask you were using. "
          + "Your edit is saved and export still works — reopening will just use whichever mask is active then.",
            _readLiveMask,
            fallback: null);

    private ProjectMerge? ReadMergeQueueSafely()
        => _faults.GuardValue<ProjectMerge?>(
            "PROJECT",
            "The merge queue could not be read, so this save will not record the clips you queued. "
          + "Everything else in the project is saved.",
            _readMergeQueue,
            fallback: null);

    private (int Width, int Height, double Fps) ProbeMetricsSafely()
        => _faults.GuardValue("PROJECT",
            "The video's size and frame rate could not be read, so they were left out of the saved project.",
            _probeVideoMetrics,
            (0, 0, 0.0),
            FaultTier.Recoverable);

    private void Raise() => StateChanged?.Invoke(this, EventArgs.Empty);
}
