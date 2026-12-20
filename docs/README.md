# FREE VIDEO STUDIO: ARCHITECTURAL SPECIFICATIONS — START HERE

> **This file is the ONE entry point for every developer and AI agent** (ONBOARD_01). `project_structure.txt`
> at the repository root only points here; `AGENTS.md` is the owner's own short rule list for agents, and this
> file stays the one complete rulebook. Read §0 completely before you inspect or change
> anything; it tells you what you may never do, what to read for your task, and what you must record
> before you finish.

## 0. Start Here: Rules For Every Developer And AI Agent  {#GOV-START}

### 0.1 Non-negotiable mandates

> ### BUILD ENGINE (2026-12-20): the shared RepoBuild runs every build
> `build.cmd`, `dev_build.cmd` and `dev.cmd` → `build\Bootstrap.ps1` → **`build\RepoBuild`** (shared copy from the Sanitization project, configured by `build\app.json`; never edit it here, edit the master in Sanitization and sync).
> RepoBuild runs the checks, picks the version (calver `yyyy.MM.dd.N`, N = next free number of the day), stamps the version files, commits, tags, pushes and keeps the newest 10 releases.
> `build\FvsBuild` is now only its steps: `--release-gate <version>` (FVS-only gates: root key, notes, leak scan), `--build-only <version>|--dev` (NativeAOT, signing, smart update, installer), `--publish-only` (GitHub release, upgrade smoke test, notes promotion = the RELRESUME_02 path). Its own full pipeline (no arguments) still exists but nothing calls it.
> Where an older line below says "build.cmd runs FvsBuild" or "version = UTC minute `yyyy.MM.dd.HHmm`", read it as the above. Owner decision 2026-12-20: not yet proven with a real release.

> ### 🛑 AI AGENTS RUN `build.cmd` ONLY WHEN THE OWNER ASKS FOR A RELEASE (AGENTBUILD_01, owner decision 2026-12-01)
> `build.cmd` triggers `build/FvsBuild` in production release mode, which creates git release tags and **OFFICIALLY PUBLISHES A NEW VERSION DIRECTLY TO GITHUB CLOUD** for public download worldwide.
> An agent runs it when the owner explicitly asks for an official release, and never on its own initiative (not as a check, not to "verify" a change).
> For compilation use `dotnet build`, for tests `dotnet test`, and for a full local NativeAOT and installer check `.\dev_build.cmd`.
> The release gate (`09` [DIST-RELEASEGATE](09_DISTRIBUTION_AND_RELEASE.md#DIST-RELEASEGATE)) makes `build.cmd` refuse
> a dirty, unpushed or unreviewed release. There is no `PUBLISH` prompt any more: running `build.cmd` publishes
> (RELNOPROMPT_01, owner decision 2026-11-22). The gate protects the release; it is not by itself permission to run it.

* **Stop-and-Read:** never inspect, generate or edit code (`.cs`, `.axaml`, `.cmd`, `.ps1`) without first reading
  and citing its mapped specification in `docs/` (grep [`INDEX.md`](INDEX.md) §1). A file marked `⚠` (CO-GOVERNED) is
  bound by EVERY spec it names: reading one is not compliance.
* **Domain boundary:** when a task crosses into another domain (for example an export fix that needs
  `OutputTimeline.cs`, audio filters, Avalonia styles or recovery files), stop and read that domain's spec before
  touching it. No remembered or assumed defaults.
* **Proof-of-Read:** open every code edit proposal with this header (cite the stable `{#ANCHOR}`, never a section number):
  `[SPEC VERIFIED]: docs/NN_<SPEC>.md#<ANCHOR>` · `[INVARIANT QUOTED]: <exact rule or threshold from that spec>` ·
  `[SCOPE CLAMP]: <the exact method, type or file changed, and nothing else>`.
* **Spec routing (SPECROUTING_02, owner decision 2026-11-01):** keep the domain mini-maps and `INDEX.md` current;
  production files carry no `[SPEC CONTRACT]` headers. Engineering tags (`ABC_01`) route requirements: they live in
  `build/sentinels.txt` (`TAG=path#Symbol`) and `docs/CODE_NOTES_*.md`, never as text in a `.cs` file.
* **No comments in code (NOCOMMENTS_01–04, user decisions 2026-11-13/15/16/22):** code files, tests and the data lists `build/sentinels.txt` / `build/revoked-signers.txt` carry no comments and no extra blank lines; documentation is never touched. Explanations go in the owning spec; removed text is in `docs/CODE_NOTES_*.md` (grep-only). Scope, kept-line exceptions, the `TAG=path#Symbol` sentinel form, split fake test keys and the remover `.\developer_tools\Find_and_Remove_Comments.cmd`: [`05` SYS-VERIFYTOOL](05_SYSTEM_LIFECYCLE_STORAGE.md#SYS-VERIFYTOOL).
* **All developer tools live in `developer_tools/` (DEVTOOLS_01, user decision 2026-11-16):** every developer-only script, console app or helper (never shipped) goes in `developer_tools/` — one file per script, or one sub-folder per C# project (`developer_tools/<Name>/<Name>.csproj`). There is no `tools/` folder; do not create one or put tools anywhere else. The comment and blank-line remover is the shared one: `developer_tools/Find_and_Remove_Comments.cmd` runs `..\Sanitization\Compiled\remove-comments.exe`.
* **Land the sentinel with the fix:** a guarded fix adds its `TAG=path` (tag in non-comment code) or `TAG=path#Symbol` line to `build/sentinels.txt` in the
  same change (checked by `build/FvsVerify` via `dev.cmd`, DEVVERIFY_01, and by
  `ArchitectureRuleTests.EveryFixSentinelStillResolves` in CI). Sentinels fail verification when their
  in-code token disappears; spec anchors (`{#ANCHOR}`) only route requirements. A correct source file does
  not prove the running binary contains the fix (05 SYS-VERIFYTOOL).
* **Storage inventory (STORAGEPATHS_01):** every new/changed storage category (including API keys) must update the production/development table and retention rules in [05 SYS-STORAGE-TABLE](05_SYSTEM_LIFECYCLE_STORAGE.md#SYS-STORAGE-TABLE), with path/lifecycle tests.
* **Never commit secrets:** no keys, `.pfx`, `*.key.pem` or `*.password.txt` (`05` SECRETSCAN_01).
* **Secrets live OUTSIDE the project folder, on purpose (SECRETSDIR_01, owner decision 2026-12-01):** the signing keys and passwords are kept in `C:\Software_Development\Projects_Sensitive_Data\FreeVideoStudio\` (signing files in its `ssl-certificate\` sub-folder; override with `FVS_SECRETS_DIR`), never in `C:\FreeVideoStudio\`. A copy or clone of the repository therefore never carries them. Never copy them back into the repo; back the secrets folder up separately (losing the root key breaks future updates). Details: `09` SECRETSDIR_01.
* **Test output stays under `logs\` (TESTOUT_01, §0.3b).** Suites use `<Suite>_Results\`. The QA runner uses
  `<TestFile>.log` for the result and `<TestFile>\` for that file's TRX, fixtures and generated media.

### 0.2 Reading order (the agent route)

1. This file, §0 (rules) → §2 (the 9 invariants).
2. Know a FILE, SYMBOL, CONSTANT or TAG → grep [`INDEX.md`](INDEX.md) (§1 files, §2 symbols/tags). Know only
   the domain → §3 below.
3. Read the ONE spec you land on (all of them for a `⚠` file), then the code. Do not pre-load the others.
4. Need a path or a component's location? [`REPO_MAP.md`](REPO_MAP.md).

### 0.3 Before you finish ANY task: record what changed (CHANGELOG_01 / RELNOTES_01)

An agent may not finish a task or commit code that changes logic, UI, workflows, build, tests or project
structure without all of these ([`09` DIST-RELEASENOTES](09_DISTRIBUTION_AND_RELEASE.md#DIST-RELEASENOTES)):

1. **Technical log — [`changes.md`](changes.md) → `## Unreleased`:** one entry per change,
   `- <date> · <TAG> · <what changed and why> (<files>)`, the description ≤ 400 characters; details belong in the owning spec, cite its anchor. Jargon is fine here.
2. **User notes — [`CHANGELOG.md`](CHANGELOG.md) → `## Upcoming`** (never a guessed version heading): plain,
   short, oversimplified English for end users, `**Headline:** one or two sentences`. Technical jargon,
   method, class and file names and engineering tags are forbidden. MERGE with an existing bullet instead of
   adding a near-duplicate; at most 15 bullets, each at most 320 characters, no backticks (the release lint,
   RELNOTES_02, refuses more and CI fails).
   Internal-only changes (tests, docs, build tooling) need no user bullet.
3. **Map sync:** new or removed files, components or rules → update [`REPO_MAP.md`](REPO_MAP.md) and
   [`INDEX.md`](INDEX.md) §1 (and the owning spec's Code Mini-Map).
4. **Retention is automatic:** the official release promotes both staging sections and keeps 5 releases in
   `CHANGELOG.md` and 10 in `changes.md`; older ones move to `CHANGELOG_ARCHIVE.md` / `changes_ARCHIVE.md`.
   Do not prune or rename sections by hand.
5. **Enforced:** CI (`Release records`) fails a push that changes `src/`, `build/`, `tests/` or the `.cmd`
   scripts without changing `changes.md` (CHANGELOG_02; `[no-changelog]` in a commit message for a deliberate
   exception), and a push that changes `src/` without changing `CHANGELOG.md` (CHANGELOG_03; `[no-user-note]`
   for an internal-only app change).
6. **Leak check before every commit:** run `.\developer_tools\Sanitize_Check.cmd` (read-only `ai-sanitize check`;
   it must end with `leaks=0` and "safe to commit and push"). A false alarm goes in
   `build/sanitize-allowlist.txt` (`05` SANITIZE_01).

### 0.3a The A/V regression gate — NOT DONE UNTIL IT PASSES (AVREG_01)  {#GOV-AVGATE}

> **No developer or AI agent may declare ANY change done, fixed or successful until `tests\run-av-tests.cmd`
> has run and printed `PASS`.** It checks the playhead, scrubbing, click-to-seek, marks, thumbnails, memes
> (full-screen and corner), music, voice-over, the Speed Editor, the Video Merger and the other windows for
> stalls, stutter, hangs, A/V desync and preview-vs-export drift, using the real player and real exports, and
> (S39–S43) that EVERY editing screen previews every layer of the edit (music, voice-over, speed blocks, cuts,
> freezes, memes) on the export's clock without re-seeking the music or the voice (PREVIEWLAYERS_01), and
> (S44–S45) that the freeze sound and the music under a freeze sound the same in the preview and the export.

1. Run `tests\run-av-tests.cmd` from the repo root (5–10 min). Wait. Do not read logs while it runs.
2. Read ONLY what it prints (the same text is kept in `logs\Gate_Results\LAST_RESULT.txt`): `PASS`, or one block per failure saying what the user would see, the drift
   in ms, and the scenario's `file:line`. Go to that file:line, and nowhere else, to start.
3. Fix the PRODUCT. Never loosen `Budget` (tests/FreeVideoStudio.AvRegression.Tests/Infrastructure/Repo.cs)
   or delete a scenario to turn a run green; that needs a human's explicit OK.
4. `tests\run-av-tests.cmd quick` is for iterating only; it is not the gate.
5. A failing `S03` means the app code a rig mirrors changed: update that rig (named in the message).
6. Environment: `FVS_AV_AUDIO=null` forces the simulated clock (no sound device); `FVS_AV_SEED=<n>` replays
   S35's random session with the seed printed in its failure; `FVS_TEST_OUTPUT_MANAGED` is set by
   the runner only (never by hand); `FVS_TEST_FFMPEG=<path>` names FFmpeg for Core media unit tests (else they skip); `FVS_TEST_ORT_DIR` + `FVS_TEST_LOCALAI_DIR` add the Local AI real-model tests and `FVS_TEST_VOICE_DIR` the AI Voice real-model test (each found by itself in its `developer_tools\…\out\pack`), which the gate otherwise leaves out and reports as NOT RUN (LOCALAITEST_01, `10` SYS-LOCALAI); `FVS_BENCH_COMMENTARY=1` (+ `FVS_BENCH_FORTNITE` / `FVS_BENCH_EVERYDAY`) adds the opt-in AI Commentary benchmark (`10` SYS-AICOMMREUSE), otherwise reported NOT RUN.

`tests\run-all-tests.cmd` additionally exercises actual desktop pixels and the real merger window,
standalone media exports and decoder soak. Its desktop tier requires an interactive, unobscured
Windows desktop with hardware preview available; a model-only or null-video run cannot certify
displayed-frame transitions. Each suite's output is replaced right before that suite runs, under an
exclusive test-run lock and a checked directory allowlist (`TESTGATE_01`, `TESTCLEAN_01/02`, §0.3b).

### 0.3b Where test results go — ONE place, ONE latest copy per suite (TESTOUT_01)  {#GOV-TESTOUT}

> **Every test result, from every suite, however it is started (`run-av-tests.cmd`, `run-all-tests.cmd`,
> `dotnet test`, Visual Studio, `python -m unittest`, a `.ps1` test, CI) goes into `.\logs\<Suite>_Results\`
> except the per-file QA run described below.** `TestResults\`, `artifacts\`, `tests\AvRegression\`, `tests\MediaPipelineChecks\artifacts\`,
> and per-project `TestResults\` are retired; a new one is a defect. `%TEMP%` may hold only scratch the test
> deletes before it ends, never a result.

```text
logs\
  Gate_Results\LAST_RESULT.txt        verdict of the last tests\run-av-tests.cmd run (any mode)
  <Suite>_Results\                    one folder per suite, e.g. AV, Core, App, Verifier, Sentinels,
    console.log                       Python, DevSandbox, Harness, DesktopPreview, MergerDesktop,
    <Suite>.trx                       MergerSilentDesktop, MergerMusicDesktop, AiCaptionsDesktop, Media, DecoderSoak, NativeSmoke
    work\                             everything the suite generates (media, app state, exports, fixtures)
  <TestFile>.log           tests\run-qa-tests.cmd: one latest result per QA test file; <TestFile>\ holds its TRX and work\
```

* **Local QA audit (QAAUDIT_05).** With the .NET test projects already restored, run `tests\run-qa-tests.cmd -NoRestore` to reproduce the ranked project defects. Add `-SkipKnownDefects` to verify the ordinary xUnit skips. Add `-EditingWorkflows` to exercise the editor models, music wizard, settings transactions, mocked AI responses and the A/V scenario files. The A/V scenarios use the bundled FFmpeg and libmpv. Set `FVS_AV_AUDIO=null` for the simulated audio clock. Each source file has a replacement log, TRX and working directory under `logs\`. The full regression gate remains the command in §0.3a.
  To rerun one file in the selected set, pass its name without the extension, for example `-EditingWorkflows -TestFile S15_S20_SpeedEditorAndMemeTests`.
* **One latest result per suite, no junk.** Running a suite replaces ITS folder (and only its folder) before
  it starts; other suites keep their last result. Running suite A twice leaves one A result; running B
  afterwards leaves one A and one B result.
* **Who replaces what.** The gate empties each suite folder right before that suite and writes
  `console.log` there (`FVS_TEST_OUTPUT_MANAGED=1`; the suite then replaces only `work\`). A suite started on
  its own replaces its whole folder: C#/xUnit through a module initializer (`TestOutputSuite`,
  `TestArtifactDirectory.SuiteWork`; each test project sets `VSTestResultsDirectory` to its folder),
  PowerShell through `Enter-SuiteOutput` (`tests\TestHarness.ps1`), Python in `setUpModule`, standalone
  programs through `TestArtifactDirectory.Begin`. A child process a test starts never wipes the live run.
* **Adding a suite or a test that writes files:** use the suite's `work\` folder from those helpers (never
  build a path to the repository root, `TestResults`, `artifacts` or `%TEMP%` for results), pick a letters-only
  suite name, and run it from `tests\run-av-tests.ps1` with `Invoke-Suite` / `Invoke-Check`.
* **Enforced:** cleanup refuses anything that is not `logs\<Letters>_Results[\...]`, any link/junction and any
  traversal; `TestArtifactDirectoryTests.NoTestWritesOutsideTheLogsSuiteFolders` fails a test, build or CI file
  that names a retired output folder; the code exporter never reads `logs\` (opt in with `--test-result`).

### 0.4 Build, test, release

| Goal | Command | Who |
| :--- | :--- | :--- |
| Run the app from source | `.\dev.cmd` (no arguments, ONECMD_01): sentinels, then an incremental Release managed run with settings preserved. Closes copies started from this repo first (BUILDKILL_02); a failed build retries once from a clean `.dev-run` (DEVRETRY_01). | anyone |
| Full local packaging check (sentinels + tests, NativeAOT + installer, version 0.x, no git/GitHub) | `.\dev_build.cmd` | anyone |
| A/V regression gate (before declaring ANY change done) | `tests\run-av-tests.cmd` (§0.3a) | everyone |
| Compile / test | `dotnet build FreeVideoStudio.sln -c Release`, `dotnet test tests/FreeVideoStudio.Core.Tests/FreeVideoStudio.Core.Tests.csproj`, `dotnet test tests/FreeVideoStudio.App.Tests/FreeVideoStudio.App.Tests.csproj` | anyone |
| Fix sentinels | `dotnet run --project build/FvsVerify/FvsVerify.csproj` | anyone |
| Official stable release | `.\build.cmd` (release gate, `09` DIST-RELEASEGATE). Needs the signing keys in the secrets folder (`FVS_SECRETS_DIR`, default `C:\Software_Development\Projects_Sensitive_Data\FreeVideoStudio\ssl-certificate`) or `FVS_SIGN_PFX`/`FVS_SIGN_PASS` (`09` SECRETSDIR_01); without them `build.cmd` is blocked and `dev_build.cmd` builds unsigned. | **owner, or an agent when the owner asks (AGENTBUILD_01)** |

### 0.5 Which document answers what

| Document | Read it when |
| :--- | :--- |
| [`INDEX.md`](INDEX.md) | You know a file, symbol, constant or tag and need its spec (grep it; never read it whole). |
| [`REPO_MAP.md`](REPO_MAP.md) | You need where a component, tool, test suite or asset folder lives. |
| [`01_TIMELINE_COORDINATE_MATH.md`](01_TIMELINE_COORDINATE_MATH.md) … [`10_AI_FEATURES.md`](10_AI_FEATURES.md) | The domain specs (§3 routes you to one). |
| [`CHANGELOG.md`](CHANGELOG.md) / [`changes.md`](changes.md) | User release notes / technical change log (§0.3). |
| [`New-Release.md`](New-Release.md) | The human checklist after a public release (antivirus submissions). |
| `CODE_NOTES_App.md` / `CODE_NOTES_Core.md` / `CODE_NOTES_Tests.md` / `CODE_NOTES_Tools.md` | The text of the comments removed from code files (NOCOMMENTS_02/03), by file and member or nearby code name. Grep it; never read it whole. |
| [`REBRAND_MIGRATION.md`](REBRAND_MIGRATION.md) | Old→new product identity and its migration. |

## 1. Mission Architecture
Free Video Studio is a specialized, hardware-accelerated desktop video editing suite built with C# 15 and Avalonia UI on .NET 11, shipped as a fully Native AOT compiled, trimmed, self-contained `win-x64` program (06 [PROJ-AOTPOLICY](06_PROJECT_DOCUMENT_MODEL.md#PROJ-AOTPOLICY)). The system transforms raw 16:9 widescreen gameplay footage into master-quality 9:16 portrait montages, mobile highlights, and social video deliverables with zero manual keyframing.

### Product and repository identity

`FreeVideoStudio.sln` contains `src/FreeVideoStudio.App`, `src/FreeVideoStudio.Core`, `build/FvsVerify`, `tests/FreeVideoStudio.App.Tests`, `tests/FreeVideoStudio.Core.Tests`, `tests/FvsVerify.Tests` and `tests/FreeVideoStudio.AvRegression.Tests` (`build/FvsBuild` is built separately). The application assembly is `FreeVideoStudio`; its root namespace remains `FreeVideoStudio.App`. The core assembly and namespace are `FreeVideoStudio.Core`. `FvsBuild`, `FvsVerify`, `.fvsproj` and the existing `FVS_*` environment variables retain their internal names.

Use [distribution identity](09_DISTRIBUTION_AND_RELEASE.md#DIST-IDENTITY) for packaging names, and [storage migration](05_SYSTEM_LIFECYCLE_STORAGE.md#SYS-REBRAND) for canonical AppData paths and legacy compatibility. `project_structure.txt` at the repository root only points to THIS file, the single entry point (`AGENTS.md` holds the owner's own short agent rules; this file stays the complete rulebook); the repository map that used to live in `project_structure.txt` is [`REPO_MAP.md`](REPO_MAP.md). Repository links are relative to the checkout; the GitHub repository is `alonreich/Free_Video_Studio` ([`REBRAND_MIGRATION.md`](REBRAND_MIGRATION.md)).

---

## 2. The 9 North Star Architectural Invariants
All subsystems, controls, and rendering components across `src/` must strictly enforce these nine non-negotiable architectural pillars:

1. **Single Binary Executable Mandate:** Zero loose companion assets (`.gif`, `.png`, `.wav`, `.ico`) alongside the output binary. All UI overlays, guide indicators, brand icons, and animations must be generated dynamically via code or vector path geometry (`PathGeometry`) in memory. The user downloads ONE file, the Inno Setup package `FreeVideoStudio.exe`; the program itself never carries other executables inside its resources (NODROPPER_01, `09` DIST-INSTALLER).
2. **Absolute Authority for Time:** `src/FreeVideoStudio.Core/Media/OutputTimeline.cs` is the authoritative mathematical model for single-clip linear edits and per-clip segment durations. For multi-clip NLE virtual timelines, `src/FreeVideoStudio.Core/Media/CompositeTimeline.cs` and `MergeEdl.cs` constitute the sole mathematical authority mapping source µs, 60 fps merged frames, and output seconds across `edl://` libmpv preview playback and FFmpeg multi-clip rendering.
3. **Strict A/V Process Isolation:** Master preview volume (Windows OS PID session) and preview playback remain completely decoupled from FFmpeg export filtergraphs. Master preview slider adjustments must never alter export loudness.
4. **Leak-Free Render Pipelines:** The deprecated FFmpeg `zoompan` filter is banned suite-wide due to fatal native heap leaks. Dynamic zooms must be achieved via frame-evaluated padding, dynamic scaling, cropping, and contrast-adaptive sharpening (`cas=0.5`).
5. **Zero Raw Hex Styling:** XAML (`.axaml`) styles, controls and templates resolve colors only through named `DynamicResource` tokens in `AvaloniaApp.axaml` (enforced: `ArchitectureRuleTests.NoRawHexColoursInSharedStyling`; a justified literal carries `ARCHTEST_ALLOW_HEX`). Brushes built in code-behind (timeline drawing) resolve through `ThemeResources` with a literal only as the fallback; that part is not test-enforced.
6. **Thread-Bound Safety Contracts & GPU Preview Lock:** UI dispatchers must never block on native audio/video subsystem calls. WASAPI audio capture lifecycles run on an isolated serialized worker thread; SkiaSharp snapshot encoding and heavy image decodes execute off the UI thread.
   * **GPU preview invariant:** Preserve the zero-copy WGL/D3D11 bridge and nonblocking frame presentation. Before changing preview initialization, drawing, or teardown, read [GPU presentation and context ownership](04_UI_UX_AVALONIA_SPEC.md#UI-GPUPRESENT2).
7. **Monotonic Progress Guarantee:** Render progress tracking must be cost-weighted and mathematically monotonic (P(n+1) >= P(n)). Progress bars may never snap, stutter, or lerp backward across multi-pass operations.
8. **Testable rules are tests, and CI runs them:** mechanically checkable rules (one activation path per control, no raw hex, no `zoompan`, no silent catch) live in `tests/FreeVideoStudio.App.Tests/ArchitectureRuleTests.cs`; prose explains why. Sentinels prove a fix still exists; tests prove it still works; `.github/workflows/ci.yml` (`COMP-CI`) runs both (history: `UNDO_23`, `PROJ_10` stayed red unnoticed before CI).
9. **No Failure Is Silent:** Every caught exception is classified through `IFaultSink` as Recoverable, Degraded or Fatal (08 [COMP-FAULTS](08_APPLICATION_COMPOSITION.md#COMP-FAULTS)). `catch { }` and `catch (Exception ex) { Log(ex); }` are not error handling — they leave the user to guess whether they mis-clicked.

---

## 3. Domain Routing

One spec per domain. File-level routing (including every `⚠` co-governed file) is canonical in
[`INDEX.md`](INDEX.md) §1; each spec's Code Mini-Map lists its bound files and symbols.

| Spec | Domain |
| :--- | :--- |
| [`01`](01_TIMELINE_COORDINATE_MATH.md) | Timeline & coordinate math — 16:9→9:16 geometry, OutputTimeline chunk model, markers, freezes, cuts, zoom spans, meme anchors, hitboxes, AI tracking/HUD, captions timing, merger EDL time. |
| [`02`](02_AUDIO_ENGINE_MASTERING.md) | Audio engine & mastering — PID preview volume, LUFS targets, sidechain ducking, Voice Over Studio, WASAPI threading, music bed fades. |
| [`03`](03_FFMPEG_EXPORT_PIPELINE.md) | FFmpeg export — encoder discovery, zoom filtergraph, concat/bitrate, memes (concat, corner, preview), fades, progress, binary paths, meme library, output names, caption burn-in. |
| [`04`](04_UI_UX_AVALONIA_SPEC.md) | UI/UX & Avalonia — design tokens, high-DPI layout, tooltips, confirmations, coach tours, editors' layout, detachable previews, merger queue, Settings, wizards. |
| [`05`](05_SYSTEM_LIFECYCLE_STORAGE.md) | System lifecycle & storage — mutexes, logging, window bounds, deferred close, crash recovery, atomic writes, IPC teardown, storage table, settings schema & secret scan, AV-clean deployment, dev harness & sentinels, code exporter, diagnostics. |
| [`06`](06_PROJECT_DOCUMENT_MODEL.md) | Project document — `.fvsproj`, schema versioning & amputation rule, AOT-safe JSON, atomic persistence & backup, source integrity, recent projects. |
| [`07`](07_UNDO_AND_HISTORY.md) | Undo/redo — gesture coalescing, ceiling on push, redo invalidation, no-op rejection, immutable state, re-entrancy guard, persistence. |
| [`08`](08_APPLICATION_COMPOSITION.md) | Composition root, service seams, fault tiers (Recoverable/Degraded/Fatal), architecture tests, CI. |
| [`09`](09_DISTRIBUTION_AND_RELEASE.md) | Inno Setup installer, smart (per-file, content-hashed) updates, release gate, release notes & retention, LFS enforcement and the history-rewrite runbook, Authenticode signing & publisher trust, auto-update lifecycle, transactional install/upgrade (elevation trust, Controlled folder access, install UX). |
| [`10`](10_AI_FEATURES.md) | AI features — the seven online features, providers/transport, keys & AI settings, usage & cost lines, the optional Local AI pack (PC tracking), the optional AI Voice (spoken captions, incl. its deliberate preview rules), AI audit rules. |
| [`REBRAND_MIGRATION.md`](REBRAND_MIGRATION.md) | Old→new identity map, old-brand update flow, residue removal, automatic output names. |
