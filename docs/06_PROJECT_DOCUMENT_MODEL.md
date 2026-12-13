# SPECIFICATION 06: PROJECT DOCUMENT MODEL & SAVEABLE WORK

## Code Mini-Map: Bound Source Files & Symbols
| Source File Path | Key Classes, Records & Controls | Core Bound Methods, Properties & Symbols | Subsystem Domain Role |
| :--- | :--- | :--- | :--- |
| `src/FreeVideoStudio.Core/Project/ProjectDocument.cs` | `ProjectDocument`, `SourceClip`, `ProjectAudio`, `ProjectExport`, `SourceIntegrity` | `SchemaVersion`, `MinimumReadableSchemaVersion`, `BuildTimeline`, `CheckSource`, `EffectiveDurationMs`, `UnknownFields` | The saveable document |
| `src/FreeVideoStudio.Core/Project/ProjectSerializer.cs` | `ProjectSerializer` | `Write`, `Read`, `KnownKeys`, `ProjectSerializer` | AOT-safe JSON mapping |
| `src/FreeVideoStudio.Core/Project/ProjectStore.cs` | `ProjectStore`, `ProjectIoResult` | `Save`, `Load`, `NormalizeExtension`, `BackupSuffix` | Disk persistence |
| `src/FreeVideoStudio.Core/Project/RecentProjects.cs` | `RecentProjects`, `RecentProject` | `Read`, `Touch`, `Prune`, `MaxEntries` | Recent list |
| ⚠ `src/FreeVideoStudio.Core/Media/OutputTimeline.cs` | `OutputTimeline` | `Create`, `Chunk`, `Cut`, `Insertion` | CO-GOVERNED by `01_TIMELINE_COORDINATE_MATH.md` |
| ⚠ `src/FreeVideoStudio.Core/Infrastructure/AtomicJsonFile.cs` | `AtomicJsonFile` | `ReadObject`, `WriteObject` | CO-GOVERNED by `05_SYSTEM_LIFECYCLE_STORAGE.md` |
| ⚠ `src/FreeVideoStudio.Core/Media/MergeEdl.cs` | `MergeEdl`, `EdlClip`, `EdlAnchor` | `ToJson`, `FromJson`, `MergeEdlJsonContext` | CO-GOVERNED by `01_TIMELINE_COORDINATE_MATH.md` |
| ⚠ `src/FreeVideoStudio.App/VideoMergerWindow.History.cs` | `VideoMergerWindow` (Partial) | `_history`, `RecordHistory`, `StepHistoryAsync`, `ApplyEdlStateAsync`, `ResetHistory` | CO-GOVERNED by `01_TIMELINE_COORDINATE_MATH.md` |
| ⚠ `src/FreeVideoStudio.App/Services/ProjectSession.cs` | `ProjectSession` | `Capture`, `SaveAsync`, `SaveAsAsync`, `OpenAsync`, `AutosaveTick`, `ConfirmDiscardAsync`, `IsDirty`, `PushEdit` | CO-GOVERNED by `07_UNDO_AND_HISTORY.md`, `08_APPLICATION_COMPOSITION.md` |
| ⚠ `src/FreeVideoStudio.App/MainWindow.Project.cs` | `MainWindow` (Partial) | `RefreshProjectTitle`, `OnProjectDocumentApplied`, `BeginProjectHistory`, `PushProjectEdit` | CO-GOVERNED by `07_UNDO_AND_HISTORY.md`, `08_APPLICATION_COMPOSITION.md` |
| `src/FreeVideoStudio.Core/Abstractions/IProjectStore.cs` | `IProjectStore`, `FileProjectStore` | `Save`, `Load`, `NormalizeExtension` | Store seam; forwards to `ProjectStore` |
| `src/FreeVideoStudio.Core/Project/MemePresentationJson.cs` | `MemePresentationJson` | `Write`, `Apply`, `KeyMode`, `KeyCorner`, `KeySize`, `KeySound`, `KeyClipIn`, `KeyPosX`, `KeyPosY`, `KeyAnimation`, `KeyTransition` | MEMEMODE_01 — the one JSON mapping of a meme's presentation (project, recovery, editor session); MEMEAUDIT_01 added the optional `clipIn`, `posX`, `posY`, `animation`, `transition` keys (missing = 0 / −1 / −1 / none / cut) |
| `src/FreeVideoStudio.Core/Media/CaptionTrackJson.cs` | `CaptionTrackJson` | `Write`, `Read` | CAPTIONS_01 — Reflection-free NativeAOT JSON serialization of CaptionTrack, lines, words and the optional VOICEGAP_01 line flag |
| `src/FreeVideoStudio.Core/Infrastructure/AotJson.cs` | `AotJson` | `AddNode` | Reflection-free `JsonArray` append (AOTSAFETY_02) |
| `src/FreeVideoStudio.App/FreeVideoStudio.App.csproj` | build configuration | `AOTSAFETY_01`, `SuppressTrimAnalysisWarnings`, `SuppressAotAnalysisWarnings` | Publish-time safety analysis |

---

## 1. Why This Domain Exists  {#PROJ-WHY}
Until this specification the application could not save work. The only state that reached disk was
`recovery_v2.json`, which answers *"the app died, what was on screen?"* — a crash artefact, not a
document. Closing the app deliberately destroyed the session: an hour of markers, cuts, speed ramps,
zooms and meme placements lived only in the live window.

A `.fvsproj` file is the user's work. It is the one artefact in this product whose loss cannot be
regenerated from anything else, which is why the rules below are stricter than elsewhere.

---

## 2. The Document Is The Inputs, Never The Outputs  {#PROJ-INPUTS}
`ProjectDocument` stores exactly the input surface of `OutputTimeline.Create` plus the settings that
decide how those chunks render. Nothing derived is ever written to the file.

* **PROJ_01 — Completeness test.** `BuildTimeline()` reconstructs the authoritative timeline from
  the document alone. If a field is needed to rebuild the finished video and is not in the document,
  that is a silent data-loss bug; if a field is not needed, it does not belong.
* ⚠ **NORTH STAR #2 APPLIES.** No cached `TotalOutputSeconds`. Storing a derived duration creates a
  second answer to "how long is the video", which goes stale the moment the maths is corrected in a
  later build — and is then believed over the real model. `SourceClip.DurationMs` is the one measured
  value stored, and it is a property of the FILE, not of the edit.
* ⚠ **NORTH STAR #3 APPLIES.** `ProjectAudio.MusicVolume` and `VideoVolume` are EXPORT mix levels and
  belong in the document. The master PREVIEW volume is a property of this machine's playback session
  and must never be stored — saving it would carry one machine's monitoring level into another
  machine's export, exactly the coupling that invariant forbids.
* **PROJ_04 — One way in.** `BuildTimeline()` is the only sanctioned route from a loaded project to a
  timeline. A screen that re-derives chunks from its own copies of these lists re-introduces the
  duplicated-maths defect `OutputTimeline`'s own header documents.

---

## 3. Schema Versioning & The Amputation Rule  {#PROJ-SCHEMA}
* `VOICEGAP_01` adds optional line boolean `limitVoiceToLine` to project, recovery and Merger EDL captions. True identifies a newly placed editorial window. Missing or false retains the existing voice budget for older and manually added lines. Equality, hashing and undo include the flag. Like the additive commentary profile, an older writer can drop the nested field on re-save.
* **AICOMMPROFILE_01 (2026-12-08, no schema bump):** the captions object may carry `profile` (`Fortnite` | `OtherGame` | `Everyday`, `CaptionTrack.Profile` via `CaptionTrackJson`; the Merger EDL's captions carry it too). Missing or unknown = no saved profile; the AI Captions window then opens on the last profile picked (`AppSettings.AiCommentaryLastProfile`), else Other game — this is how older projects get their first choice. No bump: the key sits inside the captions object, so an older build drops it on save, and the project then simply falls back the same way (no captions are lost). It is part of `CaptionTrack` equality, so a change is undoable and marks the project unsaved.
* **PROJTHUMBFADE_01 (2026-12-06, QA #2, no schema bump):** root keys `thumbnail` (`{time_ms}`, `ProjectDocument.ThumbnailMs`, −1 / missing = no cover chosen), `fades` (bool, `EnableFade`; missing = keep the editor's current choice) and `audio_track` (the chosen sound track, `SourceClip.AudioTrack`, 02 AUD-LAYOUT AUDIOTRACK_01; missing = the player's default). `Capture` / `Apply` carry them and `Equals` compares the cover and the fade choice, so they are undoable and mark the project unsaved. Before, a reopened project lost its chosen cover frame and its fade choice. Root keys, so older readers keep them (PROJ_03).
* **HUDELEMENTS_01 (2026-11-28, no schema bump):** root key `hud_toggles` (`{element key: bool}`, `ProjectDocument.HudToggles`) stores which mask overlay parts this video shows. Missing = the Settings start state of each element (04 UI-GRANULAR). Older readers keep the unknown root key (PROJ_03). Compared case-insensitively in `Equals`, so a flip is undoable and marks the project unsaved.
* **MEMEFLOW_01 (2026-11-25, no schema bump):** the main Add meme button creates ordinary meme placements, using the existing collection and `MemePresentationJson` fields for anchor, part, mode, size/position, sound, music and effects. It records one project edit and uses normal recovery persistence. Older single-file start/end keys remain readable; accepting their Speed Editor session carries the legacy meme into the ordinary collection and clears the retired panel state. Picker mode defaults belong to machine UI preferences, not the project; candidate result videos and pre-Add landing notices are transient (04 UI-MEMEFLOW, 05 SYS-STORAGE-TABLE, 07 UNDO-MIGRATION).
* **PROJMUSIC_01 — schema 9 (2026-11-20):** `ProjectAudio.MusicSongs` is the ordered list of music occurrences (`ProjectMusicSong(Path, FullSec, InSec, OutSec, UserTrimmed)`, JSON `audio.music_songs[]`), so the same song may appear several times, each with its own part; plus `MusicTimelineStartSec` / `MusicTimelineEndSec` / `MusicLoop` / `MusicCarving`. `ProjectSession` writes them from the music result and, when the list is not empty, rebuilds the whole `MusicWizardResult` on open (`MusicResultFromProject`). Missing keys read as before (empty list, carving = the old `sidechain_ducking`). Bumped because the keys live inside `audio`, where a v8 reader keeps no unknown keys and would silently drop every song but the first on save. Equality is elementwise so an unchanged list is a no-op in undo.
* **PROJFREEZE_01 (2026-11-22, no schema bump):** the main-screen freeze frame and the portrait overlay text are part of the edit, so they are stored as root keys `freeze` (`time_ms`, -1 = none; `duration_s`) and `overlay_text`. Older readers keep unknown ROOT keys (PROJ_03), so no bump is needed; missing keys read as no freeze and no text. `ProjectSession.Capture` / `Apply` carry them and `ProjectDocument.Equals` compares them (with `Captions`, CAPTIONUNDO_01), so they are undoable and mark the project unsaved. **LEGACYMUSIC_01 / UNDOMUSIC_01:** `Apply` sets the music result from the document every time: the song list (schema 9), else the single legacy `music_path` (`LegacyMusicResult`, start point, volumes, ducking), else no music, so undoing "add music" also removes it from the export and an older project never keeps the previous session's song.
* **VOLEVEL_01 — schema 8:** each voice take stores optional `gain` (linear 0–1.5; missing/null = 1). `VoiceOverTakeJson` is shared by project and main-session recovery serialization. Gain participates in take equality, project dirty state and undo/redo. Old projects retain 100%; older writers cannot read schema 8 and silently discard nested gain. WAV samples are unchanged; gain is applied once on playback/export.
* **MEMEAUDIT_01 — schema 7:** each meme object may carry `clipIn` (seconds into the file), `posX` / `posY` (dragged corner position, −1 = in its corner), `animation` (`none` | `fade` | `slide`) and `transition` (`cut` | `fade` | `zoom`), via `MemePresentationJson`. Missing keys read as the old behaviour. Bumped for the same reason as schema 4: the keys live inside a meme object, so a v6 reader would play a trimmed meme in full and drop them on save.
* **CAPTIONS_01 — schema 6:** added `Captions` (`CaptionTrack?`), storing AI Live Commentary Captions lines, words, styling, tone, and placement. Serialized reflection-free via `CaptionTrackJson`. Legacy schema 1-5 documents roundtrip with `Captions = null`. Unrecognized future fields are preserved via the Amputation Rule.
* **VOTIMING_01 — schema 5:** narration is now an ordered set of takes, with source anchor, output offset, actual duration, recorded source end, timing signature and review flag. `ProjectAudio` also stores both protection choices. The legacy single-file fields remain readable. The bump prevents schema 4 readers from silently reducing multiple takes to the legacy first file and dropping nested timing metadata on save. Collection equality is elementwise so unchanged captures remain no-ops in undo.
* **MEMEMODE_01 — schema 4:** every meme object carries `mode` (`inline` | `corner`), `corner` (`top_left` | `top_right` | `bottom_left` | `bottom_right`), `size` (`small` | `medium` | `large`) and `sound` (bool) via `MemePresentationJson`; all optional on read, so schema 1–3 memes read as full screen, bottom right, medium, with sound. Bumped because the keys live INSIDE a meme object, where a v3 reader keeps no unknown keys (it would show a corner overlay full screen and drop the keys on save). Recovery (RECOVERYDOC_01), the editor session JSON and the Merger `EdlMeme` (EDLNULL_01) use the same mapping; equality (UNDOEQ_01) covers them.
* **PROJ_12 — schema 3:** `ProjectMerge.Edl` is the `MergeEdl` (MERGEEDL_01: windows in source µs, per-clip speed/zoom, freezes, memes, thumbnail, music, scraper, base speed) under `merge.edl` in the EDL's own source-generated JSON; `merge.clips` is still written. A valid `edl` wins; a missing or corrupt one leaves `Edl` null and `ToEdl()` migrates `clips` (no effects, deterministic clip ids). Bumped because a v2 reader keeps unknown keys only at the ROOT and would silently drop `merge.edl`; refusing the file is safer than losing effects.
* **PROJ_11 — schema 2: the HUD mask and the merge queue are in the document.** `ProjectMask` stores the profile name, the resolved config AND a content fingerprint (a profile is editable in place, so the name is not enough). Reopening with a different or edited mask raises a **Degraded** fault naming what changed; it never silently switches the machine's profile back (that trades a silent wrong render for a silent wrong setting). `ProjectMerge` records the ordered clips (`ToolNavigator` holds them between windows); it is the document's route out of being single-source.
* **PROJ_02 — Two numbers.** `SchemaVersion` is what this build WRITES. `MinimumReadableSchemaVersion`
  is the oldest it can still READ. Bump `SchemaVersion` only when the MEANING of an existing field
  changes; adding a new optional field needs no bump, because the reader tolerates missing keys.
* **A file from the future is refused, in words.** A schema above `SchemaVersion` is rejected with a
  message naming both numbers and telling the user to update. Reading it on a best-effort basis would
  reinterpret fields whose meaning changed and hand back a montage they did not author.
* **PROJ_03 — THE AMPUTATION RULE (non-negotiable).** Unrecognised top-level keys are captured into
  `ProjectDocument.UnknownFields` and written back out verbatim. Without this, opening a v2 file in a
  v1 build and saving it silently deletes every v2 field. The user performed one ordinary
  open-and-save and lost work the newer build could have read. Unknown keys are emitted FIRST on
  write so a known key always wins a collision. **QAFIX_07 (2026-12-06, QA #7):** this holds through the EDITOR too: `ProjectSession` keeps the opened document's `UnknownFields` (and `CreatedUtc`) and every `Capture` carries them, so open → edit → Save keeps them. Before, only a direct `ProjectStore` round trip did; the editor's save dropped them. A new video (`BeginHistory`) starts without them.
* **The reader is forgiving; the writer is explicit.** Every `Read*` helper absorbs a missing key, an
  explicit null and a wrong JSON type. Hand-edited and half-written files exist, and an exception
  thrown from deep inside a load is indistinguishable, to the user, from the app losing their work.
  A project that opens with one setting reset is worth infinitely more than a project that refuses
  to open. Malformed list entries (a meme with no path or no id, a cut with no end) are dropped, not
  carried as half-placements the user cannot see or delete.
* **PROJREPAIR_01 / SPEEDRULES_01 — one repair pass at the boundary (2026-11-29).** `ProjectSerializer.Read` returns `ProjectDocumentRepair.Normalize(doc)`: segments with non-finite or inverted times, negative or non-finite speeds are dropped; speeds are clamped to `PlaybackSpeed` (0 = freeze, otherwise 0.1–4.0); zoom boxes without a positive size are cleared; inverted cuts are dropped; base and merge speed are clamped. What changed is listed in `ProjectDocument.LoadRepairs` (never written, not part of `Equals`) and `ProjectSession` shows it as one Degraded notice. Consumers use `PlaybackSpeed` instead of private thresholds.

---

## 4. No Reflection. Ever.  {#PROJ-AOT}
* **PROJ_02 — Hand-written mapping is mandatory.** The product ships NativeAOT with `TrimMode=full`.
  Reflection-based `System.Text.Json` compiles, passes in Debug, and throws `NotSupportedException`
  only in the published .exe on the user's machine. `ProjectSerializer` touches nothing but
  `JsonNode` / `JsonObject`. Source-generated `JsonSerializerContext` (as `Ipc/IpcProtocol.cs` uses)
  is the only acceptable alternative. `JsonSerializer.Serialize(document)` is forbidden here.
* **AOTSAFETY_01 — The analysers stay on.** `SuppressTrimAnalysisWarnings` and
  `SuppressAotAnalysisWarnings` are `false` in `FreeVideoStudio.App.csproj`, and `IL2104` is
  no longer in `NoWarn`. Setting them back to `true` does not make the app AOT-safe; it makes the app
  silent about not being AOT-safe. These are warnings, not errors — the build still succeeds. Each
  one is fixed or annotated at the call site with a reason. `IlcTrimMetadata` is a separate
  size/behaviour switch, is unrelated, and stays `false`.

### What the analysers caught the moment they were switched back on
Every item below is a REAL finding that was invisible while the suppressions were `true`. None was
fixed by muting it again — the rule is fix, or annotate one statement with a reason.

* **AOTSAFETY_02 — `JsonArray.Add<T>(T)` (13 call sites).** The generic overload carries
  `RequiresUnreferencedCode`/`RequiresDynamicCode` because `T` could be an arbitrary POCO. Passing a
  `JsonNode` never reflects, but C# picks the generic anyway: `JsonArray` implements
  `ICollection<JsonNode?>.Add` EXPLICITLY, so the safe non-generic overload is invisible on the type.
  `Infrastructure/AotJson.AddNode` casts to the interface and binds to the unannotated method.
  ⚠ Use `AddNode`, never a `#pragma`: the extension makes the safety PROVABLE, where a suppression
  merely asserts it and goes on hiding the next call — possibly one that really does pass a POCO.
* **`Marshal.SizeOf(Type)`** in `HardwareTelemetrySampler.GetMemUsage` — a separate fix, not the
  `AOTSAFETY_03` tag: that tag's sentinel (`build/sentinels.txt`) is the release analyser policy in
  `FreeVideoStudio.App.csproj` (§10), even though this call site's code comment reuses the
  label. Asks the runtime to build marshalling code for a reflectively-known type, which does not exist after AOT
  compilation. `Marshal.SizeOf<T>()` is computed at compile time and yields the identical size.
* **AOTSAFETY_04 — `SettingsManager.Save` was on the reflection path.** It already had a
  source-generated `SettingsJsonContext` AND assigned it as `TypeInfoResolver`, yet still called
  `JsonSerializer.Serialize<TValue>(TValue, JsonSerializerOptions)` — an overload that stays
  annotated regardless of the resolver, because it cannot prove which resolver arrives at run time.
  Now passes the generated `JsonTypeInfo` directly (`IndentedContext.AppSettings`), cached in a
  static because a context allocates a full options graph and `Save()` runs on every change.
  This is the shape to copy: having a context is not the same as USING it.
* **AOTSAFETY_05 — `X509Certificate.CreateFromSignedFile` (SYSLIB0057).** The only suppression in the
  codebase, scoped to one statement with the reason recorded. The obsoletion points at
  `X509CertificateLoader`, which loads certificate FILES and has no equivalent for extracting an
  embedded signer certificate from a signed PE — which is what SYS-SIGNING needs. Revisit if .NET
  ships a replacement.

---

## 5. Persistence Protocol  {#PROJ-DISK}
* **PROJ_08 — Atomic or nothing.** Every write goes through `AtomicJsonFile.WriteObject`, per
  `05_SYSTEM_LIFECYCLE_STORAGE.md#SYS-ATOMICWRITE` ("not optional, and it is not per-caller"):
  GUID temp file in the target directory, `FileOptions.WriteThrough`, `Flush(flushToDisk: true)`,
  atomic `File.Move(overwrite: true)`. Never `File.WriteAllText`.
* **AUTOSAVEBG_01 - Autosave disk I/O is non-blocking.** `ProjectSession.AutosaveTick` captures an
  immutable snapshot on the UI thread and performs the atomic write (WriteThrough + hardware flush)
  and the history sidecar on the thread pool. Dirty clears only if no edit landed mid-write; a
  failure is still Fatal. **PROJECTIO_01:** explicit saves, close-time naming, loads, source checks
  and sidecars await the same ordered background task chain. Capture and history copies stay on
  the UI thread; source metadata probes stay on the worker. Fast mask snapshots are captured with
  the edit, rather than rereading a newer mask when queued work starts. One explicit command and
  one autosave may be pending; repeated shortcuts are rejected with a notice. Session/edit/sequence
  guards prevent stale completions from replacing current work. Close waits asynchronously for
  outstanding writes. A load failure is reported without escaping the UI command. See `05` SYS-IPCLIFETIME.
* **One generation of backup.** The previous file becomes `<name>.fvsproj.bak` BEFORE the new bytes
  are written — taken afterwards it would back up the save that just happened. The crop config keeps
  a five-tier cascade because it is machine state the user never sees; a project is different, and a
  folder holding five numbered copies of every montage is its own kind of damage. A zero-length live
  file is never promoted over a good backup. A failed backup never blocks a save.
  **BAKGUARD_01 (2026-11-29, QA #2):** neither is an unparseable live file (`ProjectStore.LiveFileIsReadable`):
  after a power cut fills the live file with zeros, `Load` opens the `.bak` and the next save keeps that
  `.bak` instead of copying the damaged bytes over it. A live file that cannot be read because it is in
  use is still backed up as before. Test: `QaPersistenceChaosTests.DamagedLiveProject_NextSaveKeepsTheGoodBackup`.
  **QAFIX_05 (2026-12-06, QA #5):** "readable" means readable AS A PROJECT (`ProjectStore.LiveFileIsReadable` → `TryReadOne`), not merely valid JSON: a live file replaced by unrelated JSON (`{"format":"other"}`) opens from the `.bak` and the next save keeps that `.bak`. Test: `QaPersistenceChaosTests.WrongFormatLiveFile_RecoverySaveKeepsTheLastReadableBackup`.
* **Damaged live file falls back to the backup, and SAYS SO.** `Load` reports `loadedFromBackup`.
* **PROJLOCK_01 — a locked file is not a damaged file.** `ProjectStore` reads through `AtomicJsonFile.ReadObjectOrThrowOnAccess`; a sharing violation or access denial returns an "in use / not allowed" error and does NOT open the `.bak`, which would label a healthy file damaged and let the next two saves overwrite the newer work. Only unparseable or empty content falls back.
* **NEWERREFUSE_01 — a newer-version file never falls back.** When the live file is refused because its `schema_version` (a number or a text number such as "7", QA #2 2026-12-12) is above `SchemaVersion`, `Load` returns that refusal and does NOT open the `.bak` (which may be an older format): opening it would label a healthy file "damaged" and the next saves would overwrite the newer work.
  A user shown yesterday's version without being told will keep editing and re-save over the good
  copy.
* **Failure is returned, never thrown.** A save that throws out of a close handler is how an app
  loses the very work the user was protecting. Callers render `ProjectIoResult.Error` into
  "could not save, here is why, your edits are still open" — and per
  `04_UI_UX_AVALONIA_SPEC.md#UI-SAFEGUARDS` (CROPUNSAVED_01) a failed save BLOCKS departure.
* **Extension is normalised on save.** A bare name would produce a file the shell cannot associate
  and the open dialog's filter will not show — which reads to the user as "my save vanished".
* ⚠ **THREADING.** All of `ProjectStore` and `RecentProjects` performs synchronous disk I/O and MUST
  NOT run on the Avalonia dispatcher (North Star #6). Call via `Task.Run`; marshal only the result
  back. **RECENTASYNC_01 (2026-11-29, QA #4):** File › Open Recent shows "Looking for recent projects…" and
  fills itself from `Task.Run(session.RecentProjectList)` (`MainWindow.FillOpenRecentMenuAsync`; a fill
  counter drops a stale result), so `File.Exists` on an offline share never freezes the window. Tests:
  `QaEditorStateTests.OpenRecentMenu_*`.
* **Session commands (PROJSESSION_04 / PROJSESSION_05):** Ctrl+S / Ctrl+Shift+S / Ctrl+Shift+O (Open Project; Ctrl+O opens a video since OPENKEYS_01) / Ctrl+Z / Ctrl+Y work with the dirty flag and the unsaved-changes prompt; `MainWindow.RefreshProjectTitle` appends " •" while `ProjectSession.IsDirty`.
* **Recovery holds one document (RECOVERYDOC_01..12, `05` SYS-RECOVERY):** the crash-recovery file holds exactly ONE `ProjectDocument`; legacy `schemaVersion:1` payloads never carried the mask or the merger queue.
---

## 6. Source Integrity  {#PROJ-INTEGRITY}
* **PROJ_05 — Paths outlive the files they point at.** `CheckSource()` returns `Intact`, `Changed`,
  `Missing` or `Unknown` so the app can say *"that video has been replaced, your cuts may not line
  up"* instead of rendering markers against different footage.
* **Fingerprint, not hash.** Size plus last-write-time stored in whole Unix seconds; a difference of
  up to 2 s is tolerated, more is `Changed`. Hashing a 4 GB
  capture on every open would cost more than the entire load. Small drift is ignored: copying a
  file between filesystems perturbs it without the bytes differing, and a false warning teaches users
  to dismiss the real one.
* **An absent fingerprint is `Unknown`, not `Changed`.** Older projects have no fingerprint, and
  nagging about every one of them trains the warning away.
* **PROJ_10 — every numeric read tries every numeric backing.** `SizeBytes` and `ModifiedUtcSeconds` are `long`; `JsonValue.TryGetValue<double>` is exact-type and returns false on a long, so a double-only reader loaded 0 and `CheckSource` answered `Changed` for every reopened project. `ReadLong` exists because `(long)ReadDouble(...)` rounds past 2^53. A warning that is always on is a warning that is off.
* **`Missing` never blocks opening.** The project loads so the user can relink.
* **RELINK_01:** on `Missing`, `ProjectSession.OpenAsync` asks where the video is now (`LocateMovedVideoAsync`, file picker filtered to the original extension). A chosen file is probed into `Source` and the project is marked unsaved; cancelling still opens the edits with a warning. Never a Fatal.

---

## 7. Recent Projects  {#PROJ-RECENT}
* **PROJ_09 — Saving is only half the feature.** A user who can save but must hunt through Explorer
  has been given a filing chore, not a document model.
* **Capped at `MaxEntries = 10`** — the number a person can recognise in a menu. Longer, and it is a
  second file browser with worse sorting.
* **De-duplicated case-insensitively.** Windows paths differing only in case are the same file;
  showing both reads as the app being confused.
* **Missing files are FLAGGED, NOT DROPPED.** `RecentProject.Exists` lets the UI grey the row and
  explain. A project on an unplugged external drive is not a project the user deleted, and quietly
  removing the row is how a user concludes the app lost their montage. `Prune` runs only when the
  user asks.
* **One unreadable entry is skipped, not fatal (PROJ_09B).** An entry whose `path` is not text is left
  out and a non-text `title` falls back to the file name; the entries after it are still read. The read
  used to stop at the first such entry, and the next `Touch` wrote the shortened list back.
* **QAFIX_09 (2026-12-06, QA #9) — a locked list is waited for, never overwritten.** `Read`, `Touch` and `Prune` read through `AtomicJsonFile.ReadObjectWhenAvailable` (patience `DefaultAccessPatience`, 1.5 s); if another program still holds the file after that, `Touch` / `Prune` leave it unchanged this time (logged) instead of writing a list with only the new entry. Test: `QaPersistenceChaosTests.ReadLockedRecentList_OpeningAnotherProjectKeepsEarlierEntries`.
* **A damaged recent list is cosmetic.** It must never stop the app starting, and never surface as an
* **RECENTMENU_01 (2026-11-22):** `ProjectSession` touches the list after every successful save and open (`TouchRecent`, on the I/O queue); File › Open Recent (`MainWindow.OnMenuOpenRecentOpened`) lists it, greys missing entries and opens a row through `ProjectSession.OpenAsync(path)`. File also has Open Project / Save Project / Save Project As (same commands as Ctrl+O / Ctrl+S / Ctrl+Shift+S).
  error to dismiss on every launch.

---

## 8. Open Work  {#PROJ-TODO}
The model and its persistence exist and are unit-tested
(`tests/FreeVideoStudio.Core.Tests/ProjectDocumentTests.cs`).

**Still not done:**

1. `.fvsproj` shell association and icon (`ShellFileAssociation.cs`), plus open-with launch.

---

## 9. The Close-Path Save Guard  {#PROJ-CLOSEGUARD}

* Undo and redo queue a recovery snapshot of the resulting edit without adding a history entry. Restoring overlay text does not count as typing a new edit.
* **Editor transitions (2026-12-13).** Verify the replacement player's load and duration before resetting the editor. Clear the previous save path and history before any reset can queue an autosave. Save requires a loaded source. Typing overlay text records the edit immediately and groups keystrokes for undo. Replacing a video checks the same saved differences as closing. Crash recovery binds the documented source path and duration before applying cuts, even if the video is offline. Normalization uses the available span without creating trim marks. Rebuilding source metadata for a save or a relink preserves the chosen audio track.

* **`PROJSESSION_08` — "dirty" is a CONJUNCTION, and the second half belongs to the application.**
  A session-local dirty bit says *"an edit happened since the last save"*. Nothing about exporting
  writes a `.fvsproj`, so that bit stays true forever after a render and the user was asked to save
  a video they had just finished.
  `MainWindow.HasUnsavedWork()` already answers the real question and answers it better: it returns
  false when the clip has just been exported (`ExportedCleanSinceLastEdit`), when no clip is loaded,
  and when every edit is still at its default. The tool-switch prompt has consulted it all along
  (`SWITCHPROMPT_01`). The session now requires **both**, so a finished render prompts for nothing,
  on close or on the way to the Merger and Crop Tools.
  * ⚠️ Ignoring it reintroduced, one layer up, the exact wrong-state defect the
    `_exportedCleanSinceLastEdit` flag was added to fix.

* **`PROJSESSION_09` / `PROJECTIO_01` — close must honor the user's save decision.**
  A never-saved project is written beside its source under a name reserved with `CreateNew` on the
  worker; no file picker is opened during close. Failed saves or edits made while saving keep the
  editor open and dirty. The user can retry or explicitly choose Discard changes. Exceptions are
  reported as Fatal and never interpreted as permission to lose work. Outstanding project I/O is
  awaited asynchronously before the close decision, leaving the dispatcher responsive.

* **`UNSAVEDPROJ_01` — the unsaved-project question has a safe way out.** `ConfirmDiscardAsync` asks
  `IUserNotifier.AskSaveChangesAsync` (the same three-way `Save changes` / `Back to editing` /
  `Discard changes` dialog as CROPUNSAVED_01, `ConfirmDialogWindow.AskSaveChangesWithMessageAsync`).
  Only an explicit `Discard changes` proceeds without saving; Escape, Enter, the window's X and a
  dialog that cannot be shown all mean `Back to editing` (returns false, editor stays open and dirty).
  The old two-way prompt mapped Escape/X to "discard". Without an owner window the fallback is a
  native Yes/No where No keeps editing. Tests: `AutosaveBackgroundTests.UnsavedClosePrompt_BackToEditingKeepsWork`,
  `CropWorkflowTests.ProjectUnsavedPromptTooltipsMatchTheirButtons`.
* **`NEWVIDEOGUARD_01` — loading another video never silently wipes edits.** Upload, drag-and-drop and an Explorer hand-off all go through `LoadVideoIntoEditorAsync`, which first calls `MainWindow.ConfirmReplaceLoadedVideoAsync`: no prompt when nothing is loaded, when no edit was made yet (`HasUnsavedWork` false: no mark start/end, cut, speed, music, voice, meme, thumbnail…) or right after a successful EXPORT (DONECLEAN_01; also after undo/redo lands exactly on the exported state, EXPORTMATCH_01: `ProjectSession.MarkExported` / `MatchesExport`; the playback volume slider is never an edit); otherwise the UNSAVEDPROJ_01 three-way question ("…before you open another video?"), where only Save changes or Discard changes loads the new video. A second request while the question is open is ignored.
* **`DONECLEAN_01` — a finished export closes without questions.** See 05 SYS-RECOVERY: after a successful EXPORT (or MERGE in the Merger) with no edit since, closing skips the save question and leaves an empty state for the next start.
* **`PROJECTLABEL_01`** — the Save/Open project picker's file type is named "Free Video Studio project".
* **`VMVIDEO_01` — the editor's loaded video lives in the view model.** `MainWindow._loadedVideoPath` is a proxy of `MainViewModel.LoadedVideoPath`. It used to be a separate field, so the view model never knew a video was loaded: `HasUnsavedWork` was always false (no save question on close, new video or tool switch; crash recovery cleared instead of saved), Save As refused with "Load a video before saving a project." and autosave never ran.
* **`TRIMAPPLY_01` (2026-11-29, QA #1) — applying a document sets BOTH marks, never only the ones it has.** `ProjectSession.ApplyTrimMarks` (used by Undo/Redo, Open and crash restore) sets the start to `SourceCutStartMs` (0 when the document has none) and the end to `SourceCutStartMs + TrimmedDurationMs`, or clears `IsTrimEndSet` when `TrimmedDurationMs` is 0, so `Capture()` after `Apply(doc)` gives back the same marks. Before, a document without marks left the live ones in place: Ctrl+Z after MARK START kept the start, and opening a project kept the previous video's marks and saved them into it. Tests: `QaEditorStateTests`.
* **`QAFIX_01` (2026-12-06, QA #1) — undoing back to defaults is still a change to the SAVED file.** `IsDirty` = the edit bit AND (`hasUnsavedWork` OR `DiffersFromSavedFile`): with a project file open, a document that differs from the one last saved or opened (`_savedDocument`, compared without the source fingerprint) is unsaved even when every setting is back at its default, unless the clip was just exported clean (DONECLEAN_01). Before, removing a saved project's last edit and closing with Save wrote nothing.
* **`QAFIX_08` (2026-12-06, QA #8) — a failed unsaved-work check means unsaved.** If `hasUnsavedWork` throws, `HasUnsavedWorkSafely` reports a Recoverable fault and answers TRUE, so close/open/new video ask the save question instead of discarding the edit.
* **`QAFIX_03` (2026-12-06, QA #3) — the relink picker cannot overwrite a newer edit.** After `LocateMovedVideoAsync` returns, `OpenAsync` re-checks the navigation, session and edit generations; if anything changed while the picker was open it stops with a notice and the edit stays (dirty).
* **`QAFIX_10` (2026-12-06, QA #10):** `ApplyTrimMarks` also clears `IsTrimStartSet` when the document has no start mark, so undoing the first MARK START leaves the clip unmarked (the end mark already worked this way).
* **`QAFIX_06` (2026-12-06, QA #6):** `Apply` treats music as active when the document has a song list OR a legacy single path; a schema-9 project with only `music_songs` used to open with music off and the next save dropped every song.
* **`NEWVIDEOPATH_01`:** `ProjectSession.BeginHistory` (a new video loaded) starts an untitled, clean document (`CurrentPath = null`), so Ctrl+S and autosave never write a new video's edits into the previous project file.
* **`PROJVIDEO_01`:** opening a project binds the editor to the project's video (`LoadedVideoPath`, duration) before applying its edits and raises `ProjectVideoChanged`; `MainWindow.ShowProjectVideoAsync` loads it in the player WITHOUT resetting the just-applied edits or the history. Saving afterwards keeps the project linked to its own footage.
* **Tests:** `tests/FreeVideoStudio.App.Tests/ProjectSafetyQaTests.cs` (QAREG_01); `QaEditorStateTests.cs` (QA #1–#4, #6–#8, #10, now ordinary tests); `tests/FreeVideoStudio.Core.Tests/ProjectQaFieldsRoundTripTests.cs` (PROJTHUMBFADE_01).

---

## 10. Release Analyser Policy (AOTCLEAN_01, supersedes AOTSAFETY_03)  {#PROJ-AOTPOLICY}
`AOTSAFETY_03` here is the tag registered in `build/sentinels.txt` (it resolves to
`FreeVideoStudio.App.csproj`); the `Marshal.SizeOf<T>()` fix in §4 is a different change.
* **Zero trim/AOT warnings. Nothing muted, nothing collapsed, nothing made non-fatal.** `Staging.Publish` runs with `-p:TreatWarningsAsErrors=true`; every IL2xxx/IL3xxx from ANY assembly fails the release.
* The interim AOTSAFETY_03 rule (third-party `TrimmerSingleWarn`, `WarningsNotAsErrors=IL2104;IL3053`, IL2026 muted at the ILC stage) is REMOVED. Each finding was fixed at its source:
  | Finding | Source | Fix |
  |---|---|---|
  | IL2026 ×2, IL3050 ×3 | Avalonia 11.0.10 (`ObservableStreamPlugin`, `MethodAccessorPlugin`, composition `Expression`, `SkiaMetalApi`) | Avalonia **11.3.22** (same major) |
  | IL2091 ×2 | SkiaSharp 2.88 (`SKObject.PtrToStructure<T>`) | SkiaSharp **3.119.2** with native-asset overrides (supported on Avalonia ≥ 11.3.6). `TextOverlayGenerator` moved to `SKFont` (AOTCLEAN_04) |
  | IL2050 ×2, IL2070, WaveHeaderUnprepared | NAudio umbrella → NAudio.Wasapi `MediaFoundationReader` (classic COM interop: unsupported by NativeAOT, would throw); WinMM 2.3.0 WAVEHDR marshaling under NativeAOT | **NAudio.Core + NAudio.WinMM 3.1.0 only** (native unmanaged structs for WaveIn/WaveOut, AOT compatible); `AudioFileReader` replaced by `Core/Media/WavAudioReader` (AOTCLEAN_02, MICHEALTH_01) |
  | IL2067, IL2072 | Vortice 3.8.3 → SharpGen.Runtime reflection vtable registry | Vortice removed; `App/Interop/D3D11Interop.cs` makes the six D3D11/DXGI calls through verified vtable slots (AOTCLEAN_03) |
* Side effect: the NAudio umbrella's WinForms dependency is gone, so the App no longer needs `Microsoft.WindowsDesktop.App`.
* Avalonia 11.3 obsoletions migrated (no suppression): `DragEventArgs.Data` → `DataTransfer`, `DataFormats.Files` → `DataFormat.File`, `DoDragDrop` → `DoDragDropAsync` with an application-private `DataFormat<string>`, `RadialGradientBrush.Radius` → `RadiusX/RadiusY` (same relative value).
* `Avalonia.Diagnostics` is referenced in Debug only (DevTools is `#if DEBUG`). `Avalonia.Controls.DataGrid` and `.ColorPicker` stay removed.
* **ILCCRASH_01 — ILC's own crash is not a code failure.** ILC 9.0.x could crash internally (`IL1013` / `NullReferenceException` in `XNodeNavigator` while the parallel scanner reads a framework assembly's embedded `ILLink.Substitutions.xml`, dotnet/runtime#108743). `Staging.Publish` recognises that signature and re-runs the same publish ONCE with `-p:IlcSingleThreaded=true` (`--parallelism:1`). Any other failure, or a second crash, fails the build. Nothing is muted.
  On .NET 11 the retry is kept unchanged (bounded, signature-specific): `Staging.IsIlcInternalCrash` matches only `ILCompiler.NativeAotFatalErrorException`, `ILCompiler.CodeGenerationFailedException` and `error IL1013`; linker (`LNK*`, `MSB3073`), compiler (`CS*`) and trim/AOT analysis (`IL2xxx`/`IL3xxx`) failures fail at once (`IlcCrashRetryTests`). The .NET 11 strict publishes so far did not hit the crash.
* `AotSafetyRuleTests` pins all of the above: no IL code in `NoWarn` or `WarningsNotAsErrors`, no `TrimmerSingleWarn=true`, and the NAudio umbrella, NAudio.Wasapi and Vortice packages never return.
* **NET11_01 — .NET 11 / C# 15 (2026-12-12).** Every first-party project targets `net11.0` or `net11.0-windows` with the SDK's default language version (C# 15; no `LangVersion`, no preview features, no `global.json`). The shipped `FreeVideoStudio.exe` keeps `PublishAot`, `SelfContained`, `TrimMode=full`, `IlcTrimMetadata=false`, `InvariantGlobalization=false`, RID `win-x64` and `/DEPENDENTLOADFLAG:0x800`; Core keeps `IsAotCompatible`. Package versions are unchanged (Avalonia 11.3.22, SkiaSharp 3.119.2, NAudio.Core/WinMM 3.1.0): they restore, build and publish with zero trim/AOT warnings. The one new finding was CA2024 (`EndOfStream` in async pipe readers, 03 PIPEREAD_01), fixed at source. Verified output: no CLR header, no `coreclr`/`hostfxr` imports, Windows GUI x64; the program is about 24% smaller than the .NET 9 build (75.2 MB vs 99.2 MB). `AotSafetyRuleTests` pins the target framework, language and release settings; `ReleaseAndCiNativeAotPublishesFailOnAnyWarning` pins `TreatWarningsAsErrors` in `Staging.Publish` and in CI (08 COMP-CI). CPU minimum: 09 DIST-INSTALLER (x86-64-v2).
