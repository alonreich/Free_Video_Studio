# Offline QA runs

Run from the repository root on Windows with the .NET SDK and the projects' restored packages already available. The A/V cases also need the bundled FFmpeg and libmpv files.

```powershell
$env:FVS_AV_AUDIO = 'null'
$env:FVS_AV_SEED = '137'
$env:FVS_TEST_NATIVE_MPV = '1'
.\tests\run-qa-tests.cmd -NoRestore -EditingWorkflows -Resilience
```

The base run covers project saves, recovery and editor state. `-EditingWorkflows` adds editing models, settings, mocked AI and A/V scenarios. `-Resilience` adds recovery, startup, project safety, migration, export, preview shutdown, accessibility, file browsing, merger speed and simulated audio device tests. The audio clock above is simulated.

Run a single file by adding `-TestFile` and the file name without its extension. Keep the switch that selects its group. Use `-Resilience -TestFile SentinelListTests` to verify the symbols tracked by the build.

```powershell
.\tests\run-qa-tests.cmd -NoRestore -TestFile QaEditorStateTests -SkipKnownDefects
.\tests\run-qa-tests.cmd -NoRestore -TestFile QaEditorStateTests
```

The first command honors known-defect skips. The second runs any marked checks as well. All 17 regression cases from the December 13 editor audit are ordinary tests in both modes. A failing assertion returns a nonzero exit code.

Each run replaces `logs\<TestFile>.log` and rebuilds `logs\<TestFile>\` for that file's TRX, temporary files, settings and diagnostics. An interrupted run leaves an incomplete result. Only the test host uses the scratch directory for temporary files so compiler processes cannot lock it between runs. The runner disables shared user media and restores the caller's environment at exit. Read the summary at the top of the log before the detailed test output.

## Developer notes

- 2026-12-13 · QAAUDIT_05 · Added normal regression coverage for project replacement, recovery, audio selection, playlists, crop saving, merger history, thumbnail identity and malformed metadata. The replacement guard checks saved differences even when the current settings match defaults. See 06 PROJ-CLOSEGUARD (`QaEditorStateTests.cs`, `UxAudit2Tests.cs`, `run-qa-tests.ps1`).
