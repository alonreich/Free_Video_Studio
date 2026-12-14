# REPOSITORY MAP  {#GOV-REPOMAP-FILE}

Where things live. Paths are relative to the repository root. Rules and reading order: [`README.md`](README.md) §0.
File → spec routing: [`INDEX.md`](INDEX.md) §1. Keep this map in step with the code (README §0.3 rule 3).

Session lifecycle:    MainWindow.Project.cs, VideoMergerWindow.Session.cs, Services\ToolLaunchContracts.cs, ToolNavigator.cs,
                      MainWindow.Recovery.cs / MainWindow.Restore.cs, MainWindow.QuickRemove.cs (tool-button right-click Remove, EDITDIRECT_01);
                      tests NewVideoCleanTests.cs, UnneededPromptTests.cs (no needless prompts)
                      (NEWVIDEOGUARD_01, DONECLEAN_01, RECOVERYFULL_01, NEWVIDEOCLEAN_01).
                      Spec: docs/05 SYS-RECOVERY, docs/06 NEWVIDEOGUARD_01, docs/08 COMP-ROOT.

Video import browser: rules in [`04`](04_UI_UX_AVALONIA_SPEC.md) (Video browser, VIDEOBROWSER_01–10, VIDEOPREVIEWSTART_01); stored files in [`05`](05_SYSTEM_LIFECYCLE_STORAGE.md#SYS-STORAGE-TABLE). VideoBrowserWindow.Table, .Places, .Actions and VideoBrowserShell implement the table, local pins, drive list and file commands; `VideoBrowser.StartFolder` is the one start-folder fallback for all three callers.  `App/Controls/VideoBrowser*.cs` serves the editor, merger and crop tool. Tests live in `VideoBrowserTests.cs`, `VideoBrowserResilienceTests.cs`, `VideoBrowserAudit3Tests.cs`, `DesktopPreviewSmoke/VideoBrowserSmoke.cs` and `DesktopPreviewSmoke/VideoBrowserStress.cs` (desktop switches `--video-browser` and optional `--soak`). MpvVideoView owns browser GPU teardown under VIDEOBROWSER_04. VideoBrowserPictures uses a bounded JPEG cache, VideoBrowserWindow.Audio controls local preview sound and VideoBrowserPictureTests covers gestures and cache behavior.

GPU preview texture lifetime: `MpvVideoView.cs` and `PreviewShutdownTests.cs` cover live texture rebuilds ([GPU presentation](04_UI_UX_AVALONIA_SPEC.md#UI-GPUPRESENT2)).

Diagnostic logs: `src/FreeVideoStudio.Core/Infrastructure/BoundedLogFile.cs` handles runtime, build and test writes. `src/FreeVideoStudio.App/Infrastructure/MpvLogCap.cs` batches native player events. See [write limits and retention](05_SYSTEM_LIFECYCLE_STORAGE.md#SYS-LOGGING) (MPVLOGCAP_01, LOGCAP_02).

```text
Solution:             .\FreeVideoStudio.sln
Application project:  .\src\FreeVideoStudio.App\FreeVideoStudio.App.csproj
Core project:         .\src\FreeVideoStudio.Core\FreeVideoStudio.Core.csproj
Core layout:          Core\Project\ (.fvsproj model, ProjectDocumentRepair PROJREPAIR_01, 06) · Core\Undo\ (UndoStack, 07) · Core\Editing\ (edit state, 07 UNDO-EDITSTATE)
                      Core\Ipc\ (named pipes, PipeAccess PIPEAUTH_01, 05 SYS-IPCLIFETIME) · Core\Abstractions\ + App\Abstractions\ (IFaultSink, TaskForget FORGET_01, seams, 08)
                      App\Interop\ (D3D11/WGL interop, 04 UI-GPUSLOT)
Application tests:    .\tests\FreeVideoStudio.App.Tests\FreeVideoStudio.App.Tests.csproj
Core tests:           .\tests\FreeVideoStudio.Core.Tests\FreeVideoStudio.Core.Tests.csproj
FvsVerify tests:      .\tests\FvsVerify.Tests\FvsVerify.Tests.csproj (sentinel checker; CI)
Media checks:         .\tests\MediaPipelineChecks (console: real FFmpeg/GPU export checks; README.md inside)
Voice-over smoke:     .\tests\VoiceOverNativeSmoke (console: native voice capture smoke)
                      VoiceCaptureSessionTests and VoiceOverApplyTests cover final take delivery during Apply (02 AUD-VOICEOVER).
AI bake-off tool:     .\developer_tools\AiBakeOff\AiBakeOff.csproj (AIBAKEOFF_01: developer-only console comparing AI vendors on subject
                      discovery, dense tracking and HUD detection; keys from environment variables only;
                      not in the solution, not shipped)
A/V regression gate:  .\tests\run-av-tests.cmd -> .\tests\FreeVideoStudio.AvRegression.Tests (AVREG_01, section 0.3a):
                      45 scenarios S01-S45 on the real player (PlayerRig/PlaybackProbe) and real exports
                      (ExportRig/Verify/MergerRig) of generated marker media; output in logs\AV_Results (git-ignored).
                      TestHarness.ps1 validates nonempty, complete TRX results and required scenarios; skipped tests fail the gate.
                      TestHarness.Tests.ps1 guards parsing, exclusive runs and allowlisted output cleanup.
A/V gate runner:      .\tests\run-av-tests.ps1 (called by run-av-tests.cmd)
Test output:          .\logs\<Suite>_Results\ ONLY (console.log, <Suite>.trx, work\), one latest copy per suite;
                      verdict in .\logs\Gate_Results\LAST_RESULT.txt (TESTOUT_01, README.md section 0.3b).
                      Helpers: .\tests\TestArtifactDirectory.cs (C#), Enter-SuiteOutput in .\tests\TestHarness.ps1.
All-suite runner:     .\tests\run-all-tests.cmd adds MediaPipelineChecks exports/decoder soak and DesktopPreviewSmoke.
QA audit runner:      .\tests\run-qa-tests.cmd (+ run-qa-tests.ps1, QAAUDIT_04) runs each QA test file with its known-defect tests
                      enabled (FVS_QA_RUN_KNOWN_DEFECTS=1; -SkipKnownDefects leaves them as "QA #n" skips). One result per test file:
                      .\logs\<TestFile>.log; its TRX and scratch in .\logs\<TestFile>\ (replaced each run).
                      Files: Core QaPersistenceChaosTests.cs, App QaEditorStateTests.cs, QaKnownDefect* attributes.
                      -NoRestore uses existing packages. -EditingWorkflows adds editor, settings, AI and A/V scenario files.
                      -Resilience adds project, recovery, import, export, device, shutdown and accessibility tests. See tests/QA.md.
Desktop preview:      .\tests\DesktopPreviewSmoke (real WGL/D3D pixels, seek/resize/detach/shutdown;
                      --speed-editor verifies paused and playing pixels with the main preview open, then verifies return to main playback;
                      --merger runs the actual VideoMergerWindow across three clips added during playback;
                      --silent-middle also covers a clip without audio;
                      --merger-music (MergerMusicSmokeApp.cs) opens the Merger with two session videos, checks the picture shows
                      (MERGERREADYSHOW_01), the NEW CANVAS TEXT strip preview (MERGECANVASTEXT_01), then Add Music → starting point →
                      Play from before the song's start: the picture must move and reach clip 2 (PARTHANDOVER_01)). Requires an unobscured interactive Windows desktop.
                      Output: logs\DesktopPreview_Results, logs\MergerDesktop_Results, logs\MergerMusicDesktop_Results, logs\MergerSilentDesktop_Results.
Export save retry:    .\src\FreeVideoStudio.Core\Media\FinalOutputCommit.cs (03 FFM-EXPORTLIFETIME).
Voice gain binding:   .\src\FreeVideoStudio.App\ViewModels\VoiceOverGainViewModel.cs (02 AUD-VOICEOVER, 04 UI-THEME, 08 COMP-MVVM).
Command launcher:     .\dev.cmd, .\dev_build.cmd, .\build.cmd are one identical wrapper -> build\Bootstrap.ps1 (SDK check/auto-install) + build\app.json (ONECMD_01).
Development runtime:  .\dev.cmd -> build\FvsVerify, then build\DevRun.ps1 + build\DevSandbox.ps1; .dev-run\app (incremental Release managed; a failed build retries once clean, DEVRETRY_01).
                      Core\Infrastructure\DevelopmentEnvironment.cs isolates paths/IPC and blocks installation.
                      Storage defaults and retention: 05 SYS-STORAGE-TABLE (STORAGEPATHS_01). Shared Music/Memes/Downloads; separate TEMP voice files.
                      Helper TEMP: fresh launch GUID folder; locked leftovers deferred (DEVHELPERTEMP_01).
                      Shared production staging: FvsBuild --dev-runtime (DEVPARITY_01); 05 SYS-DEVBUILD.
                      Tests: DevelopmentEnvironmentTests.cs, DevelopmentLaunchTests.cs, tests\DevHarness.Tests\DevSandbox.Tests.ps1.
Local packaging:      .\dev_build.cmd
CI:                   .\.github\workflows\ci.yml (COMP-CI, Release records), lfs-guard.yml (DIST-REPOWEIGHT),
                      upgrade-smoke.yml (UPGRADESMOKE_01). Specs: docs/08 COMP-CI, docs/09 DIST-CIWATCH.
Root config:          .\version.txt, .\Directory.Build.props
Comment removal:      .\developer_tools\CommentRemover\CommentRemover.csproj (folder name differs from the launcher
                      so tab completion of Fin... finds the .cmd)
                      (NOCOMMENTS_02/03; run: .\developer_tools\Find_and_Remove_Comments.cmd from anywhere or double-click it
                      (launcher: cd to the repo root, dotnet run -c Release, pauses only when opened from Explorer,
                      returns the tool's exit code); no arguments; lists every comment (full path, line, text) and asks Y/N
                      before writing; exits 0 done or nothing to do / 1 refused / 2 answered N;
                      all code languages + extra blank lines; Program.cs, Runner.cs, TextRewriter.cs, Languages.cs,
                      CommentScanner.cs (C#), YamlLanguage.cs, ExternalTokenizers.cs (PowerShell/Python);
                      not in the solution, not shipped; removed text in .\docs\CODE_NOTES_App.md, CODE_NOTES_Core.md,
                      CODE_NOTES_Tests.md, CODE_NOTES_Tools.md; tests ArchitectureRuleTests.NoCSharpFileContainsAComment,
                      .\tests\FreeVideoStudio.App.Tests\FvsCommentsToolTests.cs)
Developer helpers:    .\developer_tools\ holds EVERY developer-only tool (DEVTOOLS_01; there is no tools\ folder):
                      BuildLog.ps1, Manual_UnInstall.bat, Redundant_Code_Finder.py, SetConsoleFont.ps1,
                      Pull_Code_files.py, AiBakeOff\, VoiceSamples\, Find_and_Remove_Comments.cmd -> CommentRemover\, local_ai_pack\,
                      ui_sounds\make_ui_sounds.py (regenerates the UI cue WAVs in App/Assets/Sounds, soft\ and crisp\;
                      UISOUNDCUES_01 docs/02 mini-map; pure Python, no ffmpeg),
                      Sanitize.cmd -> Sanitize\ (Sanitize.ps1 + allowlist.txt around a git-ignored copy of
                      ai-sanitize.exe; SANITIZE_01 docs/05 SYS-SETTINGSSCHEMA; also run by the release gate),
                      Sanitize_Check.cmd (read-only leak check run before every commit; README §0.3 rule 6)
                      (developer-only; not shipped; no spec unless named)
Verification tool:    .\build\FvsVerify\FvsVerify.csproj; dotnet run --project build\FvsVerify checks without launching (DEVVERIFY_01)
Sentinel registry:     .\build\sentinels.txt
AI source exporter:   .\developer_tools\Pull_Code_files.py (CODEEXPORT_01; docs/05 SYS-CODEEXPORT).
                      At most ten attachments in a new dated Downloads\free_video_studio subfolder;
                      full text/index, installer and tests, explicit omissions and secret filtering;
                      binary placeholder blocks, git-ignored paths skipped, CODE_NOTES opt-in (CODEEXPORT_02).
                      Known legacy song attribution decoded with its declared encoding; other errors reported.
                      Tests: .\tests\DeveloperTools.Tests\test_pull_code_files.py (Python unittest; CI).
Codec binaries:       .\binaries\ (ffmpeg/ffprobe/mpv, libmpv-2 + av* DLLs; LFS; search order 03 FFM-BINPATH;
                      staged by .\build\FvsBuild\Staging.cs)
Dev signing:          .\ssl-certificate\ (dev root/leaf scripts only; keys and passwords never tracked,
                      05 SIGNLOCAL_01 / SECRETSCAN_01). The keys themselves live OUTSIDE the repo in
                      C:\Software_Development\Projects_Sensitive_Data\FreeVideoStudio\ssl-certificate\
                      (or FVS_SECRETS_DIR; 09 SECRETSDIR_01)
Standalone output:    .\compiled\FreeVideoStudio.exe  (Inno Setup package, NODROPPER_01; holds exactly one local installer; GitHub retains latest 5 releases)
Installer script:     .\build\installer\FreeVideoStudio.iss  (docs/09_DISTRIBUTION_AND_RELEASE.md, DIST-INSTALLER)
App icon:             .\assets\icons\FreeVideoStudio.ico (APPICON_01, docs/09 DIST-IDENTITY)
AV hardening:         NODROPPER_01, NOTEMPEXEC_01, PEIDENTITY_01, UPDATECONSENT_01, NOHIDDENTOOLS_01, NOLOGONHOOK_01,
                      NOMEMREAD_01 (.\src\FreeVideoStudio.Core\Infrastructure\ProcessImage.cs), OPENWITHHOME_01, NOMUIWIPE_01,
                      NOLOCALPORT_01, NOLURKER_01 (docs/05 SYS-AVCLEAN); SIGNDEPS_01, FREETRUST_01, SIGNPATH_01 (dormant), SIGNPATHREJECTED_01 (docs/09 SYS-SIGNING)
Licence & policies:   .\LICENSE (GPL-3.0), .\PRIVACY.md, .\CODE_SIGNING_POLICY.md, .\THIRD_PARTY_NOTICES.md (SIGNPATH_01)
Controlled folders:   .\src\FreeVideoStudio.Core\Infrastructure\ControlledFolderAccess.cs (read-only) +
                      .\src\FreeVideoStudio.App\Infrastructure\ProtectedFolderGate.cs (CFASAFE_01, docs/09 SYS-CFASAFE)
Release gate:         .\build\FvsBuild\ReleaseGate.cs (RELGATE_01: clean + pushed + linted notes + green CI + local
                      tests (RELQA_01) + protected root key (ROOTKEY_01) + no PUBLISH prompt (RELNOPROMPT_01), version commit + tag, undo
                      on failure; the next build.cmd finishes a failed publish, RELRESUME_02) -> GitHubReleasePublisher.cs
                      (--verify-tag, UPGRADESMOKE_01 CI update test before publishing, RETAIN_01/02 old files removed after
                      PRUNEAFTERLATEST_01, pages + notes kept, RETAINCOUNT_01, old-brand alias asset, NOBETA_01).
                      Withdrawn signers: .\build\revoked-signers.txt (REVOKE_01). Upgrade smoke test:
                      .\.github\workflows\upgrade-smoke.yml (UPGRADESMOKE_01). Spec: docs/09 DIST-RELEASEGATE.
Specs (docs/):        01 timeline · 02 audio · 03 FFmpeg export · 04 UI · 05 lifecycle & storage · 06 project document ·
                      07 undo · 08 composition · 09 distribution, signing, updates & install · 10 AI features
                      (routing: README.md §3, INDEX.md).
Release notes:        .\docs\changes.md (technical, '## Unreleased') -> .\docs\CHANGELOG.md (users, '## Upcoming');
                      older releases in .\docs\CHANGELOG_ARCHIVE.md / changes_ARCHIVE.md (RELRECORD_01);
                      parser/lint/promotion .\src\FreeVideoStudio.Core\Infrastructure\ReleaseChangelog.cs
                      (RELNOTES_01..03). Spec: docs/09 DIST-RELEASENOTES.
Update trust:         elevated worker runs only from a protected %ProgramData% copy:
                      .\src\FreeVideoStudio.App\Services\ProtectedWorkerStage.cs (WORKERSTAGE_01, docs/09
                      SYS-UPGRADE-TRUST); Debug-only unsigned override (UNSIGNEDDEV_01); asset hashes + capped
                      decompression (ASSETHASH_01); per-drive space check (UPDATESPACE_01); published patch
                      bases (DELTABASE_01); 6-hourly re-check (RECHECK_01). Tests: ReleaseHardeningTests.cs,
                      ReleaseChangelogTests.cs.

Product display name: Free Video Studio
Naming rule:          Display text uses "Free Video Studio". The installation folder,
                      executable and namespaces use "FreeVideoStudio".
                      Registry identifiers are defined individually by DeploymentFootprint;
                      the application and uninstall keys retain "Free Video Studio".
Application assembly: FreeVideoStudio (root namespace: FreeVideoStudio.App)
Core assembly:        FreeVideoStudio.Core (root namespace: FreeVideoStudio.Core)
Internal tooling retains FvsBuild, FvsVerify and the FVS environment variables.
GitHub repository:    alonreich/Free_Video_Studio (updater + meme sync; old address redirects)
Rebrand record:       docs/REBRAND_MIGRATION.md (old->new map, update flow, output naming)
Previous-brand guard: tests\FreeVideoStudio.Core.Tests\RebrandTests.cs (old name allowed ONLY in
                      LegacyAppDataNames.txt and docs/REBRAND_MIGRATION.md)
Runtime / AOT policy: every project targets net11.0[-windows] (C# 15 default, NET11_01); the shipped app is
                      Native AOT win-x64 (06 PROJ-AOTPOLICY). Guards: tests\FreeVideoStudio.App.Tests\AotSafetyRuleTests.cs
                      + tests\FreeVideoStudio.Core.Tests\IlcCrashRetryTests.cs (ILCCRASH_01 retry scope).
Cleanup boundary:     .\src\FreeVideoStudio.Core\Infrastructure\SafeDirectoryCleanup.cs
                      + tests\FreeVideoStudio.Core.Tests\SafeDirectoryCleanupTests.cs (05 CLEANUPBOUND_01).
Temp cleanup:         .\src\FreeVideoStudio.Core\Infrastructure\TempHousekeeper.cs (startup/exit junk cleanup, TEMPCLEAN_01)
                      + tests\FreeVideoStudio.Core.Tests\TempHousekeeperTests.cs.
Project persistence:  ProjectSession.cs ordered background save/load queue;
                      tests\FreeVideoStudio.App.Tests\AutosaveBackgroundTests.cs (06 PROJECTIO_01).
                      tests\FreeVideoStudio.App.Tests\ProjectSafetyQaTests.cs (QAREG_01: save/open/undo/recovery regression
                      tests from the 2026-11-22 QA audit) + UiQaFixTests.cs (SHAREFAIL_01, ESCDIALOG_01, FONTMIN_01, MENUDEDUPE_01, OPENVIDEO_01).
UI accessibility:     tests/FreeVideoStudio.App.Tests/UiAccessibilityAuditTests.cs checks dial automation, tour focus/keys and action names (04 UI-SAFEGUARDS / UI-COACH).
Editor helpers:       src\FreeVideoStudio.App\Infrastructure\ZoomBoxSnap.cs (zoom-box edge-and-centre guides/snap, also while resizing; Alt/Ctrl off; 01 TL-ZOOM, 04 UI-GRANULAR),
                      src\FreeVideoStudio.App\Infrastructure\PreviewKeySeek.cs (arrow-key step, 04 UI-GRANULAR),
                      src\FreeVideoStudio.App\Infrastructure\FinalLayoutPreview.cs + MainWindow.FinalLayout.cs (final-layout boxes, FINALLAYOUT_01),
                      src\FreeVideoStudio.App\Infrastructure\HudSnapshots.cs + HudPreviewController.cs (50% overlay snapshots in the phone preview, 3 background rounds, HUDSNAP_01; tests in App HudSnapshotTests.cs),
                      src\FreeVideoStudio.Core\Media\HudElements.cs + App MainViewModel.Hud.cs, HudToggleItem.cs, HudElementDefaultRow.cs, MainWindow.HudToggles.cs,
                      HudChoiceMemory.cs, CropToolWindow.ProfileKind.cs (per-element mask overlay switches, HUDELEMENTS_01 / HUDREMEMBER_01;
                      tests in Core HudElementsTests.cs and App HudSwitchboardTests.cs),
                      src\FreeVideoStudio.Core\Media\TeammateHpDetector.cs + TeammateScanCache.cs + App MainWindow.TeammatesAuto.cs
                      (automatic per-video teammates HP check, TEAMAUTO_01; tests in Core TeammateHpDetectorTests.cs and App HudSwitchboardTests.cs),
                      src\FreeVideoStudio.Core\Media\ShareCover.cs (92% chat-safe cover frame, SHARECOVER_01; tests in Core ShareCoverTests.cs);
                      tests\FreeVideoStudio.App.Tests\OwnerRequestBatchTests.cs covers the zoom snap, arrow step, final layout, AI picker closer view,
                      the Finished dialog VIDEO MERGER offer and the music wizard's merged preview.
UI/UX audit tests:    tests\FreeVideoStudio.App.Tests\UxAuditTests.cs (04 EXPORTCLOSE_01, CROPSAVEERR_01, SEGROWTHEME_01/SEGROWA11Y_01),
                      UxAudit3Tests.cs (04 HWSTATUS_01, RAILCONTRAST_01, SHEETFOCUS_01, EXPORTCANCEL_02, MAINWORDING_01),
                      UxAudit4Tests.cs (04 UI audit 4: UIWORDS_03, ERRDETAILS_01, MERGERCLEARUNDO_01, TOOLSWITCHNOASK_01, OPENKEYS_01, SETAITOP_01),
                      UxAudit5Tests.cs (04 NOTICESOLID_01, NOTICEKINDS_01, ZOOMSTYLEPREVIEW_01, ZOOMGLIDEWARN_01),
                      UxAudit6Tests.cs (04 UI audit 6: SPEEDCLOSEASK_01, FINISHWORDS_01, FINISHWARN_01, ERRNEXT_01, EXPORTMENU_01, GRAPHTOKENS_01),
                      UxAudit7Tests.cs (04 UI audit 7: MERGERESTOREESC_01, AIUNREACHONE_01, SHORTCUTTIP_01),
                      SettingsAudit7Tests.cs (04 Settings audit 7: SETCOPY_04).
                      tests\FreeVideoStudio.App.Tests\UiAuditFixTests.cs (04 THEMETOKENS_01, FONTTOKENS_01, CAPTIONEDIT_01, ERRPLAIN_01; 02 VOFAST_01).
                      Plain-English errors: src\FreeVideoStudio.App\Infrastructure\UserFacingError.cs (04 UI-SAFEGUARDS).
Legacy identity:      .\src\FreeVideoStudio.Core\Infrastructure\LegacyAppDataNames.txt (migration only)
Storage migration:    docs/05_SYSTEM_LIFECYCLE_STORAGE.md, SYS-REBRAND
Residue removal:      docs/05_SYSTEM_LIFECYCLE_STORAGE.md, SYS-REBRAND-SWEEP (REBRAND_02,
                      .\src\FreeVideoStudio.Core\Infrastructure\LegacyResidueSweep.cs)
Packaging identity:   docs/09_DISTRIBUTION_AND_RELEASE.md, DIST-IDENTITY
Old-client alias:     docs/09_DISTRIBUTION_AND_RELEASE.md, DIST-SPLIT (REBRAND_03, created
                      transiently by .\build\FvsBuild\GitHubReleasePublisher.cs, never kept in obj\)
Output file names:    docs/03_FFMPEG_EXPORT_PIPELINE.md, FFM-OUTNAME (OUTNAME_01,
                      .\src\FreeVideoStudio.Core\Media\OutputFileNaming.cs)
                      Defaults: FreeVideoStudio-N.mp4 (Main App), FreeVideoStudio-merged-N.mp4 (Merger, SETNAMEONE_01);
                      rescued: FreeVideoStudio-RECOVERED-*, Merged-Videos-RECOVERED-* (fixed prefixes, unchanged)
Settings › Files & Folders: ONE save folder + ONE file name for both tools (SETFOLDERONE_01,
                      SETNAMEONE_01; MainOutputBaseName), docs/04_UI_UX_AVALONIA_SPEC.md,
                      UI-SETTINGS-ABOUT (.\src\FreeVideoStudio.App\Controls\SettingsWindow.Output.cs)
Meme library:         .\meme\ holds the cloud catalog of videos and pictures; the former .\mp4\ and .\jpeg\ folders are retired
                      (MEMEFOLDER_01). Cloud sync lists repo meme/ via git/trees (MEMESYNC_01..03);
                      synthetic repo starter meme fixtures are staged from .\build\starter_meme\ to starter\meme
                      and match .\src\FreeVideoStudio.App\Infrastructure\MemeAssets.cs StarterFiles
                      == .\build\FvsBuild\Staging.cs StarterMeme (STARTERLIST_01, MemeLibraryTests).
                      Spec: docs/03_FFMPEG_EXPORT_PIPELINE.md, FFM-MEMELIB.
Song library:         .\mp3\ holds ALL songs (openly licensed / no-copyright only), plus attribution notes (.txt)
                      where a credit exists; the installer ships only the openly licensed starter songs (OSSMEDIA_01, docs/03 STARTER_01).
                      Downloadable library songs prefixed with '!_' or accompanied by .txt credentials
                      provide copyright attribution for YouTube/TikTok to prevent automatic audio muting
                      (ATTRIBUTION_01, MusicAttributionHelper.cs, MusicAttributionDialogWindow.axaml).
Folder names:         never contain spaces - %ProgramFiles%\FreeVideoStudio, Videos\FreeVideoStudio\Memes
                      (NOSPACE_01, MEMEFOLDER_02). Old spaced folders are migrated automatically.
                      Spec: docs/05_SYSTEM_LIFECYCLE_STORAGE.md, SYS-NOSPACE.
Add Music wizard:     .\src\FreeVideoStudio.App\MusicWizardWindow.axaml(.cs) + .Playlist.cs (song browser, midpoint audition, stale-load guards, coverage)
                      + .SongLane.cs (song bar with START/END edges; hidden lane) + .History.cs (undo)
                      + .Steps.cs (three-step navigation, per-occurrence part editing, coverage question, Sound reset)
                      + .SoundPreview.cs (export-rendered sound on Check & finish, SOUNDMIX_01)
                      + .PartAxis.cs (proportional video/music lanes, animated cuts, PARTAXIS_01 / PARTCUT_01)
                      + .Guide.cs (gap warning overlay, first-time start-point demo, GAPWARN_01 / PARTDEMO_01)
                      + .AiAutoFit.cs (cloud AI song auto-fit: AI picks a song by NUMBER, start point measured
                      locally from the song's loudness, visible steps + seconds counter + cancel, 45 s / 120 s
                      limits — AIMUSIC_HONEST_01 / AIMUSIC_START_01 / AIMUSIC_PROGRESS_01) + .Scan.cs (folder scan & probes) +
                      .Controls.cs + .Merger.cs (Merger-launched wizard) +
                      ViewModels\MusicWizardViewModel.cs (bound state). Three steps: Choose a song -> Select music starting point
                      -> Check & finish (MUSICWIZ3_01); repeated songs are separate occurrences (MUSICOCC_01). One song list, every song with its chosen part (PLAYLIST_01, MUSICWIN_01),
                      laid out by Core\Media\MusicBedPlan.cs with the export's crossfade from
                      Core\Media\MusicCrossfade.cs (XFADEPLAN_01); pure list maths in Core\Media\MusicPlaylist.cs.
                      Coverage handoff: .Playlist.cs maps output coverage to source endpoints (MUSICEND_01).
                      Saved windows: MusicWizardResult.Plan.cs (MusicStartsSeconds / MusicEndsSeconds, ToBedTracks).
                      Merger EDIT/REMOVE + named song blocks: VideoMergerWindow.MusicButton.cs (MERGERMUSIC_01/02).
                      Merger NEW CANVAS TEXT: VideoMergerWindow.CanvasText.cs + Core\Media\MergerCanvasText.cs (MERGECANVASTEXT_01).
                      Specs: docs/02 AUD-DIALOGS / AUD-MUSICWIN / AUD-MUSICFADE, docs/04 UI-MUSICWIZARD.
Background filmstrip: .\src\FreeVideoStudio.App\Services\WholeVideoFilmstrip.cs (whole-video quick + fine takes, WHOLESTRIP_01).
Review timeline:      .\src\FreeVideoStudio.App\Controls\ReviewTimelineRuler.cs (Check & finish time ruler + song blocks).
Window placement:     .\src\FreeVideoStudio.App\WindowPlacement.cs (maths), WindowBoundsHelper.cs (remembered windows),
                      Controls\DialogFit.cs (every dialog); defaults table 04 UI-WINPLACE (WINPLACE_01);
                      tests\FreeVideoStudio.App.Tests\WindowPlacementTests.cs.
Meme picker:          .\src\FreeVideoStudio.App\Controls\MemePickerWindow.axaml(.cs) (MEMEPICK_01..07, MEMEFLOW_01)
                      + Controls\MemePlacementPreview.cs (live preview, drag position) + ViewModels\MemeChoiceViewModel.cs
                      + Infrastructure\MemePickerPrefsStore.cs (favourites, recent, separate mode defaults); docs/04 UI-MEMESELECT / UI-MEMEFLOW.
                      + Controls\MemePartRange.cs (two trim handles), MemePickerContext.cs (pending landing/render contract),
                      + Controls\MemePickerWindow.Preview.cs (embedded result rendered via existing export workers; owned temporary files),
                      + VideoMergerWindow.MemePreview.cs (candidate merged EDL/music render). Tests: MemeWorkflowTests.cs (picker cancellation and cleanup), ProjectSafetyQaTests.cs (picker, editor history and project reload), MemeResultRenderTests.cs (real single and merged picture/audio).
                      + ProjectSafetyQaTests.MemeExport.cs drives Main Add meme and Speed Editor Change through save/reopen, then checks full-screen and corner export durations, frame regions and audio tones.
Memes (MEMEAUDIT_01): Core\Media\MemeTransitions.cs (full-screen cut/fade/zoom, corner fade/slide),
                      GranularSpeedEditorWindow.Memes.cs / .MemeBands.cs (editor memes, corner drag, list, keys, selected thumbnail + Preview/Change/Remove),
                      GranularSpeedEditorWindow.Guide.cs (next-step line above the video, freeze lengths revealed with a left-to-right glow),
                      MainWindow.Memes.cs (ordinary placements from the main Add meme button, legacy markers, candidate payload);
                      MainWindow.QuickStart.cs (start screen: drop-card click, AI Kill Tracker switch, AI setup tip, dev-only
                      WIPE ALL DATA & RESTART via Services\DevFactoryReset.cs, DEVRESET_01; docs/04 UI-AIEASE);
                      tests: Core MemeAuditTests.cs, App MemeAuditAppTests.cs. Specs: docs/01 TL-MEME, docs/04 UI-MEMEFLOW (click/action guide + validation), docs/03 FFM-MEMECONCAT /
                      FFM-MEMECORNER / FFM-MEMEPREVIEW, docs/04 UI-MEMESELECT, docs/06 PROJ-SCHEMA (schema 7).
Speed Editor desktop: tests/DesktopPreviewSmoke/SpeedEditorSmokeApp.cs (--speed-editor; real GPU preview of the Speed Editor: startup pixels, live zoom move/resize, repeated play/pause, shutdown, main preview resumes; PREVIEWSPEED_02).
AI captions desktop:  tests/DesktopPreviewSmoke/AiCaptionsSmokeApp.cs (--ai-captions; real Speed Editor, scripted AI, the four endings of a run; AIOUTCOME_01).
UI cue sounds:        App/UiSoundEffect.cs + App/Assets/Sounds/*.wav (Current) + soft/*.wav + crisp/*.wav, embedded as UiSound[.style].<cue>.wav;
                      12 cues x 3 styles, leveled to -29 dBFS (UISOUNDLEVEL_01, UISOUNDCUES_01, UISNDRETRY_01); Settings › Sound & Music › Sound effects;
                      Infrastructure/SnapCue.cs; tests UiSoundLevelTests.cs, UiSoundCueTests.cs, UiSoundDeviceRetryTests.cs.
Audio layout/tracks:  Core/Media/AudioLayout.cs, AudioStreamInfo.cs, AudioTrackChoice.cs + App/Controls/AudioTrackDialogWindow (AUDIOLAYOUT_01 /
                      AUDIOTRACK_01, docs/02 AUD-LAYOUT, docs/03 FFM-AUDIOLAYOUT; gate AV S49); Windows mixer: Infrastructure/WindowsAudioSessionSync.cs +
                      SessionVolumeMirror.cs (VOLSYNC_01, AUDIODUCK_01). Live music fades: Core/Media/MusicPreviewEnvelope.cs (MUSICPREVIEWFADE_01, AV S48).
FFmpeg filter paths:  Core/Media/FfmpegFilterPath.cs, one escaping rule for every path inside a filtergraph (FILTERPATH_01, docs/03 FFM-CAPTIONS).
Freeze sound:         Core/Media/FreezeSoundEffect.cs + Core/Assets/FreezeSounds/*.wav (Church_Bell with ring-out, default, plus Church_Bell_Mid / Church_Bell_Late; Cinematic_Dramatic_Slow-Down
                      spliced to the hold; picked in Settings › Sound & Music; one render for export and preview; music duck/carve/underwater,
                      FREEZESFX_05 / FREEZEMUSIC_01, docs/02 AUD-FREEZESFX; gate AV S44-S45);
                      Services/FreezeSoundPreview.cs plays it in the Speed Editor, the Voice-Over Studio live hold and the Settings Play button (FREEZESFX_02/05, FREEZEPARITY_01);
                      Core/Media/VideoLoudnessCache.cs keeps the uploaded video's loudness so the sound sits at 83 % of it (FREEZELEVEL_01);
                      MainWindow.FreezeSound.cs plays it in the Main App's live preview (FREEZEPARITY_01);
                      MusicWizardWindow.FreezeSound.cs and VideoMergerWindow.EdlPreview.cs play it in Add Music and the Video Merger (FREEZEPARITY_02).
UI stall watchdog:    App/Infrastructure/UiStallWatchdog.cs + Core/Infrastructure/BlockingCallTracker.cs → <Logs>\ui_stalls.log (UIWATCHDOG_01, docs/05 SYS-LOGGING).
Voiceover gain:       Core/Media/VoiceOverLevel.cs; Controls/VoiceOverGainSlider.cs + VoiceOverWindow.Volume.cs.
Preview layers:       Controls/MusicBedPreviewPlayer.cs (music in Main/Speed Editor/Voice-Over previews), Models/EditorPreviewLayers.cs,
                      Core/Media/BedPreviewFollower.cs, AudioPlayerClock.cs, PreviewSpeedGovernor.cs, PreviewTimeMap.cs
                      (PREVIEWLAYERS_01 / PREVIEWSPEED_01 / MUSICSYNC_03, docs/02 AUD-PREVIEWSYNC); gate AV S39-S43
                      (tests/FreeVideoStudio.AvRegression.Tests/Scenarios/S39_S43_*.cs, Infrastructure/Screens.cs).
                      S15 measures the Speed Editor governor through each speed block. S42 checks the active audio backend on both players.
                      MpvVideoView.CreateNativePlayer sets audio-buffer 0.05 s, which sizes every speed-change transient (PREVIEWSPEED_03).
                      0–150% across previews/export; schema 8 take gain (VOLEVEL_01, docs/02 AUD-VOICEOVER, docs/06 PROJ-SCHEMA).
AI features:          Services\Ai*.cs (AiVisionProviders.cs, AiHttpHelper.cs, AiCostEstimator.cs, AiMusicAutoFitService.cs,
                      AiViralPostService.cs, AiEliminationTrackerService.cs, AiUsageMeter.cs, AiJsonSchema.cs, AiFfmpeg.cs,
                      AiAnswerGuard.cs, AiReasoningPolicy.cs, AiRunApproval.cs, AiPreflight.cs, AiResultCache.cs,
                      AiAnswerDiskStore.cs, AiDiagnostics.cs, AiKeyHealth.cs (AIKEYHEALTH_01), AiAccountFix.cs (AIFIXFLOW_01), AiPickerFrameSource.cs (AIPICKSERVICE_01), AiModeSetupService.cs (AIMODESERVICE_01), AiStatusLine.cs (AISTATUSLINE_01), AiKeyStartupCheck.cs (AIKEYSTARTUP_01), AiThinkingCalibration.cs (AITHINKCAL_01), ChatGptAuth.cs + ChatGptPlanTransport.cs (Sign in with ChatGPT, CHATGPTSIGNIN_01); AIAUDIT_04 docs/10 SYS-AIAUDIT4;
                      AIAUDIT_05 docs/10 SYS-AIAUDIT5, tests AiAudit5Tests.cs; AIAUDIT_06 docs/10 SYS-AIAUDIT6: AiFrameCrop.cs (pop-up close-ups, off unless FVS_AI_KILLCROP=1), AiUsageReport.cs (estimate vs used; developer_tools\AiBakeOff --usage-report), tests AiAudit6Tests.cs + Core PopupRegionTests.cs; AIQA_07 docs/10 SYS-AIQA7: tests AiQaAudit7Tests.cs: refusals, ChatGPT stream end, decimal boxes, song tags, Local AI processor fallback); AIQA_08 docs/10 SYS-AIQA8: tests AiQaAudit8Tests.cs: ChatGPT-plan refusals and in-stream failures, unrecognised commentary answers (AIPLANREFUSAL_01, AIPLANFAIL_01, AICOMMSHAPE_01, LOCALAISWAP_01; fixed); AIINTEG_01 docs/10 SYS-AIINTEG: tests AiIntegrationFixTests.cs: plan sign-in texts, PC tracking in every mode, bigger commentary parts, cloud-only look, busy fallback, free Google gate,
                      Core\Diagnostics\SecretRedactor.cs; Services\IAiVisionProvider.cs, Services\CommentaryPersonality.cs, Infrastructure\SecretProtector.cs (DPAPI, KEYPROTECT_01);
                      Core\Media\Caption*.cs. Vendors Gemini / Claude / OpenAI; default models: AIMODELS_02.
                      Canonical feature map + tags: docs/10_AI_FEATURES.md SYS-AISETTINGS (AIAUDIT_01).
                      Specs: 01 TL-AITRACKING / TL-AIHUD / TL-CAPTIONS, 02 AUD-MUSICWIN, 03 FFM-CAPTIONS,
                      04 UI-AIZOOM / UI-AIHUDWAND / UI-AICOMMENTARY / UI-MUSICWIZARD / UI-MERGER-MULTISELECT, 10 SYS-AISETTINGS.
                      Secret guard: tests\FreeVideoStudio.App.Tests\SecretLeakTests.cs (SECRETSCAN_01) — never commit
                      keys, .pfx, *.key.pem or *.password.txt.
Local AI (optional):  Core\LocalAi\ (OrtRuntime.cs ONNX Runtime C API, LocalAiGpu.cs dedicated-GPU check, LocalAiPack*.cs pinned pack + check,
                      Sam2BoxTracker.cs, LocalSubjectTracker.cs, LocalTrackingMath.cs, LocalSubjectDiscovery.cs, YoloOnnxDetector.cs,
                      Voice\ = AI Voice groundwork: KokoroVocab/KokoroVoice model input, EnglishG2P + EnglishLetterToSound + IpaToMisaki +
                      SpokenNumbers + PronunciationLexicon text-to-phonemes (with stress for emphasised words), SpokenWords (words as said, the
                      one spoken-length count), LocalVoicePack(+Files) pinned voice pack, KokoroSynthesizer GPU speech + pauses + silence trim
                      + WAV, Narration + NarrationBuilder captions -> cached narration take, 10 SYS-LOCALVOICE),
                      Core\Media\VoiceDuck.cs (voice/narration game dip), Core\Media\SceneCutDetector.cs,
                      RawVideoFrameReader.cs, HudOverlayEventDetector.cs (Kill Tracker on-screen check);
                      Services\LocalAiPackService.cs, LocalTrackingService.cs, LocalVoicePackService.cs (AI Voice pack + speech), NarrationService.cs, NarrationPreview.cs (AI voice in live previews), VoiceLineShortener.cs,
                      LocalAiRuntimeHost.cs (one shared ONNX Runtime); Controls\SettingsWindow.LocalAi.cs, Controls\LocalAiDownloadWindow.cs + LocalVoiceDownloadWindow.cs (ask-to-download),
                      pack builder developer_tools\local_ai_pack\ (Make_Local_AI_Pack.cmd -> make_pack.ps1,
                      export_sam2_onnx.py, build_pack.py; output in out\, git-ignored, used by the A/V gate);
                      AI Voice pack builder developer_tools\local_voice_pack\ (Make_Local_Voice_Pack.cmd -> make_voice_pack.ps1,
                      patch_kokoro_dml.py DirectML fix; output in out\, git-ignored, used by the A/V gate);
                      AI Voice listening samples developer_tools\VoiceSamples\VoiceSamples.csproj (render/compare/probe on the real pack;
                      output logs\VoiceBefore_Results, VoiceAfter_Results, VoiceCompare_Results, VoiceProbe_Results; not in the solution). Installed pack: %LocalAppData%\FreeVideoStudio\LocalAi\v1.
                      Controls\OwnerSizedDialog.cs (90%-of-owner first size, DIALOG90_01). Published pack: GitHub pre-release localai-v1.
                      Specs: 01 TL-LOCALTRACK, 10 SYS-LOCALAI, 10 SYS-LOCALAIGPU, 10 SYS-LOCALVOICE, 09 DIST-LOCALAIPACK.
AI ease of use:       Controls\AiZoomStartWindow.cs (AI Zoom start choices: Cloud AI Model vs Local AI Model (100% Free); AiZoomModels = Settings filter),
                      Controls\AiSubjectPickerWindow.axaml(.cs/.Correction.cs/.FrameView.cs/.FinalShot.cs/.Session.cs/.Pictures.cs) (.Session.cs: one-screen mark → track → review; .Pictures.cs: 3–6 code-built pictures, Refresh, ask-again on unsure moments; AIZOOMWIZARD_01 wizard, AIPICKERELLIPSE_01 glowing red oval target selection & guided AskManualDescriptionAsync failover; .FrameView.cs: per-picture zoom/pan, portrait 2:3 view, Next Image, editor-sized window; .FinalShot.cs: YOUR VIDEO box and ZOOM LEVEL panel),
                      Controls\AiZoomReviewPanel.cs (review player shared by the picker and the preview modal),
                      Controls\AiMultiBlockZoomWindow.cs & Services\MultiBlockZoomPlan.cs (multi-block batch queue, atomic apply),
                      Controls\AiZoomPreviewModalWindow.cs (AI Zoom preview modal dialog for Cloud / box / batch runs, Stage 3 review Keep/Fix Tracking/Discard, AIPREVIEW_01),
                      Controls\DialogChrome.cs (title bar for code-built dialogs), tests\FreeVideoStudio.App.Tests\AiWorkflowFixTests.cs.
                      Spec: 04 UI-AIEASE / UI-AIZOOM, 07 AIUNDO_01.
AI setup:             Controls\AiModeWindow.cs ("How should AI work?": PC only / Online only / Both; opens over its owner, not remembered), Services\AiSetup.cs
                      (AiMode, AiCapabilityPolicy, AfterPackRemoved, setup-complete check), Controls\AiSetupWizardWindow.axaml(.cs)
                      (resizable FitWizardWindowBounds, tracks AiSetupWizardBounds, key step, no company pre-picked);
                      Settings › AI › How AI works — Change…. Spec: 04 UI-AIMODE (AIMODE_01), 10 SYS-AICAPABILITY (AICAPABILITY_01).
AI plans & switch:    Services\AiCliBridge.cs (runs the user's own Claude Code / Codex / Gemini CLI instead of a key), Services\AiFallback.cs
                      (JobState holds each job's switches; wraps AiVisionProviders.Get), Services\AiProviderSwitch.cs (one AI for the whole app),
                      Services\AiToolUpdates.cs (out-of-date banner, official update commands), Controls\AiConnectWindows.cs (chooser, plan
                      agreement, keep-going dialog, red update banner), MainWindow.AiProvider.cs (menu AI), Controls\AiChooserButton.cs
                      ("AI: … · Change…" inside the AI ZOOM and AI CAPTIONS dialogs);
                      tests AiSubscriptionBridgeTests.cs. Spec: 10 SYS-AISUBPLAN (AISUBPLAN_01, AICLIPICTURES_01), 04 UI-AIEASE.
AI limits & accounts: Services\AiLimits.cs (5-hour / weekly / daily / credit limit and reset time, capped-until ledger ai-limits.txt),
                      Services\AiConnections.cs (main connections + extra Claude accounts, best-first ranking, user order),
                      Services\AiReadiness.cs (background check at job start, once an hour), Services\AiJobSteps.cs (saved
                      [VERBOSE]/[RAW]/[STAGING]/[FINAL] job steps in ai-jobs, resume), Controls\AiAccountsWindow.cs (AI accounts…,
                      unfinished-job notice); tests AiCapFalloverTests.cs. Spec: 10 SYS-AICAPFALLOVER (AICAPFALLOVER_01), 04 UI-AIEASE.
AI progress:          Services\AiProgress.cs (stages, time left, ambient tracker, request timing), Controls\AiProgressPanel.cs (the big
                      bar, compact chip form), AvaloniaApp.axaml AppAiComputerIconGeometry + Button.AiFeature (AI icon);
                      tests AiProgressAndAiButtonsTests.cs. Spec: 10 SYS-AIPROGRESS (AIAUDIT_12), 04 UI-AIPROGRESS.
AI game sound review: Services/CommentarySound.cs, CommentaryEditorial.cs, CommentaryService.cs, CommentaryOutcome.cs, GranularSpeedEditorWindow.AiCommentary.cs and CommentaryNoRoomTests.cs (10 SYS-AIEDITORIAL, AIGAMEREVIEW_01).
AI story captions:    Services\CommentaryStory.cs (whole-video story pass, joined-clip parts, AISTORY_01), GranularSpeedEditorWindow.AiCommentary.cs
                      (MergePieces: whole merge as one video, AIMERGEWHOLE_01), VideoMergerWindow.CaptionGuard.cs (wipe-or-undo on clip
                      list change, MERGECAPWIPE_01), Services\CommentaryPacing.cs (gap and repeat rules, AIPACING_01),
                      Services\CommentaryEditorial.cs (which lines to keep and where: event vs line time, protected sound, 10 s quiet
                      rule, style moments, rewrite pick, AIEDITORIAL_01), Services\CommentarySound.cs (PC sound check for picture-only
                      AI, AISOUNDGAP_01), GranularSpeedEditorWindow.VoiceVolume.cs
                      (AI VOICE slider, VOICEVOLUME_01); tests CommentaryStoryTests.cs, CommentaryPersonalityTests.cs, CommentaryServiceTests.cs.
                      Services\CommentaryOutcome.cs (what a run without captions tells the user, AIOUTCOME_01) + CommentaryNoRoomTests.cs.
                      Spec: 10 SYS-AIINTEG, 10 SYS-AIEDITORIAL, 04 UI-AICOMMENTARY.
AI captions review:   Controls\AiCaptionReviewWindow.cs (Check captions list: play, edit, move, add, delete, voice and look, keep/throw away),
                      GranularSpeedEditorWindow.CaptionReview.cs (editor as ICaptionReviewHost), Services\VoicePronunciationHints.cs
                      (edited lines' text back to the AI for how to say them), Core Media\CaptionReviewEdits.cs (pure line edits);
                      whole-video story + profile in CommentaryStory.cs (CommentaryExamine) and CaptionModel.cs (CommentaryProfile);
                      tests AiCaptionReviewTests.cs, CommentaryWholeStoryTests.cs, AiAudit13Tests.cs, AiAudit14Tests.cs, AiAudit15Tests.cs, AiAudit16Tests.cs, AiAudit17Tests.cs, AiAudit18Tests.cs. Spec: 10 SYS-AICOMMWHOLE, 10 SYS-AIAUDIT13, 10 SYS-AIAUDIT14, 10 SYS-AIAUDIT15, 10 SYS-AIAUDIT16, 10 SYS-AIAUDIT17, 10 SYS-AIAUDIT18,
                      04 UI-AICOMMENTARY, 04 UI-AIAUDIT13.
AI commentary checks: CommentaryTimingTests (in CommentaryServiceTests.cs) replays the selected water crossing and pedestrian junction through Generate.
                      VoiceFitOrderTests and LocalVoiceModelTests measure the voice boundary. MergeVoiceTests decodes the FFmpeg narration channel.
                      The developer-only local video trial, pinned assets, cold/warm measurements and listening pairs are recorded in 10 SYS-AICOMMREUSE and SYS-LOCALVOICE.
AI captions reuse:    Services\CommentaryEvidence.cs (in-memory story pictures, part media and sound checks, single-flight, 160 MB /
                      30 min, AICOMMREUSE_01); story reuse key and early part preparation in CommentaryService.cs; tests
                      CommentaryReuseTests.cs, opt-in benchmark CommentaryBenchmarkTests.cs (AICOMMBENCH_01, results in
                      logs\App_Results\work\CommentaryBench\). Spec: 10 SYS-AICOMMREUSE.
                      Commentary review evidence in logs\CommentaryReview_Results\work\ includes the paired voice reels and cue sheet,
                      Everyday speech sample and measured gaps, and the local-model trial. See 10 §§10.7, 15.1 and 16.6.
```
Smart Zoom bounds/framing: GeminiTrackingService.CandidateFrameTimes and GranularSpeedEditorWindow.AiZoom enforce the selected interval; LocalTrackingService bounds motion bursts; AiTrajectorySmoother shares tighter zoom and bottom-HUD clearance across all engines (AISEGMENTONLY_01 / AIHUDCAMERA_01); AiZoomPreviewModalWindow provides dedicated preview dialog (AIPREVIEW_01).

Music browser tests: tests/FreeVideoStudio.App.Tests/MusicBrowserTests.cs, MusicWizardStepsTests.cs, MusicWizardPartAxisTests.cs, MusicWizardFlowTests.cs (02/04 MUSICBROWSE_01, MUSICWIZTEST_01).

Audio output guard: UiThreadBlockingTests (02 NAUDIO3OUTPUT_01, AUD-IPCSTATE; 05 SYS-WINSTATE).

Frame-decode cancellation: tests/FreeVideoStudio.Core.Tests/LibAvFrameDecodeTests.cs (03 FFM-LIBAVFRAME, FRAMECANCELISO_01).
