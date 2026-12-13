# Interactive desktop preview regressions

Run from the repository root on an unlocked Windows desktop with hardware preview available.
Keep the test window visible until it closes; another window covering the sampled preview makes
the merger check fail with an explicit obstruction message.

```powershell
dotnet run --project tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj -c Release
dotnet run --project tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj -c Release -- --merger
dotnet run --project tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj -c Release -- --merger --silent-middle
dotnet run --project tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj -c Release -- --speed-editor
dotnet run --project tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj -c Release -- --merger-music
dotnet run --project tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj -c Release -- --ai-captions
dotnet run --project tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj -c Release -- --video-browser
```

`tests/run-all-tests.cmd` includes all seven checks. The ordinary full A/V gate does not run this
interactive tier; its null-video player tests cannot prove which pixels the desktop displays.

- The browser verifies picture preparation, export pause and resume, local sound across clips, slider fade, field alignment and multi-file cancellation. Add `--verify-recycle` only for an intentional Windows Recycle Bin check. This creates three disposable clip copies, recycles one directly and two after confirmation, and checks the count. It never empties the bin. The stress disk budget includes cached JPEGs and preferences.
- The video browser check sets the preview start to Halfway in memory only (`SettingsManager.ReplaceInstanceForTests`, VIDEOPREVIEWSTART_01) and expects the lime middle third of the red/lime/blue fixture, proving the start point reaches the player. It needs a desktop whose pixels can be read; a locked or remote session reads `FFFFFFFF` and fails the frame check.
- The video browser stress loop measures the process after warm-up and each of two consecutive batches of twelve open/close cycles with 100 selections each. It permits at most one live window reference, 16 MiB managed growth, 128 MiB private growth, 64 extra handles, 4 KiB of extra UI state and 20% of one CPU core over two seconds after closing. It checks exclusive access to both clips each time. Growth limits apply to each batch and the whole run. Add `--soak` after `--video-browser` for six batches (72 opens and 7,200 selection changes). The warm-up checks hardware presentation when configured, at least 1.5 seconds of playback progress over two seconds and at most 1.5 CPU cores on the 640×360 60 fps fixture.
- The video browser check opens a real modal picker repeatedly and verifies muted playback, the video frame, seeking, cancelling, missing files, folder memory, selection and file release. It samples the picker window directly when another window covers the preview.
- The Speed Editor check opens a real main video view and the production `GranularSpeedEditorWindow` on a 1080p hardware-decoded clip: Play must move the editor's playhead at the edit's 1.1x, closing must finish with a verified teardown and the main preview must play afterwards (PREVIEWSPEED_02: a speed command sent while the editor's GPU pipeline was loading froze its preview).
- The Speed Editor test also samples its opening frame (blue center) and a later playing frame (green center) directly from the desktop so an advancing clock with a black picture fails.
- The Speed Editor test then moves the live slow-zoom box and shrinks it by dragging a corner through the production pointer handlers. It checks eight play/pause cycles, requires playback to advance after every resume, checks dispatcher responsiveness, and samples the final paused frame.
- The merger-music check (MERGERREADYSHOW_01 / MERGECANVASTEXT_01 / PARTHANDOVER_01) opens the production `VideoMergerWindow` the way the Main App does after two exports (`MergerLaunchContext.InitialClips`) and fails if the "no video" screen stays up or the picture is missing; switches NEW CANVAS TEXT on and samples a clean black strip over the tall clip's top; then opens Add Music from the merger, picks a song with a 3 s quiet start and presses Play at 0:00 on Select music starting point. The wizard's video must start moving once the song reaches its start and must show the second clip's colour after the join (the field bug: frozen picture while the music played).
- The AI captions check (AIOUTCOME_01) opens the production Speed Editor with throw-away settings and a scripted AI (nothing is sent online), presses the real buttons and checks four endings: no suggestion fits, no suggestions, the AI fails, and one line fits and opens the review. Existing captions must stay until KEEP. It saves a picture of each window in its work folder.
- The default check exercises the production WGL/D3D video control, paused seeks, playback,
  resize, detach/reattach and repeated shutdown.
- The merger check opens the production `VideoMergerWindow`, adds three separate colored files
  during playback and observes its real timer, automatic selection and displayed frames across
  both joins. It does not seek or force a resume after adding the files. Fixtures differ in frame
  rate and dimensions; the second variant also has a soundless middle clip.
- Merger clock stalls and persistent wrong colors fail after 250 ms, with a 450 ms initial grace;
  backwards clock jumps over 20 ms fail. These match the corresponding A/V gate limits.
- These fixtures verify clip identity and clock continuity. They do not measure audible speaker
  output or prove that every possible user file works. Preserve real failing files as additional
  repro cases when a field report differs from these generated inputs.

The silent-middle regression found a join-time audio drain/WASAPI reopen under mpv's default
`gapless-audio=weak`. The production merger sets `gapless-audio=yes` before EDL loads so the
audio device stays open across decoder-format changes (`MERGERGAPLESS_01`).

Fixtures, logs and isolated application state live under the corresponding `logs/<Suite>_Results/work` folder.
`TestArtifactDirectory` replaces only that checked test directory and shares the suite's
exclusive lock. Test inputs never come from the user's saved merger session.

Governing specifications: `docs/README.md#GOV-AVGATE`, `01` TL-COMPOSITE,
`02` AUD-IPCSTATE and `04` UI-GPUPRESENT2/UI-MERGERQUEUE.
