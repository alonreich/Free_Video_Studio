# Local media regression checks

Run from the workspace root. No internet or additional test packages are required.

Voiceover picture/audio timing regressions (bundled FFmpeg, CPU only):

```powershell
dotnet test tests/FreeVideoStudio.App.Tests/FreeVideoStudio.App.Tests.csproj --filter "FullyQualifiedName~VoiceOverExportTimingTests" -p:UseSharedCompilation=false
```

These render the studio proxy and a real `ProcessWorker` export, decode picture flashes and voice pulses, and require agreement within 40 ms. Cases cover 1x, 0.5x, 2x, trim, mixed rates, cuts, freezes, a meme with continuous music, and a two-minute edit. Artifacts and export graphs remain under `artifacts/voice-*`. These synthetic checks do not measure physical microphone or speaker latency. Headless capture tests cover output-clock stalls, complete take retention and review gating.

```powershell
dotnet restore tests/MediaPipelineChecks/MediaPipelineChecks.csproj --source binaries -p:NuGetAudit=false
dotnet run --project tests/MediaPipelineChecks/MediaPipelineChecks.csproj --no-restore
```

To resume only the GPU checks:

```powershell
dotnet run --project tests/MediaPipelineChecks/MediaPipelineChecks.csproj --no-restore -- --gpu-only
```

To run only the AVSYNC_01 drift probe (`sync.log` keeps the export graph and command):

```powershell
dotnet run --project tests/MediaPipelineChecks/MediaPipelineChecks.csproj --no-restore -- --avsync-only
```

The GPU checks require a working NVIDIA GPU and the bundled FFmpeg CUDA/NVENC filters. They run actual exports, not just argument comparisons. The FFV1 test deliberately fails GPU video processing, then verifies one compatibility retry with NVENC retained. Intel preset parsing is checked separately; Intel hardware encoding requires a supported Intel device.

Generated media, logs and temporary state stay under `logs/Media_Results/work` (`--libav-soak`: `logs/DecoderSoak_Results/work`), replaced on every run (TESTOUT_01, docs/README.md section 0.3b). On Windows, the test process suppresses the crash dialog so a native crash returns a failing exit code to the suite. Existing user media/settings are not changed. The harness verifies numerical audio levels, crop recovery, regional formatting, complete exports and GPU route selection. It does not automate desktop window interaction or publish NativeAOT.

To verify the native build separately, refresh cached build references first so the runtime and native compiler versions match. These commands use local packages only:

```powershell
dotnet restore src/FreeVideoStudio.App/FreeVideoStudio.App.csproj --source binaries -r win-x64 -p:NuGetAudit=false
dotnet publish src/FreeVideoStudio.App/FreeVideoStudio.App.csproj --no-restore -c Release -r win-x64 -p:NuGetAudit=false -o obj/native-publish
& tests/MediaPipelineChecks/NativeSmoke.ps1 -Executable obj/native-publish/FreeVideoStudio.exe
```

Run the smoke test only after a successful publish. It checks JSON state saving and crop-backup recovery through the native executable, with separate temporary state in `logs/NativeSmoke_Results/work`. It does not launch the installer or desktop windows. Publishing requires the local NativeAOT toolchain and cached packages.

Run it with PowerShell 7 (`pwsh`). Windows PowerShell 5.1 fails before it starts the program ("You cannot call a method on a null-valued expression"), because its `ProcessStartInfo` has no `ArgumentList`. The executable must be inside the workspace; anything else, a missing path or a program that is not Free Video Studio fails the run (exit 1). CI runs it on every NativeAOT publish from `obj/ci-aot/` (08 CICOVER_01). To test the program a release actually ships, point it at the signed copy `dev_build.cmd` leaves in `obj/ReleaseHistory/<version>/FreeVideoStudio.exe`. That file is the program the installer contains, not a harness-built window.

The resident video path currently supports NVIDIA decode/encode with frame timing, cuts, frozen thumbnail intros, concatenation and exact fixed Lanczos scaling. Unsupported effects retain their original software graph and GPU encoding when available. Compatibility decoding goes directly to system RAM instead of decoding on GPU, downloading, then uploading again. Audio processing remains on CPU. Graphs are rebuilt per attempt, so a fallback never inherits CUDA-only filters or pixel formats.
