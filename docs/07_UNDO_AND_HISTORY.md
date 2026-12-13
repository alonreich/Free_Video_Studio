# SPECIFICATION 07: UNDO, REDO & EDIT HISTORY

## Code Mini-Map: Bound Source Files & Symbols
| Source File Path | Key Classes, Records & Controls | Core Bound Methods, Properties & Symbols | Subsystem Domain Role |
| :--- | :--- | :--- | :--- |
| `src/FreeVideoStudio.App/GranularSpeedEditorWindow.Memes.cs` | `GranularSpeedEditorWindow` | EditMemeAsync, CreateMemePickerContext | MEMELANDING_01 preview without mutation, atomic confirmed anchor/settings change. **⚠ CO-GOVERNED BY: 01, 03, 04** |
| `src/FreeVideoStudio.Core/Undo/UndoStack.cs` | `UndoStack<T>`, `UndoEntry<T>` | `Apply`, `Undo`, `Redo`, `Reset`, `Restore`, `ReplaceCurrent`, `EndGesture`, `TouchGesture`, `NextUndoLabel`, `NextRedoLabel`, `DefaultMaxDepth`, `GestureIdleMs`, `GestureIdle` | Application-wide history |
| ⚠ `src/FreeVideoStudio.Core/Project/ProjectDocument.cs` | `ProjectDocument` | immutable state carried by the stack | CO-GOVERNED by `06_PROJECT_DOCUMENT_MODEL.md` |
| ⚠ `src/FreeVideoStudio.App/GranularSpeedEditorWindow.axaml.cs` | `PushUndo` / `EndUndoGesture` call sites, `ClearUndoHistory("changes applied")` | the ORIGIN of U1–U4; migrated onto `UndoStack<T>` (UNDO_26) | CO-GOVERNED by `01`, `04`, `05` |
| ⚠ `src/FreeVideoStudio.App/GranularSpeedEditorWindow.History.cs` | `GranularSpeedEditorWindow` (Partial) | `PushUndo`, `PerformUndo`, `PerformRedo`, `RefreshAfterRestore`, `ClearUndoHistory`, `ParkHistoryForReopen`, `AdoptParkedHistory`; snapshot/restore live in `src/FreeVideoStudio.Core/Editing/GranularEditSession.History.cs` (`Capture`, `Checkpoint`, `ApplySnapshot`, `HistoryKey`) | CO-GOVERNED by `04` |
| ⚠ `src/FreeVideoStudio.App/GranularSpeedEditorWindow.AiZoom.cs` | `GranularSpeedEditorWindow` (Partial) | `EndAiPreviewLoop`, `BeginAiPreview`, `PrepareApplyWithAiTrackingAsync`, `AIUNDO_01` | un-checkpointed single & multi-block AI preview (`MultiBlockZoomPlan`); ACCEPT / editor APPLY checkpoints originals first (`PushUndo` once for single or batch) | CO-GOVERNED by `01`, `04` |
| `src/FreeVideoStudio.Core/Undo/GranularEditHistory.cs` | `GranularEditHistory`, `GranularEditorSnapshot`, `ParkedGranularHistory` | `Checkpoint`, `EndGesture`, `Undo`, `Redo`, `Clear`, `Park`, `BelongsTo`, `TryAdopt`, `MaxDepth = 40`, `GestureIdleMs = 700` | Granular adapter onto `UndoStack<T>` (UNDO_26) |
| `src/FreeVideoStudio.Core/Undo/CropLayoutSnapshot.cs` | `CropLayoutSnapshot`, `CropItemState`, `CropHistoryLabels` | `Create`, `ForPointerGesture` | Crop Tool history state (UNDO_27) |
| `src/FreeVideoStudio.Core/Undo/MusicWizardSnapshot.cs` | `MusicWizardSnapshot`, `HistoryShortcut`, `HistoryCommand` | `DescribeChange`, `Classify` | Music wizard history state + shared shortcut table (UNDO_28) |
| `src/FreeVideoStudio.App/CropToolWindow.History.cs` | `CropToolWindow` (Partial) | `InitializeHistory`, `Undo`, `Redo`, `StepHistory`, `PushHistory`, `RebuildLayerVisuals`, `RefreshUndoRedoButtons` | Crop Tool undo/redo — the window's half (UNDO_27, EDITSTATE_01) |
| ⚠ `src/FreeVideoStudio.Core/Editing/GranularEditSession*.cs` | `GranularEditSession`, `GranularHistoryParking`, `GranularRestoreStep`, `EditOutcome` | `Capture`, `ApplySnapshot`, `Checkpoint`, `Checkpointed`, `EndGesture`, `Undo`, `Redo`, `BeginRestore`, `ClearHistory`, `AdoptParkedHistory`, `ParkHistory`, `DescribeRestore` | Granular durable edit state + history owner (EDITSTATE_01). **⚠ CO-GOVERNED BY: 01, 04, 08** |
| ⚠ `src/FreeVideoStudio.Core/Editing/CropEditSession.cs` | `CropEditSession`, `CropLayer`, `CropHudRole`, `CropSourceRect` | `History`, `Capture`, `Record`, `Step`, `ApplySnapshot`, `ResetHistory`, `IsRestoring`, `SelectedRoleKey` | Crop durable edit state + history owner (EDITSTATE_01). **⚠ CO-GOVERNED BY: 01, 04, 05** |
| `src/FreeVideoStudio.App/MusicWizardWindow.History.cs` | `MusicWizardWindow` (Partial) | `_history`, `RecordWizardEdit`, `EndWizardGesture`, `SyncWizardHistoryBaseline`, `ResetWizardHistory`, `StepWizardHistoryAsync`, `ApplyWizardSnapshotAsync` | Music wizard undo/redo (UNDO_28) |
| `src/FreeVideoStudio.Core/Undo/UndoSidecarStore.cs` | `UndoSidecarStore`, `UndoSidecar` | `Save`, `Load`, `Delete`, `PathFor`, `MaxEntries`, `SchemaVersion` | Per-machine history sidecar (UNDO_24) |
| ⚠ `src/FreeVideoStudio.App/Services/ProjectSession.cs` | `ProjectSession` | `BeginHistory`, `PushEdit`, `EndGesture`, `Undo`, `Redo`, `NextUndoLabel`, `NextRedoLabel` | CO-GOVERNED by `06`, `08` |
| ⚠ `src/FreeVideoStudio.App/MainWindow.Project.cs` | `MainWindow` (Partial) | `PushProjectEdit`, `EndProjectGesture`, `BeginProjectHistory`, `OnProjectDocumentApplied` | CO-GOVERNED by `06`, `08` |

---

## 1. Why This Domain Exists  {#UNDO-WHY}
Undo lived in exactly one window. The Granular Speed Editor's `PushUndo` was genuinely well built —
gesture coalescing, de-duplication, a ceiling enforced on push, redo invalidation. The Crop Tool,
Music Wizard, meme placement, the Video Merger and the main window had **nothing**.

And even in the editor, the forty states were discarded when the window was accepted or closed
(`04_UI_UX_AVALONIA_SPEC.md` §6 UI-GRANULAR). Noticing a mistake five seconds too late made it
permanent.

`UndoStack<T>` generalises that editor's behaviour to `ProjectDocument` so every screen inherits one
history instead of each growing its own half-version.

---

## 2. The Four Rules Are Inherited, Not Invented  {#UNDO-RULES}
These come from the editor's `PushUndo`. They were paid for in bug reports. Do not "simplify" them.

* **U1 — COALESCE A GESTURE.** A drag raises hundreds of changes. Pushes sharing a `gestureKey`
  within `GestureIdleMs = 900` collapse into the ONE state from before the gesture began, so a single
  Ctrl+Z undoes the whole drag.
  ⚠ The idle clock is refreshed **even when the push is dropped**, so the window tracks the LAST
  movement and a slow drag never splits in two. `EndGesture()` on pointer-release is what keeps two
  successive drags of the same handle separately undoable.
  ⚠ **`UNDO_26` — the window is PER INSTANCE.** `new UndoStack<T>(initial, maxDepth, gestureIdleMs)`;
  the default stays `GestureIdleMs = 900` for every existing caller. The Granular editor passes its own
  long-standing 700ms so the migration did not change how a drag feels; no editor's tuning is global.
  `TouchGesture(key)` refreshes the clock of the gesture ALREADY OPEN under that key when a push turned
  out to be a no-op (U4 returns before the bookkeeping) — it can extend a gesture, never open one.
* **U2 — CEILING ON PUSH.** `MaxDepth = 40` (the editor's `MaxUndoDepth`) is applied as the entry
  goes on, never afterwards. Trimming later leaves a window where a large snapshot is alive for
  nothing.
* **U3 — A NEW EDIT BURNS THE REDO BRANCH.** Editing after undoing makes every redo state
  unreachable. Keeping them offers a "redo" that would silently discard the edit just made.
* **U4 — NEVER PUSH A NO-OP.** Equal states mean nothing happened. Growing the stack anyway produces
  the worst undo bug there is: a Ctrl+Z that visibly does nothing, which users read as undo being
  broken and then stop trusting.
  ⚠ Checked BEFORE gesture bookkeeping, so a no-op cannot open a gesture window and swallow the
  user's next real edit.
* **`UNDO_20` — one entry point records an edit.** `MainWindow.PushProjectEdit(label, gestureKey)` → `ProjectSession.PushEdit`
  records the state AFTER the edit with the label the user reads in the undo notice; every Main App
  edit goes through it (the Video Merger's equivalent is `MERGEUNDO_01`, §7 UNDO-MIGRATION).
  `MUSICREMOVEUNDO_01`: every way of removing background music (Delete on the music block, its right-click "Remove Music", the ADD MUSIC button's right-click "Remove music", EDITDIRECT_01) goes through `MainWindow.RemoveBackgroundMusic` → `SaveRecoveryState("remove music")`, so it is one undo step, marks the project changed and refreshes recovery and the size estimate.

---

## 3. State Contract & Threading  {#UNDO-STATE}
* ⚠ **`T` MUST BE IMMUTABLE WITH VALUE EQUALITY.** The stack holds a list of states; mutable ones
  make every entry the same object and undo restores the present — the exact defect this prevents.
  A `record` of value types and immutable collections qualifies; `ProjectDocument` is built for it.
  UI controls, bitmaps, streams and IPC handles are forbidden (UI-GRANULAR's rule, generalised).
  U4 depends on `Equals` being a real state comparison — a reference-equality default silently
  disables it.
* ⚠ **LABELS NAME THE ACTION, NOT THE STATE.** "delete segment" means Ctrl+Z brings the segment
  back. Easy to get backwards; the result is an undo menu naming the wrong operation. The label is
  shown to the user — "Undo move zoom box", never a bare "Undo", because a user who cannot see what
  they are about to lose will not press the button.
* ⚠ **RE-ENTRANCY IS GUARDED.** Restoring a state must not record history. In a real UI, undo
  updates controls whose change events call `Apply`; without the `_restoring` guard the history
  grows on every Ctrl+Z and undo can never reach the beginning. **UNDO_23:** the guard spans the `Changed`
  notification (not just the state swap) in `Undo`, `Redo`, `Reset` and `Restore`; the notification is the part that
  re-enters. `UndoStackTests.RestoringDoesNotRecordHistory` guards it.
* ⚠ **NOT THREAD-SAFE, BY DESIGN.** History is UI-thread state. Locking it would invite the
  dispatcher-blocking North Star #6 forbids. Dispatcher only.
* **`Reset` is for loading a different project, not for ordinary edits.** A "cheap" reset to avoid a
  snapshot is how a user loses the ability to undo the step that mattered.

---

## 4. Persistence  {#UNDO-PERSIST}
`UndoEntries` / `RedoEntries` expose the history oldest-first, and `Restore` rebuilds it — this is
what lets undo survive a window close, a screen switch and an app restart, which §1 names as the
defect to fix. `Restore` trims from the OLDEST end, matching U2.

⚠ **HISTORY DOES NOT BELONG INSIDE THE `.fvsproj`.** It is per-machine, disposable, and would bloat
a file that is meant to be portable and shareable — sending a colleague a montage should not send
them forty snapshots of how it was made. It belongs in a sidecar keyed to the project.

**UNDO_24 — the sidecar (`UndoSidecarStore`).** Keyed by a hash of the project's full path, fingerprinted against the
document it describes, capped at `MaxEntries` on write and on restore, wired to project open and save. A history that
belongs to a different version of the project is discarded, never replayed: replaying it would walk the user into a
document that never existed on this timeline. **QAFIX_04 (2026-12-06, QA #4):** the fingerprint is `ProjectSession.HistoryFingerprint` = `v2|` + SHA-256 of the WHOLE saved document (`ProjectSerializer.Write(Read(Write(doc)))` without `created_utc` / `modified_utc`, so the saved and the re-opened document hash the same). It used to cover only the source, the marks and the list COUNTS, so a project replaced by another version with the same counts (another title, other cut times) restored the other version's undo. Sidecars written before this have the old format and are simply not restored once. Computed on the I/O queue, never on the dispatcher.

**AUTOSAVEBG_01 — sidecar writes from autosave are off the UI thread.** Autosave copies
`UndoEntries` / `RedoEntries` to arrays on the UI thread (entries are immutable, so the copy is a
snapshot) and serialises them via the `UndoSidecarStore.Save(path, fingerprint, undo, redo)`
overload on the thread pool — never the live `UndoStack`. The fingerprint is taken from the written
snapshot on the thread pool (QAFIX_04), matching the explicit-save path and the check `OpenAsync` performs.

---

## 5. Open Work  {#UNDO-TODO}
`UndoStack<T>` exists and is unit-tested (`tests/FreeVideoStudio.Core.Tests/UndoStackTests.cs`,
covering U1–U4, re-entrancy, reset and restore).

**Still not done:**

1. Undo/Redo menu labels driven by `NextUndoLabel` / `NextRedoLabel` in the main window. The
   Granular editor, the Crop Tool (button tooltips) and the Music wizard (the undo notice) already
   do this.

---

## 6. Edit-State Equality & Gesture Keys (UNDOEQ_01 / UNDOEQ_02)  {#UNDO-EQUALITY}
* **UNDOEQ_01:** `ProjectDocument` overrides `Equals`/`GetHashCode`. Lists are compared element-wise, the mask by `ProfileName`+`Fingerprint`, and `Merge` element-wise. `CreatedUtc`, `ModifiedUtc`, `Title` and `UnknownFields` are excluded. The compiler default compared the per-capture arrays BY REFERENCE and included `UtcNow` stamps, so U4 never fired in production.
* **UNDOEQ_02:** `SaveRecoveryState(label:, gestureKey:)`. Continuous controls pass a key (`speed-dial`, `quality-dial`, `music-nudge`) and call `EndProjectGesture()` on `ValueChangeCompleted`. Every call site names its action.
* Tests: `ProjectDocumentTests.UndoEq_*`.

### Voice-over timing changes  {#UNDO-VOICE-TIMING}
`MainWindow.VoiceTiming.cs` also follows 02 AUD-VOICEOVER. `VOTIMING_01`: a 350 ms debounce groups timing gestures before the decision. Cancel restores timing and the no-op rule avoids a spurious undo step; Keep commits timing and review flags together. Every take participates in `ProjectAudio` equality. Undo and reapply preserve previously applied WAVs.

---

## 7. Mission 8 — Every Editor On The Shared Stack (UNDO_26 / UNDO_27 / UNDO_28)  {#UNDO-MIGRATION}
The editorial voice-window flag participates in caption-line equality and follows the immutable caption in review, KEEP, undo and redo.
There is ONE history engine: `UndoStack<T>`. No window owns a private stack, coalescer or ceiling.
Every snapshot type lives in **Core** (`src/FreeVideoStudio.Core/Undo/`), which does not reference
Avalonia — so a snapshot *cannot* hold a `Control`, `Canvas`, `Bitmap`, `PointerEventArgs`, native
handle, network request, AI `Task` or preview/cache resource. `SharedHistoryMigrationTests` checks the
types by reflection as well.

| Editor | State `T` | Labels | Gestures |
| :--- | :--- | :--- | :--- |
| Granular | `GranularEditorSnapshot` (segments, cuts, memes, base speed, freeze, captions; selection carried, NOT compared) | the call sites' own (`add segment`, `change speed`, `move meme`, `delete parts`, `edit caption`, `delete caption`, `move caption`…) | every existing coalesce key; **700ms** window; `EndUndoGesture` on release |
| Crop Tool | `CropLayoutSnapshot` (committed crops + layout; `DisplayName` carried, not compared) | `CropHistoryLabels`: `move crop`, `resize HUD`, `add HUD element`, `delete HUD element`, `change layer order` | a pointer drag/resize is recorded ONCE, on release, only if it changed something |
| Music wizard | `MusicWizardSnapshot` (first song, the song list in order, song start, every song's chosen part as in/out pairs — `Trims`, MUSICWIN_01 — video/music balance, ducking, smooth blend, loop) | `MusicWizardSnapshot.DescribeChange` (`choose song`, `move song start`, `add song(s)`, `remove song`, `reorder songs`, `trim song`, `change music balance`…) | fader sweeps, wheel spins, START/END drags and keyboard nudges coalesce (900ms default); pointer release ends them. Three-step wizard (MUSICWIZ3_01): browsing and moving the listening point are never edits; MARK START / MARK END / END WITH THE VIDEO / RESET / NEXT → on the starting point are one edit each, and the ↶ UNDO / ↷ REDO buttons on that screen step this same history (PARTCUT_01); the list is ordered by occurrence, so a repeated song restores with each copy's own part |

* **Granular call convention (UNDO_26).** The editor's ~40 call sites record the state BEFORE a change
  (`PushUndo` at the top of a handler); `UndoStack.Apply` takes the state AFTER. `GranularEditHistory`
  translates once instead of rewriting forty handlers: `Checkpoint(before)` leaves the action PENDING and
  it is committed (`Apply(after, label, key)`) at the next sighting of the live state — the next
  checkpoint, a pointer release, an undo, a redo or parking. U4 became exact: an action that changed
  nothing records nothing (the old stack stored its before-state anyway → a Ctrl+Z that did nothing).
* **Magic Wand (UNDO_27).** Scanning, AI/local candidate publication and browsing candidates are NOT
  history — none of it is in `CropLayoutSnapshot`, and `CropToolWindow.MagicWand.cs` never touches
  `_history`. Committing a candidate (`AddCurrentSelection`) is exactly one step.
* **Shortcuts (UNDO_28).** `HistoryShortcut.Classify`: Ctrl+Z undo; Ctrl+Y, Ctrl+Shift+Z (and
  Ctrl+Shift+Y) redo. A focused text input (`KeyboardFocusPolicy.IsTextInputFocused`) returns `None`
  and the key is NOT handled, so the text box keeps its own undo. The Granular editor's own handler
  (Ctrl+Z / Ctrl+Y, always handled) is unchanged.
* **Restore never records itself.** `UndoStack`'s re-entrancy guard plus each owner's own flag
  (`GranularEditSession.BeginRestore` / `CropEditSession.IsRestoring` — EDITSTATE_01 — and the Music
  wizard's `_restoringHistory`); after re-reading, `ReplaceCurrent` (never `Apply`) so normalisation
  cannot burn the redo branch. The Crop Tool's window rebuild runs INSIDE the guard
  (`CropEditSession.Step(undo, rebuild)`), before the re-read.

* **MERGEUNDO_01 — Video Merger undo/redo over the edit list.** `VideoMergerWindow.History.cs` keeps one `UndoStack<MergeEdl>` (U1–U4) storing `MergerSession.UserEdit(edl)` (analysis fields stripped, so a finished background probe is never a step). `MergerSession.DescribeChange` labels each step and gives gesture keys (`speed`, `thumb`) so a wheel sweep or marker drag is ONE step. Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z (not while a TextBox has focus or a MERGE runs). Undo/redo and session restore share `ApplyEdlStateAsync`, which reorders the queue in place (`MergerSession.SyncQueue`, never Clear) and re-derives music from its clip anchors; `UndoStack.ReplaceCurrent` absorbs the re-capture right after an undo so normalisation can never burn the redo branch.
* **MEMEFLOW_01 / MEMELANDING_01 (2026-11-25):** main-screen Add uses ordinary placements and one project edit. In the Speed Editor, changing Start/Here/End, mode, part and sound in one popup commits one `UpdateMeme` checkpoint; pre-Add landing resolution/result rendering never checkpoints. The retired hidden main-screen meme toggle no longer records a second edit while an accepted legacy editor session is migrated.
* **MEMEMODE_01 — every meme property change is undoable.** Mode, corner, size and sound are fields of `MemePlacement` / `EdlMeme`, so the Speed Editor snapshot, `ProjectDocument` and `MergeEdl` equality all see them (U4). The editor pushes `"change meme"` once per popup confirmation; the Main App records the returned memes with `PushProjectEdit` and the Merger with `RecordHistory` (`MemePresentationModeTests.EveryPropertyChange_IsAnUndoableStep`).

### 7.1 Granular APPLY / Reopen Policy  {#UNDO-GRANULAR-APPLY}
* ⚠ **THE APPLY BOUNDARY IS KEPT.** `ClearUndoHistory("changes applied")` still runs on ACCEPT. History
  could survive APPLY only if every snapshot were provably the exact accepted revision the Main App now
  holds — and the Main App rewrites what it receives (cut normalisation, trim offsets, meme re-timing),
  so that cannot be proven. Correctness beats deeper undo history; the Main App's own history
  (`PROJSESSION`) records the APPLY as one step.
* **UNDO_25 park/reopen is kept, and tightened.** Why parking exists: snapshots are plain data (U1), so closing the editor
  must not destroy the user's speed ramps; restoring into a DIFFERENT clip would apply segment boundaries measured against
  another video's duration. A parked history (`ParkedGranularHistory`) records the
  clip key, the state its session OPENED on (`Baseline`) and the state it closed on (`Final`). It is
  replayed only when the reopening editor is for the same clip AND opens on exactly `Baseline` or
  `Final` (`GranularEditHistory.BelongsTo`). A different clip, a different project using the same
  file, or any APPLY / main-window edit since, opens on another state: the history is discarded, never
  replayed. Merge mode (`edl://`) has no clip identity and never parks.
* **`AIUNDO_01` — previews are not edits; the commit checkpoints the ORIGINAL.** AI SMART ZOOM's loop
  preview (and its "Re-frame") writes the candidate block into the session WITHOUT a checkpoint so
  DISCARD can drop it silently. Because `Checkpoint` records the state BEFORE a change (UNDO_01),
  ACCEPT must put the original block back, call `PushUndo("apply AI smart zoom")`, and only then write
  the candidate. Checkpointing with the candidate already in place recorded the AI zoom as the
  "before" state and Ctrl+Z could never remove it. Batch AI Smart Zoom (`_aiBatchPreview`,
  `MultiBlockZoomPlan`, `AIMULTIBLOCK_01`) follows the exact same invariant: DISCARD restores all
  touched blocks via `MultiBlockZoomPlan.RestoreOriginals`, whereas ACCEPT restores originals first,
  calls `PushUndo("apply AI smart zoom to multiple blocks")`, and then applies
  `MultiBlockZoomPlan.ApplyCandidates` as a single atomic undo step; clicking editor APPLY during an
  unapplied AI preview commits it automatically (`PrepareApplyWithAiTrackingAsync`). Any future
  preview-then-accept flow follows the same order. (`GranularSpeedEditorWindow.AiZoom.cs`
  `EndAiPreviewLoop`; `AiZoomReviewTests.AcceptingAnAiZoom_CheckpointsTheOriginalBlock`.)
* **AI Live Commentary Captions follows the exact same `AIUNDO_01` invariant:** generating commentary
  previews candidate captions directly in libmpv (`AddSubtitlesAsync`) without a checkpoint. On ACCEPT,
  original caption track is restored first, `PushUndo("apply AI commentary captions")` is called, and only
  then is the candidate committed, guaranteeing Ctrl+Z cleanly restores previous caption state.
  **Check & edit lines (`AICAPTIONREVIEW_01`, 2026-12-08):** edits in the review list change only the
  candidate (`ReviewPreview`) and keep their own list-only undo (`AiCaptionReviewWindow` stack); nothing
  reaches the editor's stack until KEEP, which goes through the same ACCEPT path, so ONE Ctrl+Z removes the
  AI captions together with every review edit. Throw away = DISCARD (no checkpoint; it asks first, 10 SYS-AIAUDIT16).
  While the list is open, timeline-lane edits change the candidate too (no editor checkpoint) and arrive in the
  list as one list undo step each. The AI voice volume slider on kept captions is one coalesced checkpoint per drag
  (`VoiceVolumeUndoKey`).
  Direct cue manipulation (move, resize, edit, delete, single-line regenerate) pushes undo checkpoints
  with distinct labels ("move caption", "edit caption", "delete caption", "regenerate caption line").
## 8. EDITSTATE_01 — Who Owns The State The History Snapshots  {#UNDO-EDITSTATE}
The history was already shared (§7); the STATE it snapshots still lived in window fields beside
canvases and timers. It now lives in Core, in types that cannot reference Avalonia:

| Editor | State owner | History it owns | The window keeps |
| :--- | :--- | :--- | :--- |
| Granular | `Core/Editing/GranularEditSession` (segments, cuts, memes in both presentation modes, base speed, freeze, zoom on each segment, captions `CaptionTrack`, selection, MARK START/END, dirty, results, recovery values via `GranularRecoveryCodec`) | `GranularEditHistory` (UNDO_26), the parking slot (`GranularHistoryParking`, UNDO_25) | canvases, drags, pointer capture, timers, mpv, filmstrip, timeline CACHES, the AI tracking preview, captions lane |
| Crop Tool | `Core/Editing/CropEditSession` (layers = `CropLayer`, layer order, selection by role KEY, tombstones, active profile + name rules, element catalogue, capture resolution, dirty; config values via `CropProfileCodec`) | `UndoStack<CropLayoutSnapshot>` (UNDO_27) | element visuals, adorners, handles, hit testing, frozen-frame zoom, the Magic Wand's scan/AI request/candidates |

* **Calling convention is unchanged.** Window gesture handlers still `PushUndo` / `PushHistory` with
  their own labels and coalesce keys; session COMMANDS (`AddPendingSegment`, `DeleteRange`,
  `AddMeme`, `MoveMemeTo`, `AddLayer`…) checkpoint themselves. Granular checkpoints of either origin
  raise `GranularEditSession.Checkpointed`, which is where the window refreshes its buttons and arms
  RECOVERY_03 — exactly where the old `PushUndo` did.
* **Snapshots stay the §7 types.** `CropLayer.ToState()` projects the mutable layer onto the immutable
  `CropItemState`; no second snapshot model exists.
* **Crop selection is identity.** `SelectedRoleKey` survives a restore that rebuilds every layer object
  when that element still exists; the window still clears it after Undo/Redo, as it always did.
* Tests: `GranularEditSessionTests`, `CropEditSessionTests` (Core), `EditStateExtractionTests` (App).

PROJECTIO_01: project save/open sidecars share the ordered background I/O queue. History branches are copied on the dispatcher before enqueueing; the saved fingerprint uses the metadata of the actual saved document. Delayed I/O never enumerates a live undo stack. Regression coverage: `tests/FreeVideoStudio.App.Tests/AutosaveBackgroundTests.cs`.

CAPTIONUNDO_01 / GESTUREDIRTY_01 (2026-11-22): `ProjectDocument.Equals` compares `Captions`, the freeze frame and the overlay text, so a caption-only apply is its own undo step and undoing an earlier edit no longer drops captions added after it. `ProjectSession.PushEdit` marks the project dirty and bumps the edit generation whenever `UndoStack.Current` changed, including a coalesced gesture step (which `Apply` reports as `false`); an autosave that lands mid-drag therefore no longer clears the unsaved state while the final value is unwritten.
