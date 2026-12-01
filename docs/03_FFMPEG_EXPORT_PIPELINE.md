# SPECIFICATION 03: FFMPEG EXPORT PIPELINE

**VOCLOCK_01 / VOSPLICE_01:** the voice studio's prepared picture uses `GranularSpeedBuilder` at 60 fps, with source trim applied before the graph and the output bounded to `OutputTimeline.TotalOutputSeconds`. `VoiceOverPreviewRenderer` emits a low-resolution H.264/PCM MKV. A take's placement adds its persisted `OutputOffsetSec`. When music is mixed after meme insertion, `VoiceOverSplice` splits narration at cutaways and builds sample-based delays and corresponding music-protection windows. `VoiceOverExportTimingTests` decodes both preview and finished export: 1x, 0.5x, 2x, mixed rates/cuts/freezes, continuous music with a meme, and a two-minute edit; picture/voice marker tolerance is 40 ms.

**VOLEVEL_01:** ordinary and meme-spliced voice-over both use `VoiceOverLevel.Filter` (02 AUD-VOICEOVER): explicit unity mono-to-stereo mapping followed by saved take gain. The final limiter remains shared by rendered audio preview and export.

## Code Mini-Map: Bound Source Files & Symbols

> **⚠ CO-GOVERNED rows are bound by EVERY spec listed on them.** Reading only this one is not compliance (`SPEC_GOVERNANCE.md` §2).
| Source File Path | Key Classes, Records & Controls | Core Bound Methods, Properties & Symbols | Subsystem Domain Role |
| :--- | :--- | :--- | :--- |
| `tests/FreeVideoStudio.App.Tests/MemeResultRenderTests.cs` | `MemeResultRenderTests` | PendingPartSoundAndModeAppearInTheRenderedResult | MEMERESULT_01 decoded real frames/audio and mode duration. **⚠ CO-GOVERNED BY: 04** |
| `src/FreeVideoStudio.App/Controls/MemePickerContext.cs` | `MemePickerContext` | ComposePreview, RenderPreview | MEMERESULT_01 candidate rendering contract. **⚠ CO-GOVERNED BY: 04** |
| `src/FreeVideoStudio.App/Controls/MemePickerWindow.Preview.cs` | `MemePickerWindow` | PreviewResultAsync | Candidate render through the existing export worker, in-popup playback. **⚠ CO-GOVERNED BY: 04, 05** |
| `src/FreeVideoStudio.App/MainWindow.Memes.cs` | `MainWindow` | ComposeEditorMemePreviewAsync, CreateMainMemePickerContext | Candidate payload and current editor music/clock. **⚠ CO-GOVERNED BY: 01, 02, 04** |
| `src/FreeVideoStudio.App/GranularSpeedEditorWindow.Memes.cs` | `GranularSpeedEditorWindow` | CreateMemePickerContext | Current uncommitted editor state routed into candidate exports. **⚠ CO-GOVERNED BY: 01, 04, 07** |
| `src/FreeVideoStudio.App/VideoMergerWindow.MemePreview.cs` | `VideoMergerWindow` | RenderEditorMemePreviewAsync | Candidate EDL/media/music rendered by MergerWorker. **⚠ CO-GOVERNED BY: 01, 02, 04** |
| `src/FreeVideoStudio.App/VideoMergerWindow.EdlPreview.cs` | `VideoMergerWindow` | `EnsurePreviewPlan`, `TickPreviewEffects`, `LoadEdlAsync` | Preview follows the export schedule; continuous EDL audio device. **⚠ CO-GOVERNED BY: 01, 02, 04** |
| `src/FreeVideoStudio.App/ViewModels/QualityLadder.cs` | `QualityLadder`, `Tier` | `Tiers`, `TargetMbFor`, `DefaultIndex`, `OriginalIndex` | The quality dial's tiers and the tier -> target-megabytes model. |
| `src/FreeVideoStudio.App/ViewModels/ExportViewModel.cs` | `ExportViewModel` | `QualitySliderValue`, `EstimatedFileSizeText`, `EstimatedFileSizeDescription`, `ResolveHardwareMode` | Quality selection and bound output-size readout. |
| `src/FreeVideoStudio.App/MainWindow.SizeEstimate.cs` | `MainWindow` | `CaptureSizeRequest`, `RequestSizeEstimate`, `MainWindow` | Immutable estimate inputs and UI publication. |
| `src/FreeVideoStudio.App/Services/OutputSizeEstimator.cs` | `OutputSizeEstimator` | `EstimateMainAsync`, `EstimateMergerAsync`, `CalculateMain`, `CalculateMerger`, `ReadMediaAsync` | Shared estimates and bounded media metadata cache. |
| `src/FreeVideoStudio.Core/Media/OutputFileSize.cs` | `OutputFileSize` | `FormatMegabytes`, `MergerConstantQuality`, `MergerTargetKbps`, `FromBitrate` | MB/GB/TB formatting and shared merger encoder settings. |
| `src/FreeVideoStudio.Core/Media/FinalOutputCommit.cs` | `FinalOutputCommit` | `MoveAsync`, `OUTPUTCOMMIT_01` | Bounded final-save retries shared by both exporters; FFM-EXPORTLIFETIME. |
| `src/FreeVideoStudio.Core/Media/ProcessWorker.cs` | `ProcessWorker`, `VoiceOverTake` | `CancelledMessage`, `Cancel`, `RunAsync`, `Dispose` | Core FFmpeg rendering orchestrator, command builder, and progress monitor. |
| `src/FreeVideoStudio.Core/Media/GpuCapabilityProbe.cs` | `GpuCapabilityProbe` | `Probe`, `Result`, `IGpuCapabilityProbe`, `WindowsGpuCapabilityProbe` | PREVIEW GPU check only (D3D11 device, feature level, real adapter; logs RDP) — hardware vs CPU software preview. Does not test encoders. |
| `src/FreeVideoStudio.Core/Media/HardwareScanner.cs` | `HardwareScanner` | `ScanFailed`, `ScanSharedAsync`, `ScanAsync`, `HardwareScanner` | Boot encoder scan: one-frame test encode per encoder (NVIDIA → AMD → INTEL); result shared suite-wide. |
| `src/FreeVideoStudio.Core/Media/GranularSpeedBuilder.cs` | `GranularSpeedBuilder`, `ChunkSpec` | `Build`, `BuildAtempoChain`, `HighChunkCountWarnThreshold`, `SpliceFadeSec` | Filtergraph chunk splitter, setpts/atempo chain compiler, and freeze pad synthesis. |
| `src/FreeVideoStudio.Core/Media/AudioTempoFilterBuilder.cs` | `AudioTempoFilterBuilder`, `AudioTempoEngine` | `Build`, `Segment`, `EngineFor`, `BuildAtempoChain`, `EnsureProbedAsync`, `HelpListsRequiredOptions`, `RubberbandOptions` | TEMPO_01 — the one audio tempo policy for every export route (Rubber Band below 1.0x when verified, else atempo). |
| `src/FreeVideoStudio.Core/Media/MemeTransitions.cs` | `MemeTransitions` | `VideoFilters`, `AudioFilters`, `CornerAlphaFilters`, `CornerOverlayX`, `CornerOpacityAt`, `CornerSlideOffsetAt` | MEMETRANS_01 / MEMEANIM_01 — how memes enter and leave, shared by export and preview |
| `src/FreeVideoStudio.Core/Media/CornerMemeOverlayGraph.cs` | `CornerMemeOverlayGraph`, `CornerMemeInput`, `CornerMemeOverlayResult` | `Build`, `InputArgs` | MEMEMODE_01 — corner-overlay memes over a running stream (Main App export + Merger effects clips), zero added duration. |
| `src/FreeVideoStudio.Core/Media/MobileFilterBuilder.cs` | `MobileFilterBuilder` | `Build`, `LayerSpec`, `MobileFilterBuilder` | 9:16 portrait video transform, background extrusion, and HUD positioning. |
| `src/FreeVideoStudio.Core/Media/ZoomPreviewSimulator.cs` | `ZoomPreviewSimulator`, `Result` | `Compute`, `AnyEdgePadding`, `EdgeClamped`, `MaterialEdgeFraction` | CPU/GPU live zoom simulation matching export filtergraph parity. |
| `src/FreeVideoStudio.Core/Media/PreviewFidelity.cs` | `PreviewFidelity`, `PreviewFidelityInputs`, `PreviewFidelityIssue` | `Evaluate`, `Describe` | PREVIEWFIDELITY_01 — the material ways the live preview cannot be the export. **⚠ CO-GOVERNED BY: 04**|
| `src/FreeVideoStudio.Core/Media/AiTrajectorySmoother.cs` | `AiTrajectorySmoother`, `AiTrackingKeyframe`, `SmoothedTrajectory` | `SmoothTrajectory`, `ToJson`, `FromJson`, `EvaluateExportCrop`, `ToFfmpegCropFilter`, `RawWaypoints` (JSON `"raw"`, ignored by export) | Universal AI tracking trajectory interpolation and dynamic zoom keyframe generation. **⚠ CO-GOVERNED BY: 01**|
| `src/FreeVideoStudio.App/Services/GeminiTrackingService.cs` | `GeminiTrackingService` | `TrackSubjectAsync`, `PlanChunks` | Gemini Vision dispatch (via `GeminiClient`, 05 GEMINICLIENT_01) and inline MP4 tracking payloads, ≤ 8 s per chunk (01 AICHUNK_01). **⚠ CO-GOVERNED BY: 01, 04, 10**|
| `src/FreeVideoStudio.App/Infrastructure/MemePreviewDirector.cs` | `MemePreviewDirector` | `IsActive`, `SetMemes`, `NotifySeek`, `Tick` | Live preview cutaway playback coordination and libmpv loadfile director. |
| `src/FreeVideoStudio.Core/Media/OutputFileNaming.cs` | `OutputFileNaming` | `Sanitize`, `NumberedFileName`, `MainDefaultBaseName`, `MergerDefaultBaseName`, `MainRecoveredPrefix`, `OUTNAME_01` | User-editable automatic export file names for both tools. |
| `src/FreeVideoStudio.Core/Media/MergerWorker.cs` | `MergerWorker` | `CancelledMessage`, `Cancel`, `RunAsync`, `Dispose`, `MusicTracksArePlanned` | Multi-clip concatenation, CFR resampling, and duration-weighted bitrate calculation. With `MusicTracksArePlanned` the music tracks are the finished bed from `MusicBedPlan` (song windows, crossfade leads, loop) and are used verbatim — no re-probe, no re-loop (MUSICWIN_01, `02` AUD-PREVIEWSYNC). |
| `src/FreeVideoStudio.Core/Media/TextOverlayGenerator.cs` | `TextOverlayGenerator` | `WrapText`, `GeneratePng`, `TextOverlayGenerator` | High-DPI title text bitmap generation for top-void rendering. |
| `src/FreeVideoStudio.Core/Media/FfmpegDiagnosticCollector.cs` | `FfmpegDiagnosticCollector` | `AddStderrLine`, `GetDiagnosticLines`, `GetTailLines`, `ExplicitErrorCode` | Export failure classification and diagnostic report generation. |
| `src/FreeVideoStudio.Core/Media/EncoderManager.cs` | `EncoderManager` | `EncoderPreference`, `AvailableEncoders`, `PrimaryEncoder`, `GetInitialEncoder`, `GetFallbackList`, `GetCodecFlags`, `GetDecodeFlags`, `MaxBitrateKbps` | Export-time encoder list (`ffmpeg -encoders`), NVENC → AMF → QSV → libx264 fallback order, per-encoder rate-control flags. |
| `src/FreeVideoStudio.Core/Media/ExportEncoderStrategy.cs` | `ExportEncoderStrategy` | `Resolve` | Centralized suite-wide hardware encoder decision engine (Settings override → boot scan cache → export-time probe). |
| `src/FreeVideoStudio.Core/Media/TwoPassEncoding.cs` | `TwoPassEncoding` | `MasterCodecArgs`, `PassArgs`, `Cleanup` | libx264 two-pass size targeting (scratch master, pass 1/2 args), shared by both workers. |
| `src/FreeVideoStudio.App/Services/ExportCoordinator.cs`, `src/FreeVideoStudio.App/Services/IExportCoordinator.cs` | `ExportCoordinator`, `IExportCoordinator`, `ExportState`, `ExportOutcome`, `ExportRequest`, `ExportCompletion`, `IExportRunner`, `DelegateExportRunner` | `StartAsync`, `Cancel`, `ShutdownAsync`, `Completed`, `EXPORTSESSION_02` | Export lifecycle owner: single-flight gate, token source, Running/Cancelling/Idle. **⚠ CO-GOVERNED BY: 08**|
| `src/FreeVideoStudio.Core/Media/FfmpegJobLifetime.cs` | `FfmpegJobLifetime` | `SetCurrentProcess`, `TakeCurrentProcess`, `PeekCurrentProcess`, `Cancel`, `DisposeJob`, `EmitFinished`, `FinishEmitted` | PIPELIFE_01 — one shared FFmpeg job lifetime (process gate, cancel, dispose, finish) for both workers. **⚠ CO-GOVERNED BY: 08**|
| `src/FreeVideoStudio.Core/Media/ExportColorPolicy.cs` | `ExportColorPolicy`, `VideoColorInfo` | `BuildConversionChain`, `OutputTagArgs`, `HdrToneMapChain`, `IsHdr`, `IsFullRange` | COLOR_01 — SDR BT.709 TV-range conversion and output colour tags. |
| `src/FreeVideoStudio.Core/Media/IntroTag.cs` | `IntroTag` | `Key`, `StandardIntroSec`, `OutputArgs`, `Read`, `Validate` | SCRAPER_01 — `fvs_intro_sec` tag and the muxer args that write both tags. |
| `src/FreeVideoStudio.Core/Media/ExportTimingTag.cs` | `ExportTimingTag`, `ExportTiming` | `Key`, `Format`, `TryParse`, `Read`, `SecToFrames` | TIMINGTAG_02 — frame-exact `fvs_timing` tag (intro, fade-in, fade-out). |
| `src/FreeVideoStudio.Core/Media/MergeClipAnalyzer.cs` | `MergeClipAnalyzer`, `MergeClipInfo` | `AnalyzeAsync`, `TryGetCompleted` | SCRAPER_03 — background per-file probe (duration, tags, audio, size), cached. |
| `src/FreeVideoStudio.Core/Media/MediaProber.cs` | `MediaProber` | `ProbeAsync`, `GetDurationAsync`, `GetResolutionAsync`, `GetVideoColorInfoAsync`, `HasAudioAsync`, `GetAudioBitrateAsync`, `GetVideoBitrateKbpsAsync`, `GetExportTimingAsync`, `AnsweredBy`, `LIBAVPROBE_03` | Memoised per-file metadata accessors; reads ffprobe-shaped JSON from `MediaMetadataProbe`. |
| `src/FreeVideoStudio.Core/Media/MediaMetadataProbe.cs` | `MediaMetadataProbe`, `MediaProbeBackend`, `MediaProbeResult` | `ProbeAsync`, `RunFfprobeAsync`, `DefaultBackend`, `FallbackCount`, `FVS_MEDIA_PROBE`, `LIBAVPROBE_03` | The one metadata router: native libav first, one bounded ffprobe fallback. |
| `src/FreeVideoStudio.Core/Media/Native/LibAvMediaBackend.cs` | `LibAvMediaBackend`, `INativeMediaBackend`, `NativeProbeResult`, `NativeProbeStatus` | `ProbeAsync`, `TryInitialize`, `ProbeBlocking`, `ValidateLayout`, `BuildJson`, `LIBAVPROBE_01` | In-process ffprobe-equivalent metadata (open → find_stream_info → read), interruptible, deterministic ownership. |
| `src/FreeVideoStudio.Core/Media/Native/LibAvLibrary.cs` | `LibAvLibrary` | `TryEnsureLoaded`, `CandidateDirectories`, `LoadOrder`, `LIBAVPROBE_02` | Absolute-path, dependency-ordered DLL loading + export binding; never PATH. |
| `src/FreeVideoStudio.Core/Media/Native/LibAvInterop.cs` | `LibAv`, `AVFormatContextView`, `AVStreamView`, `AVCodecParametersView`, `InterruptStateHandle`, `FormatContextHandle` | `GetExport` function-pointer entry points, Win64 field offsets @ FFmpeg 1e5c65f539, `Callback`, `LIBAVPROBE_01` | The only code that touches a libav pointer. |
| `src/FreeVideoStudio.Core/Media/VideoFrameGrabber.cs` | `VideoFrameGrabber`, `DecodedVideoFrame`, `VideoFrameRequest`, `FfmpegTime`, `VideoFrameBackend`, `INativeFrameDecoder`, `NativeFrameResult`, `NativeFrameStatus` | `GrabAsync`, `DecodeNativeAsync`, `DefaultBackend`, `FallbackCount`, `FVS_FRAME_DECODE`, `LIBAVFRAME_03` | The one router for "decode one video frame at T": native first, the caller's ffmpeg subprocess once (FFM-LIBAVFRAME). |
| `src/FreeVideoStudio.Core/Media/Native/LibAvFrameDecoder.cs` | `LibAvFrameDecoder`, `FrameMath`, `FrameOrientation` | `DecodeAsync`, `DecodeBlocking`, `RescaleQ`, `TryOutputSize`, `FromDisplayMatrix`, `LIBAVFRAME_01` | ffmpeg `-ss T -frames:v 1 [-vf scale=W:-2]` in-process: seek, stream choice, timestamp rule, autorotate, one swscale pass to BGRA (FFM-LIBAVFRAME). |
| `src/FreeVideoStudio.Core/Media/FramePtsProbe.cs` | `FramePtsProbe` | `ProbeAsync`, `Parse`, `IntroCutUs` | FRAMESNAP_01 — real frame pts for the intro cut. |
| `src/FreeVideoStudio.Core/Media/MergedTimeline.cs` | `MergedTimeline`, `MergedClip`, `MergeClipSource` | `Build`, `Remap`, `ToMerged`, `TotalSec`, `Composite` | SCRAPER_02 — the Merger's merged clock. **⚠ CO-GOVERNED BY: 01**|
| `src/FreeVideoStudio.Core/Media/CompositeTimeline.cs` | `CompositeTimeline`, `CompositeClip` | `Build`, `TotalOutputSec`, `ClipsOutputSec`, `MergedSecToBodyOutputSec`, `MemeAtRelSec`, `MergeFps` | COMPOSITE_01 — the Merger's one time mapper (output length, frame counts, music by output time). **⚠ CO-GOVERNED BY: 01**|
| `src/FreeVideoStudio.Core/Media/MergeEdl.cs` | `MergeEdl`, `EdlClip`, `EdlEffects`, `EdlMeme`, `EdlMusic` | `Clips`, `BaseSpeed`, `ToJson`, `FromJson` | The Merger's edit list read by `MergerWorker.Edl`. **⚠ CO-GOVERNED BY: 01, 06**|
| `src/FreeVideoStudio.Core/Media/MergeClipGraph.cs` | `MergeClipGraph`, `MergeMemeInput`, `MergeClipGraphResult` | `Build` | MERGEGRAPH_01 — one Merger clip with granular effects and memes. **⚠ CO-GOVERNED BY: 01**|
| `src/FreeVideoStudio.Core/Media/MemeLoudness.cs` | `MemeLoudness` | `MeasureLufsAsync`, `GainFor`, `Chain`, `SpliceFade` | MEMELEVEL_02 — meme matched to the gameplay it interrupts (both apps); SPLICE_03 de-click fades. **⚠ CO-GOVERNED BY: 02**|
| `src/FreeVideoStudio.Core/Media/AudioGraphPruner.cs` | `AudioGraphPruner` | `Prune` | PREVIEWMIX_01 — the export graph's audio half, for the preview. **⚠ CO-GOVERNED BY: 02**|
| `src/FreeVideoStudio.Core/Media/MusicPadAlignment.cs` | `MusicPadAlignment` | `Align` | MUSICPAD_01 — shifts Main App music by the fade-in pad. **⚠ CO-GOVERNED BY: 01, 02**|
| `src/FreeVideoStudio.Core/Media/HardwareCapability.cs` | `HardwareCapability`, `EncoderCapability`, `RenderCapability` | `TryLoadEncoder`, `SaveEncoder`, `TryLoadRenderMode`, `SaveRenderMode`, `SchemaVersion` (1, private) | Cached hardware acceleration capabilities profile and encoder feature levels. |
| `src/FreeVideoStudio.App/MemeCatalog.cs` | `MemeCatalog`, `MemeItem`, `MemeCategory` | `ScanAsync`, `SyncMemesAsync`, `SyncSongsFromCloudAsync`, `CloudMemeFolder`, `ExtensionsFor` | Meme folder scan/probe and the cloud delta-sync from the single repository `meme/` folder (MEMEFOLDER_01, MEMESYNC_01..03). |
| `src/FreeVideoStudio.App/Infrastructure/MemeAssets.cs` | `MemeAssets` | `StarterFiles`, `DeliverStarter`, `SongCategory`, `MemeCategoryFolder`, `DefaultsToStart` | First-run delivery of the shipped starter songs and memes (STARTER_01, STARTERLIST_01). |

---

## 1. Hardware Encoding & Gatekeeper  {#FFM-HWENC}
* **Unified Encoder Strategy (`ExportEncoderStrategy.Resolve`):** Every export surface in the suite (Main App and Video Merger) determines its encoder by calling `ExportEncoderStrategy.Resolve`. Precedence: (1) Explicit user setting override (Settings ▸ Performance: "NVIDIA", "AMD", "INTEL", "CPU"), (2) Suite-wide boot hardware scan result (`HardwareCapability.cs` via `HardwareScanner`), (3) Export-time fallback probe via `EncoderManager` (NVENC → AMF → QSV → `libx264`).
* **Probe Hierarchy:** `HardwareScanner` test-encodes one black frame with NVIDIA NVENC (`h264_nvenc`), AMD AMF (`h264_amf`) and Intel QSV (`h264_qsv`), in that order, and caches the first working hardware encoder in `HardwareCapability`. At export `EncoderManager` reads `ffmpeg -encoders` and validates codec flags. `GpuCapabilityProbe` does NOT test encoders: it only decides hardware vs CPU software PREVIEW (D3D11 device/feature level, real adapter) and logs RDP sessions. Environment override: `FVS_FORCE_SOFTWARE=1` makes `GpuCapabilityProbe.Probe` report no GPU (software preview) without probing.
* **Graceful CPU Fallback:** Missing drivers, unaccelerated GPUs, or VM/RDP sessions fall back to software CPU encoding (`libx264`). With a size target it runs two-pass (`TwoPassEncoding`); otherwise CRF 23/20/17 by quality level (presets veryfast/fast/medium).
* **RDP Detection & Registry Auto-Fix:**
  * When a Remote Desktop session is detected and `fEnableWddmDriver` is missing or 0 (`ExportViewModel.CheckRdpGpuBlocked`), the UI displays the red `RDP SESSION` watermark, the side-panel warning button (plain-English fix steps and "Fix it for me (needs admin)") and the status line `Remote Desktop: graphics card off` (HWSTATUS_01, `04` UI-SAFEGUARDS).
  * The "Auto-Fix" action (`ExportViewModel.AutoFixRdpGpuPolicyAsync`, NOPOWERSHELL_02) starts the running executable elevated (`runas`, Windows asks the user) with `--apply-rdp-gpu-policy`. `Program` dispatches that argument first to `ExportViewModel.ApplyRdpGpuPolicyElevated`, which refuses to run unelevated (exit 2), writes through the .NET registry API (64-bit view) and exits without a window. No PowerShell (`05` SYS-AVCLEAN). It sets two DWORDs under `HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services`:
    ```text
    fEnableWddmDriver = 1
    fEnableAVC444ModeOnHWEncoder = 1
    ```
  * System requires a session reconnect to unlock NVENC/AMF over RDP.
* **Resident CUDA video route (`ExportVideoPipeline`).** Only `h264_nvenc` with a graph made entirely of frame-metadata filters, CPU audio filters, `format=yuv420p` and fixed `scale=W:H:flags=lanczos` plans GPU-resident (NVDEC → `scale_cuda` → NVENC, `-pix_fmt cuda`); anything else keeps its original software graph and still encodes on NVENC. `UsedGpuVideoProcessing` is set only by an attempt that actually produced the file; a failed resident attempt retries once with the original graph and no CUDA options.
  * **CUDATAG_01 — colour tags on the resident route.** FFmpeg 7.1+ negotiates colour space on every filter link, so the COLOR_01 output tags (`-colorspace bt709 …`) become a buffersink constraint. Untagged CUDA frames cannot meet it: FFmpeg inserts a software `auto_scale` after the last `scale_cuda` and the graph fails (`Impossible to convert between the formats supported by the filter 'Parsed_scale_cuda_N' and the filter 'auto_scale_0'`, exit -40). Isolated with the bundled build: `scale_cuda` → NVENC passes alone and with `-color_range tv`, fails with `-colorspace bt709`. `ExportVideoPipeline.Create(…, codecFlags)` therefore routes every decoded video input (`[N:v]`) through `setparams` carrying the same four values; `setparams` is metadata-only and accepts hardware frames. The CPU route is unchanged (swscale relabels for free).
  * **MERGESCRIPT_01.** The Merger's single-pass and slow two-pass routes read `filter_complex.txt`; every attempt rewrites it with that attempt's planned graph. It used to be written only for graphs ≥ 8000 characters, so a short resident attempt ran CUDA-decoded inputs through the pre-planning software graph (always failed), and a compatibility retry could inherit a previous attempt's CUDA graph.

---

## 2. Memory-Safe Dynamic Zoom Filtergraph  {#FFM-ZOOMGRAPH}
* **Absolute Ban on `zoompan`:** The FFmpeg `zoompan` filter is strictly banned suite-wide due to severe native heap leaks that crash long-form renders.
* **Filtergraph Implementation (`GranularSpeedBuilder`):** every zoom chunk first fits the frame to the zoom's OWN resolution (`{resW}x{resH}` = the zoom's `ZoomOrigRes`), then takes one of two paths:
  * **Constant zoom** (instant zoom, the held body of a slow zoom, freezes — `BuildConstantZoomFilter`): the visible region is computed directly (`CoordinateMath.SnapZoomWindow`), no per-frame scale:
    ```text
    scale={resW}:{resH}:force_original_aspect_ratio=decrease,pad={resW}:{resH}:(ow-iw)/2:(oh-ih)/2,
    pad={canvasW}:{canvasH}:{padX}:{padY}:black,
    crop={cropW}:{cropH}:{cropX}:{cropY},
    cas=0.5,
    scale={resW}:{resH}
    ```
  * **Slow ramp** (the ≤0.5 s glide in/out of a slow zoom): pad to a `2·resW × 2·resH` canvas, optional downscale when the working frame would exceed 100 Mpx (`MaxZoomWorkingPixels`), then `scale=w='iw*(z)':h='ih*(z)':eval=frame` → `crop` → `cas=0.5` → `scale={resW}:{resH}`, with z and the crop centre as time expressions.
  * **AI Smart Tracking Trajectory** (`SpeedSegment.AiTrackingTrajectory`): dynamic multi-keyframe trajectory compiled by `AiTrajectorySmoother`. Keyframes specify optical coordinates $(C_x, C_y)$ and dimensions $(C_w, C_h)$ at $0.5\,\text{s}$ sampled intervals, plus a keyframe pair 0.01 s apart at each auto cut (`AIAUTOCUT_01`, `01` TL-AITRACKING), which the linear expression turns into a jump within one frame. With Soft Zoom In (`AISOFTZOOM_01`) the glide-in ramps to the first keyframe's box and the glide-out ramps from the LAST keyframe's box (`GlideOutConfig`), not the static box. `GranularSpeedBuilder` compiles continuous piece-wise LINEAR time expressions for scale and crop (values and times rounded to 2 decimals, even-truncated, `min/max`-clamped inside the frame), used where the zoom is HELD (`BuildConstantZoomFilter`); a slow zoom's glide in/out ramps the static box. Banned `zoompan` filter remains strictly avoided.
    * **AIPARITY_01 — preview = export expression.** `SmoothedTrajectory.EvaluateExportCrop` evaluates that exact expression in C#; `ZoomPreviewSimulator.Compute` uses it (and the box ramp during a glide). The preview previously used `EvaluateAt` (smoothstep between keyframes, never what the export did) and ran the trajectory through the glide. Proven by `AiTrajectoryParityTests` against the filter text itself.
    * **AIPARITY_02 — glide.** `BuildConstantZoomFilter` uses the trajectory only at p ≥ 0.999 (held), like the preview; a constant chunk inside a slow zoom's glide (a freeze at p < 1) shows the gliding box. It used to jump to the AI crop there. `AiTrajectoryParityTests.AFreezeInsideTheGlide_ShowsTheBox_LikeThePreview`.
    * **AIPARITY_01 — chunk clock.** Every chunk restarts its own `t` at 0, so a zoom split by a cut or a freeze restarted the trajectory at each split. `ToFfmpegCropFilter(timeOffsetSec)` now emits `(t+offset)`, offset = chunk start − the zoom's UNCLAMPED clip-relative start (`ZoomConfig.AiOriginSec`); 0 emits the previous expression byte for byte.
* **Zoom Limit & Sharpening:**
  * Full zoom is measured against the zoom's own resolution:
    $$z_{\text{target}} = \min\left(\frac{\text{resW}}{\text{ZoomW}}, \frac{\text{resH}}{\text{ZoomH}}\right)$$
  * Mandatory AMD Contrast Adaptive Sharpening (`cas=0.5`) counteracts softness during upscale. Export-only: the mpv preview does not sharpen. Judged NOT material (it restores softness, it does not reframe), so the preview-fidelity marker does not list it (04 UI-PREVIEWFIDELITY).
* **Edge Padding vs. Preview Clamp (PREVIEWFIDELITY_01):** the export centres the window exactly and PADS black where it leaves the frame (`SnapZoomWindow`); mpv rejects an out-of-bounds `video-crop`, so the preview CLAMPS. `ZoomPreviewSimulator.Result.EdgeClamped` reports a clamp larger than `MaterialEdgeFraction` (1%) of the window and `AnyEdgePadding` checks a whole edit (held zoom + glide quarter points); the Main App shows it as a preview-fidelity difference instead of passing the clamped frame off as the export. AI zooms clamp in the export too and never pad.
* **Chunk Normalization Invariant:** All video chunks are strictly normalized prior to concatenation:
  ```text
  fps={targetFps}:round=near:start_time=0
  ```

---

## 3. Concat Framing & Sizing  {#FFM-CONCAT}
* **CFR Normalization:** The Merger resamples every clip and meme to 60 fps CFR (`fps=60`) before concat. The Main App resamples speed chunks, intro and memes to `fps={targetFps}`; `ProcessWorker` sets `targetFps = "60"`, so both apps currently export 60 fps.
* **Merger speed — two routes:** a clip WITHOUT effects gets `setpts=PTS/{speed}` + the TEMPO_01 audio tempo filter (§3a FFM-TEMPO); a clip WITH effects goes through the granular engine (`MergeClipGraph` → `GranularSpeedBuilder.Build`, MERGEGRAPH_01).
* **Merger Bitrate (100%):**
  * Target video bitrate (`-b:v`) is the duration-weighted average of all input streams, clamped to 800–100 000 kbps (`OutputFileSize.MergerTargetKbps`):
    $$\text{Bitrate}_{\text{target}} = \frac{\sum (D_i \times B_i)}{\sum D_i}$$
  * `-maxrate` = max(target, peak clip bitrate capped at 100 000); `-bufsize` = 2 × maxrate (capped at 100 000).
  * Below 100% see MERGEQUALITY_01 (§8a).
* **Audio Edge Fades (SPLICE_01 / SPLICE_02):** Injects an audio edge fade at each end of every concatenated chunk to eliminate acoustic transients:
  ```text
  afade=t=in:st=0:d={fade},afade=t=out:st={dur-fade}:d={fade}
  ```
  * Nominal fade is $8\text{ms}$ (`SpliceFadeSec = 0.008`) — under half a frame at 60fps.
  * **Capped at 2% of the chunk at each end:** $\text{fade} = \min(0.008,\ D_{\text{chunk}} / 50)$. 8ms was sized for joins about a second apart; with `SegGapMs = 0` blocks can touch, and a run of short blocks put 16ms of ramp on a 200ms chunk — 8% of it, heard as a gargle rather than a de-click. Chunks of 400ms and up are unaffected.
  * Chunks shorter than $3 \times$ the nominal fade get no fade at all — too brief for a click to register.

---

## 3a. Audio Tempo Policy (TEMPO_01)  {#FFM-TEMPO}
* **One builder, every route.** `AudioTempoFilterBuilder` is the ONLY place a tempo filter is spelled. Main App base speed (`ProcessWorker`), every granular chunk (`GranularSpeedBuilder.Build`), Merger plain clips (`MergerWorker`) and Merger effects clips (`MergeClipGraph` → `GranularSpeedBuilder.Build`) all call `AudioTempoFilterBuilder.Segment`. The rendered preview mix (PREVIEWMIX_01) runs the same `ProcessWorker`, so it hears the same engine. `GranularSpeedBuilder.BuildAtempoChain` is now a forwarder to the atempo-only fallback, kept for the gates that check atempo's element bounds. `AudioTempoFilterBuilderTests.NoExportRouteSpellsATempoFilterItself` enforces this.
* **Policy:**
  | Rate | Filter |
  | :--- | :--- |
  | 1.0x | none (AVSYNC_01) |
  | < 1.0x, capability present | `adelay=delays=512S:all=1,rubberband=tempo={s:F4}:transients=mixed:window=short,asetpts=PTS-STARTPTS,atrim=start_sample=512[:end_sample=512+round(in×48000/s)],asetpts=PTS-STARTPTS` (AVSYNC_04; `Build` still returns only the `rubberband=` filter, `Segment` adds the compensation) |
  | < 1.0x, capability absent or unknown | the atempo chain (0.5 steps, then the remainder) |
  | > 1.0x | the atempo chain, unchanged (2.0 steps, then the remainder) |
  Impossible rates (≤ 0, NaN, ∞) fall back to 1.0x, loudly (ISSUE_04); others are clamped to 0.01–100 (both filters' range).
* **Capability probe (once per FFmpeg binary, cached for the process).** `EnsureProbedAsync(_ffmpegPath)` runs at the start of `ProcessWorker.RunAsync` and `MergerWorker.RunAsync`, before any graph is built: (1) `ffmpeg -hide_banner -h filter=rubberband` must list `tempo`, `transients` and `mixed` — the exact syntax emitted; (2) a 0.25 s 440 Hz tone must pass through `rubberband=tempo=0.5000:transients=mixed` with exit code 0. Any failure, timeout or exception = ABSENT (atempo). Never probed (unit tests, gates) = ABSENT, so an unprobed graph is the old, always-valid one. The bundled build (`N-119166-g1e5c65f539-20250408`, `--enable-librubberband`) carries the option table: tempo, pitch, transients (crisp/mixed/smooth), detector, phase, window, smoothing, formant, pitchq, channels.
* **Why `transients=mixed` (measured on a reference BtbN build with an identical option table; 48 kHz).** Steady 440 Hz tone, zero-crossing pitch / off-band floor: default `crisp` 437.4 Hz / -12 dB at 0.5x (0.3–0.6 % flat at every slowdown) — rejected; `mixed` 440.00 Hz at 0.25/0.5/0.75x; `smooth` 440.00 Hz / -56 dB but a percussive hit's 10–90 % rise grew to 59 ms at 0.25x (crisp/mixed 10–11 ms). Game audio is mostly transients, so `mixed`.
* **Duration and splices are owned by the callers, after the tempo filter.** Granular chunks: tempo → `apad,atrim=duration={quantised}` → SPLICE_01 fade. Merger plain clips: tempo → clip loudness → CLIPFRAMES_01 `apad,atrim=end=` → SPLICE_03 fade. Measured unbounded output: rubberband exact at 0.25–4x; atempo up to 1 % short (0.25x: 15.84 s of 16 s). Graph `finalDuration` is identical with either engine.
* **Timing (measured, not compensated).** Energy-centroid offset of a 1 kHz burst vs prediction: rubberband `mixed` within ±20 ms with ±0.6 ms spread across hits; atempo -10…-50 ms (0.75x…0.25x) with up to ±11 ms spread. No compensation filter is added.
* **AVSYNC_02 — `window=short` (measured with the bundled build, 1 kHz burst, 48 kHz, 0.25/0.5/0.75x).** The standard analysis window rendered a burst on a slow segment's first sample late: onset +8.1/+8.7/+8.7 ms (burst end +9.1/+10.8/+9.6 ms) — the AVSYNC_01 0.5x seam beep at +8.7 ms. `window=short`: +4.2/+4.2/+4.2 ms; mid-segment onset error -59…-40/-35…-29/-11…-10 ms → -27…-26/-16…-14/-5…-4 ms; steady 440 Hz stays 440.00 Hz at every rate; off-band floor -37.3/-37.7/-41.7 dB → -40.1/-40.1/-44.1 dB. `detector`, `phase`, `pitchq` changed nothing; `crisp` (with or without `window=short`) detunes 440 Hz by up to 6 Hz; `smoothing=on` spreads mid-segment onsets to -131 ms. A real-audio lead-in before the segment (trimmed after the stretch) was measured and rejected: on decoded AAC it slowed the burst's rise (50 % level at > 30 ms). The capability probe also requires `window` and `short` in the option table.
* **AVSYNC_04 — Rubber Band start compensation (`AudioTempoFilterBuilder.Segment`).** FFmpeg's `rubberband` filter runs the realtime stretcher and passes its output straight through; it never applies the library's documented `getPreferredStartPad()` / `getStartDelay()` alignment (FFmpeg 8.0 source: no latency handling). With the short window at 48 kHz both are 512 samples at every ratio (queried at 0.1-0.99x). The graph does it instead: `adelay=512S` of silence in, the first 512 output samples dropped. The pad lengthens the flushed tail by 512/tempo − 512 samples, so every caller passes its input length and the output is cut to exactly input/tempo (granular chunk, granular base speed, Main base speed, Merger plain clip). Measured with the bundled build, 1 kHz bursts, raw PCM: segment start +4.2 → +0.06 ms at 0.25/0.5/0.75x; inside the segment −27…−26 → +6…+14, −16…−14 → −4.1…−3.7, −4.8…−4.2 → −2.3…−0.5 ms; 440 Hz stays 440.00 Hz. Complete CPU exports of an AAC source (beeps every second): Main 0.5x whole clip −5.3…−3.4 ms, 0.25x +0.5…+5.3 ms; Main granular 0.5x −4.2…−2.5 ms, 0.25x +1.1 ms; Merger 0.5x −4.2…−2.8 ms; audio and video durations identical (20/40/14/16/40 s). AVSYNC_01's 0.5x seam beep: +4.7 → +2.2 ms (the de-click fade's detector bias, the same as every other seam).
* **Known, not tempo-related:** decoding an AAC source with `-ss` yields its first ~10 ms as silence (the first frame after the priming trim); content after it is exact. A slowdown stretches that silence (≈ +12 ms at 0.5x, +36 ms at 0.25x on a burst at the very first sample of an export). This is the same effect as AVSYNC_01's 12 ms start-of-stream allowance.

* **Speed-ups keep atempo:** no measurement justified a change (TEMPO_01 policy).
* **Not in this policy:** the live mpv preview players use mpv's own `speed`; music is never tempo-changed (MUSICSYNC_02). What the Main App preview HEARS at any rate other than 1.0x is the rendered mix (PREVIEWMIX_02 triggers on tempo), i.e. this builder's output; the live gameplay player's scaletempo is only the few-seconds fallback before the mix is ready.
* **GPU route:** `rubberband` is in `ExportVideoPipeline`'s CPU audio-filter table, so a slowdown does not push the video off the resident CUDA route.

---

## 4. Meme Concat Architecture  {#FFM-MEMECONCAT}
* **Aspect Normalization:** Memes are never cropped. Each is fitted inside the OUTPUT canvas and padded with black (`scale={canvas}:force_original_aspect_ratio=decrease,pad={canvas}:(ow-iw)/2:(oh-ih)/2`). Main App canvas: 1080 x 1920 in portrait, else the source resolution rounded down to even; Merger: 1080 x 1920 or 1920 x 1080.
* **Even Dimensions:** Main App meme frames then pass `scale=w=floor(iw/2)*2:h=floor(ih/2)*2,format=yuv420p,setsar=1`.
* **Meme Loudness (MEMELEVEL_02):** A meme with sound gets gain = measured gameplay − measured meme (clamped -24…+12 dB; either unmeasured → as recorded), no per-meme limiter (the always-on safety limiter covers the mix), and 8 ms de-click fades on both sides of the splice (SPLICE_03). Same in the Main App and the Merger — see `02_AUDIO_ENGINE_MASTERING.md` AUD-MASTERING.
* **Part of a meme (MEMETRIM_01):** `MemePlacement.ClipInSec` + `DurationSec` = the part that plays. Every meme input (Main App full screen, corner, preview mix; Merger) is opened by `CornerMemeOverlayGraph.InputArgs`: videos `-ss ClipIn -t Duration -i`, pictures `-loop 1 -framerate F -t Duration -i` with Duration 1–10 s (default 4). The worker clamps the part to the file.
* **Transitions (MEMETRANS_01):** `MemeTransitions.VideoFilters/AudioFilters` appended to each full-screen meme chain: Cut (nothing), Fade (0.2 s dip from/to black + `afade`), Zoom (punch-in from 115 % over 0.3 s: `scale` eval=frame + fixed `crop` to the canvas — `zoompan` stays banned). The preview cuts; the fidelity marker says so (`meme-transition`).
* **Silent Meme Audio Synthesis:** Memes lacking audio streams inject synthesized silence (`anullsrc` at 48kHz stereo) for the exact duration of the meme.
* **Still Image Looping:** Static image memes (`.png`, `.jpg`, `.jpeg`) are looped at the export frame rate for their chosen length D (1–10 s, default 4.0 — MEMETRIM_01):
  ```cmd
  -loop 1 -framerate {targetFps} -t {D} -i "{memePath}"
  ```

---

## 4a. Corner Overlay Memes (MEMEMODE_01)  {#FFM-MEMECORNER}
* **Full screen = the existing splice/concat path (§4). Corner = an `overlay` over the running stream.** `ProcessWorker` resolves every placement and routes corner overlays into `cornerMemes`; `memes` (and so the meme cuts, `MemeTimeInsertedBefore` for music and voice-over, the end-pad rule, the timing tag and the preview-mix map) holds ONLY full-screen memes, so a corner meme can never shift anything.
* **Where:** Main App — on `[v_render_out]` (intro + body, final canvas: 1080×1920 portrait, else the even source size) and the matching audio, BEFORE full-screen memes are spliced in. Merger — on each effects clip's body (`[c{i}_body_v]`/`[c{i}_body_a]`), before its full-screen memes (`MergeClipGraph` step 3b, canvas = the merge canvas).
* **Graph (`CornerMemeOverlayGraph.Build`), per meme with visible interval [S,E):**
  ```text
  [m:v]trim=duration={E-S},setpts=PTS-STARTPTS,fps={fps}:round=near,
       scale={B}:{B}:force_original_aspect_ratio=decrease,scale=w=floor(iw/2)*2:h=floor(ih/2)*2,setsar=1,
       format=yuva420p,setpts=PTS+S/TB[ov]
  [main][ov]overlay=x={X}:y={Y}:eof_action=pass:enable='between(t,S,E)'
  sound on:  [m:a]atrim=duration={E-S},…,{MEMELEVEL_02 gain}{SPLICE_03 fades},adelay=delays={S·1000}:all=1
             [main_a][m_a…]amix=inputs=n+1:normalize=0:duration=first:dropout_transition=0
  ```
  B = round(min(W,H)·{0.30 | 0.42 | 0.55}) (Small/Medium/Large, even), margin = round(min(W,H)·0.03); X/Y = margin or `W-w-margin` / `H-h-margin` by corner (`MemeOverlayLayout`, shared with every preview).
* **Zero added duration, by construction:** the stream is the main input of every `overlay` (`eof_action=pass`) and the first input of the `amix` (`duration=first`). Harness (reference FFmpeg): 10 s main + 4 s meme at 3–7 s → 10.000 s, 600 frames; meme pixels only inside the window.
* **Inputs** follow the full-screen meme inputs (images `-loop 1 -framerate F -t D`); the preview-mix render (PREVIEWMIX_01) opens the same slots, so the corner meme's sound is heard in the preview mix.
* **Sound off** (`PlaySound=false`): no audio chain (a full-screen meme with sound off gets silence of its length).
* **Ducking (MEMEDUCK_01):** with any corner meme sound, the main audio passes `volume=volume='if(between(t,S1,E1)+…,0.5,1)':eval=frame` before the `amix`.
* **Position and appearance (MEMEPOS_01 / MEMEANIM_01):** a dragged position overlays at `x=(W-w)*PosX`, `y=(H-h)*PosY` (`MemeOverlayLayout`, same in every preview). Fade = `fade=…:alpha=1` in/out over 0.25 s on the meme picture; Slide = a time-varying overlay X from off-screen on the nearest side and back (`MemeTransitions.CornerOverlayX`); the presenter reproduces both (opacity / X offset).
* **Ends at MARK END (MEMEEND_01):** the visible interval is clipped at `renderDurationSec − padEndHumanSec`, never inside the closing fade-out pad.
* **Preview geometry and clock (CORNERPARITY_01):** `CornerMemeOverlayPresenter` places with `MemeOverlayLayout.Place` on the SAME frame the export overlays onto — Main App: 1080×1920 in portrait, else the even source size (it used a 16×9 stand-in: margin rounded to 0, box to ninths of the height); Merger: the merge canvas once it is known (the last export's ratio), else the even size of the clip on screen (CORNERPARITY_03); Speed Editor: the even source resolution in BOTH formats, because that is the picture it shows (CORNERPARITY_02). Every simultaneously visible overlay is drawn, later ones on top (the export's chained `overlay`; the presenter showed only the first). The Main App drives it with the freeze-aware gameplay clock (`PreviewOutputSeconds`), because the export's overlay keeps playing over a held freeze frame. File positions, including `ClipInSec` beyond 30 s, resolve to their actual window index (MEMEPART_02); frames are decoded in bounded windows (2.5 s, at most 30 frames at 12 fps, max dimensions 360×640 with aspect ratio preserved, active window footprint ≤ 32 MiB, offscreen cache budget 64 MiB in `OwnedLruCache`, CACHEBOUND_05); the existing preview-fidelity marker may still flag long overlays; bounded window caching, not an absolute 30 s file-position clamp, controls decode memory.

---

## 5. Live Meme Cutaway Preview (`MemePreviewDirector`)  {#FFM-MEMEPREVIEW}
* **MEMERESULT_01 (2026-11-25):** the picker additionally offers an on-demand rendered result through the existing `MainMediaController`/`MergerWorker`, with the pending placement injected into a detached payload/EDL. It includes transitions and all sound layers, at preview quality, without committing the pending edit. Main preview payloads use current editor speed/cuts/freezes and replan the music bed on that clock; merged previews use a detached candidate EDL, its kept clip windows and current music settings. Cached results replay without rerendering until a setting changes. Hidden or invalidated results stay paused: placement-canvas Play/Pause cannot restart their audio. Native shutdown must succeed before closing; cleanup checks the owned temp parent/prefix and uses `SafeDirectoryCleanup` off the UI thread. Normal live preview limitations below still apply outside that rendered result. See 04 UI-MEMEFLOW and 05 SYS-STORAGE-TABLE.
* **Media Swap Lifecycle:**
  1. Forward playback crosses `AtSourceSecRelative`: libmpv issues `loadfile` to swap to meme media.
  2. Plays meme media until its duration expires.
  3. libmpv issues `loadfile` restoring gameplay footage paused at the exact anchor frame.
* **Player Loop Guard:** UI tick loop skips execution while `MemePreviewDirector.IsActive` is `true`.
* **Full screen only (MEMEMODE_01):** `SetMemes` ignores corner overlays. Those are drawn by `CornerMemeOverlayPresenter` over the video host on the host's GAMEPLAY clock — never a pause, seek or `loadfile` — and hidden while a cutaway is active (04 UI-MEMESELECT).
* **Directional Trigger:** Scrubbing over an anchor frame holds gameplay still; cutaways trigger on forward playback only.
* **Where playback (re)starts (MEMEPREV_02):** a tick after a start, pause, seek or jump (a cut skip) uses a 0.15 s window BEHIND the playhead instead of a crossing, so a meme at MARK START, at a cut end, after a freeze or right where the user pressed play still plays; a meme at MARK END plays once the playhead is within 0.15 s of it (the player parks before the end). The 0.30 s re-arm guard prevents replays.
* **Level and sound (MEMELEVEL_03 / MEMESOUND_02):** the cutaway plays at the export's MEMELEVEL_02 gain (meme and gameplay LUFS measured once in the background; mpv `volume`/`volume-max` saved and restored) and is muted when its sound is off. Video memes load at `ClipInSec`. Merger previews (edl:// source) play as recorded.
* **Companion Audio Muting (MEME_07):** The meme carries its OWN sound. While `IsActive` is `true`, the background music bed and EVERY voice-over take PAUSE, and resume the moment gameplay returns. This follows structurally from the host tick early-returning — but it is a hard requirement, not a side effect: without it the game audio, the meme audio, the voice-over and the music all play simultaneously in preview.
* **Global Property Save/Restore:** Four mpv globals survive `loadfile` and are saved and restored around every cutaway: `speed` (forced to `1.0` — a meme inside a 2x block would otherwise preview at 2x and export at 1x), `video-crop` and `vf` (a zoom crop belongs to the gameplay; the export splices the meme UNCROPPED), and `image-display-duration` (a still meme would otherwise flash past in mpv's default 1s instead of holding its 4s).
* **Visual Overlays:**
  * Displays `MemeSwapOverlay` during asynchronous file swaps.
  * Blocks the window with `MemeRebuildOverlay` (220ms settle timeout) during timeline rebuilds to prevent visual flicker.

---

## 6. Fades & Intros  {#FFM-FADES}
* **Fade Pads:** With fades on, the export takes extra footage before MARK START / after MARK END: pad = min(1.0 s, available footage ÷ speed) in output seconds; a pad under 0.5 s becomes 0 (no fade on that edge). Source footage used = pad × speed.
* **Fade Length = The Pad:** `fade`/`afade` in and out last exactly the pad (`padStartHumanSec` / `padEndHumanSec`), not pad × speed.
* **MUSICPAD_01:** the music is shifted by the lead pad (`MusicPadAlignment.Align`) so it lands where the preview showed it — see `02_AUDIO_ENGINE_MASTERING.md` MUSICPAD_01.
* **Thumbnail Blackout Prevention:** To prevent pitch-black cover frames (e.g. after a fade-in), every Main App export starts with a still intro (`IntroStillSec`, 0.1 s unless a custom thumbnail sets another length) placed in front of the faded body. It is a SEPARATE input (the source seeked to the thumbnail frame, else MARK START), whose first frame is looped (`select='eq(n\,0)',loop=…`) and `concat`enated before the body, with matching silence on the audio.
* **Meme Fade Rules:** Leading and trailing memes receive output tail fades; middle memes receive zero fades.

---

## 7. Monotonic Progress Tracking  {#FFM-PROGRESS}
Render progress tracking is cost-weighted across sequential phases and must be mathematically monotonic (P_n+1 >= P_n):

```
[Phase 2: Video & Audio Encoding] ---> [Phase 3: Mux & Thumb]
           (0% - 96%)                       (96% - 100%)
```

* **Phase Allocation:**
  * **Phase 1 (Audio Peak Analysis):** a quick measurement of the exported range (only when the peak tamer is on or a meme has sound; cached), labelled "Analyzing Audio Peaks"; encoding still starts at 0%. No normalization pass exists (LOUDSTD_REMOVED_01).
  * **Phase 2 (Video & Filtergraph Encoding):** 0% - 96% (cost-weighted for dynamic zoom, CAS sharpening, speed segments, and mobile crops)
  * **Phase 3 (Muxing & Thumbnail Generation):** 96% - 100%
* **Monotonic Invariant:**
  $$P_{n+1} = \max(P_n, P_{\text{calculated}})$$
  Progress bars are strictly prevented from snapping or lerping backward across multi-pass operations. UI progress values lerp smoothly on ~ 33ms intervals.

---

## 8. Phase 3 Thumbnail Strip Temporal Padding  {#FFM-THUMBSTRIP}
* **Main path (`ThumbnailStripGenerator`, STRIP_01):** when there are at least 2 s of video per thumbnail, the file is opened N times, each input keyframe-seeked (`-noaccurate_seek -ss`) to its sample, one frame taken from each (`trim=end_frame=1`) and the frames joined with `hstack`. No `tpad` is involved.
* **Sweep (short ranges and the fallback when the seeked path fails):** one range is decoded and sampled; if the last sample falls past the real end, `tpad` clones the final frame so the strip has no black gap. `tpad` comes AFTER the `fps` sampler and lasts 1 s:
  ```text
  fps=fps={N/dur}:round=up,scale=-1:60,tpad=stop_mode=clone:stop_duration=1,tile=Nx1
  ```
  `StreamAsync` (frame-by-frame lanes) uses the same `fps → scale → tpad=…:stop_duration=1` order.
* **Background whole-video takes (WHOLESTRIP_01, owner 2026-11-21):** when the main screen loads a video, `WholeVideoFilmstrip.Begin` samples the WHOLE file off the UI thread (one FFmpeg rawvideo pipe, below-normal priority, pausing while any preview plays). Take 1 is quick: keyframes only, $\mathrm{clamp}(\mathrm{round}(D/4), 24, 60)$ frames at 107×60. 20 s later (and once nothing plays) take 2 refines it: exact frames for videos up to 10 min, $\mathrm{clamp}(\mathrm{round}(D), 60, 150)$ frames at 160×90. A take is an immutable pixel array; only a better take replaces a published one; two videos are kept (LRU). Add Music (each clip of its film lane), Voice Over and the Speed Editor ask `TryCompose(path, start, duration, frames)`, which picks for every slot the frame under its centre time and returns a fresh strip the caller owns; they fall back to the range prewarm and then to their own generation. Add Music also re-composes its lane when take 2 lands (`Improved`).
* **Scope:** Music Wizard phase 3, Granular Speed Editor, Voice Over and the Video Merger lanes. Distinct from the 0.1s still intro in §6 (FFM-FADES), which exists to prevent black COVER frames.

---

## 8a. The Quality Dial Asks For Quality  {#FFM-QUALITY}
**The dial's value is a QUALITY TIER. The file size is computed from it and displayed. Never the reverse.**

* **The defect this replaced.** The dial's value WAS the file size (`targetMb = 5 + idx x 5`, 5-100MB). The app then derived the bits-per-pixel that size bought and reported what it had turned out to be — `Blurry-`, `Sharp+`. The one thing a user cares about was an OUTPUT of the control, so reaching a wanted quality meant guessing a size, reading the verdict, and guessing again.
* **Why one guess was never enough.** Bits-per-pixel depends on DURATION. The same 40MB is "Lifelike" on a ten-second clip and "Pixelated" on a three-minute one, so the dial position meant something different in every project and the guessing restarted with each clip. Tiers are duration-independent by construction: "Sharp" is the same Sharp at 10 seconds and at 3 minutes — only the predicted megabytes move.
* **The ladder (18 stops, worst to best):** Pixelated · Blurry · Low · Okay · Good− · Good · Good+ · Sharp− · Sharp · Sharp+ · High− · High · High+ · Ultra− · Ultra · Ultra+ · Premium HQ · **Original**.
  Steps are geometric at roughly 15-20% of bits-per-pixel each, because perceived quality tracks bitrate logarithmically — equal absolute steps would feel enormous at the bottom and identical at the top. The `−`/`+` stops are REAL positions the user selects, not suffixes computed from where a size happened to land.
* **`Original` has no size target at all.** `TargetMbFor` returns null, which signals constant-quality export. The size readout may show a rough prediction from source bitrate, dimensions, frame rate, output duration and audio; that prediction MUST NEVER become an encoder size cap.
* **The maths is the old maths, inverted term for term** — including the 1.5 landscape divisor and the 60fps basis:
  $$\text{videoKbps} = \text{bpp} \times k \times \frac{W \times H \times 60}{1000}, \qquad k = \begin{cases} 1.0 & \text{portrait} \\ 1.5 & \text{landscape} \end{cases}$$
  $$\text{targetMB} = \frac{(\text{videoKbps} \times t_{\text{billable}}) + (\text{audioKbps} \times t_{\text{sec}})}{8192}$$
  ⚠️ The 1.5 is **not** cosmetic: the old forward pass divided landscape's bits-per-pixel by it before naming the result, so landscape must carry 1.5x the bitrate to earn the same word. Dropping it silently re-grades every landscape export by two or three tiers.
  ⚠️ Audio follows the old rule in the old order: assume 192 kbps, fall back to 64 kbps only if the resulting file would be too small to afford it.
  ⚠️ VIDEO is billed on $t_{\text{billable}}$ (freeze-discounted, below); AUDIO is billed on the FULL $t_{\text{sec}}$. A frozen picture still has a soundtrack running under it.
* **The export contract did not change.** `ProcessWorker` receives "target megabytes, or null for constant quality". `OutputSizeEstimator.CalculateMain` supplies both the readout and the target. Export captures fresh inputs and awaits this calculation, rather than using the last asynchronous UI result. Do NOT pass a tier index into the encoder.
* **Default is `Good +` (tier 6),** not a megabyte figure, and `DefaultValues.QualityBehavior` defaults to `ValueDefaultBehavior.RememberLast` (`DefaultValues.StartQualityIndex` / `LastQualityIndex`) so the slider starts on `Good +` by default and then remembers the last slider position from the last video across sessions.

### The Worker's Quality Level Is Not The Tier Index (QUALITY_02) — NON-NEGOTIABLE
`VideoConfig.GetQualitySettings` (Core, deliberately unchanged) branches on `q >= 20`:

| `q` | `keepHighestRes` | `targetMB` |
| :--- | :--- | :--- |
| `>= 20` | **true** | the override — `null` means constant quality |
| `< 20` | false | override ?? `5 + q * 5` |

The old dial was 0-20, so its top stop WAS 20 and fell into the first branch by construction. The tier ladder tops out at **17**, which lands in the SECOND branch — so passing the raw tier index strips `Original` of `keepHighestRes` AND, if the override were ever null, caps it at `5 + 17 * 5 = 90 MB`. **The one tier whose entire promise is "no limit, best possible" becomes the most limited stop on the dial.**

`QualityLadder.ToWorkerQualityLevel` maps `Original -> 20` at the App boundary. Mapping here rather than moving the Core threshold keeps the worker's contract intact — it is shared with the Video Merger — and puts the translation at the one layer that knows tiers exist.

### A Frozen Second Is Not A Normal Second (QUALITY_03)
A freeze holds ONE still picture; every frame after the first is a near-empty P-frame. Counted as full seconds, a 3-second freeze inflated the estimate by 3 seconds of motion footage that will never be encoded, and the export aimed at a size it did not need.

$$t_{\text{billable}} = (t_{\text{sec}} - t_{\text{freeze}}) + (t_{\text{freeze}} \times 0.15)$$

⚠️ **ONLY FULLY SAFE ON CPU (TWO-PASS VBR).** With a size target, `libx264` runs an analysis pass and allocates bits by complexity, so a smaller target does not starve the moving footage — the freeze simply stops being paid for. A GPU encoder (NVENC/AMF/QSV) with a size target is single-pass CBR: there the discount takes bits AWAY from the motion. The discount is currently applied on both routes.
⚠️ Size estimates derive duration and held-frame seconds from the SAME `OutputTimeline`: total output seconds and the sum of its freeze chunks. The older `TimelineViewModel` duration walks must not drive output-size estimates: they treated freezes as replacements and ignored cuts when speed segments existed.

### No Marks Set Means The Whole Video (QUALITY_05)
Before MARK START or MARK END is pressed, `TrimEndMs` is 0 and the older duration calculation hit its 1 ms floor, so the estimate read as nothing on a freshly loaded clip. `CaptureSizeRequest` resolves an unmarked start to 0 and an unmarked end to the known video duration. If that duration is still unavailable, `OutputSizeEstimator.CalculateMain` resolves the end from source metadata. Each explicitly marked boundary remains in effect.

⚠️ **READ-ONLY FALLBACK.** `EnsureTrimPointsSet` applies the same rule but MUTATES — it stamps `IsTrimStartSet` / `IsTrimEndSet` true, which changes what the marker buttons and the export do next. A passive size calculation that silently marked a clip as trimmed would be a far worse defect than the blank label it fixes. Resolve the two numbers locally; write nothing.

With **no video loaded at all**, the size readout shows an em dash, never a zero-byte estimate.

### Live size estimates in Main App and Video Merger (SIZEESTIMATE_01) {#FFM-SIZEESTIMATE}
* Main estimates include trim bounds, base speed, granular speeds, cuts, freeze insertions, the 0.1s intro and meme durations. Explicit meme placements take precedence over the legacy start/end meme, matching export. Portrait mode and quality use the existing quality ladder.
* Main's label binds to `Export.EstimatedFileSizeText` with a matching descriptive tooltip. Both apps format approximate sizes as MB, GB or TB. Unknown or incomplete media details show an em dash, never a misleading partial total.
* Main's first estimate uses known timeline inputs. Merger can reuse metadata from the last completed queue estimate. A background pass checks cached file identity and probes missing/changed media, then refines the number. Normal edits reuse metadata. No trial encode is started during editing.
* Opening a video initializes its known duration without marking trim points. On recovery, if player duration is not ready and no end is marked, the background estimate resolves the end from probed source metadata without changing the editor's trim selections.
* Merger estimate = the 100% bitrate (duration-weighted video bitrate, SAME clamp as `MergerWorker`) × the quality ratio (MERGEQUALITY_01; 1.0 at 100%, floor 300 kbps below it).
* **MERGEQUALITY_01 — below 100% is always smaller (P11).** The old path encoded below 100% with an UNCAPPED constant quality (CQ 16–35); on high-motion gameplay CQ 16–17 out-spent the 100% bitrate, so 95% produced a bigger file than 100%. Now below 100% the Merger encodes single-pass VBR at `MergerTargetKbps(avg) × MergerQualityRatio(p)` (ratio = 2^((15−CQ(p))/6): 0.79 at 95%, 0.28 at 50%, 0.10 at 5%), maxrate ≤ min(100% peak, 2× target); the estimate uses the same number. CQ remains only when the source bitrate is unknown. Harness (2 × 3 s 1080p60 noise clips, 16.9 MB): 100% 17.1 MB, 95% 13.9 MB, 50% 4.8 MB.
* **MERGESIZE_01 — the Merger estimate uses the edit list's length.** When the captured `MergeEdl` describes the queue, `MergerSizeRequest.OutputSeconds` = `CompositeTimeline.Build(edl).TotalOutputSec` (base speed, granular speeds, freezes, memes, cuts, removed intros, custom-thumbnail still) and replaces `files ÷ speed`; TOTAL LENGTH shows the same number. Every changed capture re-requests the estimate (deduped).
* Audio counts once as the exported soundtrack. Merger always writes 192 kbps AAC; mixing in music does not add the original music files' bytes. Every Merger estimate (and the Main App's `Original` prediction) includes 1% container overhead. These predictions cannot guarantee a final size without encoding the full content.
* Worker lifetime and stale-result guarantees are specified in `05_SYSTEM_LIFECYCLE_STORAGE.md#SYS-SIZEESTIMATE`.

---

## 8b. Export Is Single-Flight, And Its Child Processes Are Owned  {#FFM-EXPORTLIFETIME}
* **OUTPUTCOMMIT_01:** `FinalOutputCommit.MoveAsync`, shared by `ProcessWorker` and `MergerWorker`, retries only Windows access/sharing/lock violations (native codes 5/32/33) while saving the finished file, at 100 ms intervals for up to 1.5 seconds. It preserves the caller's overwrite policy and propagates persistent failure. `FinalOutputCommitTests` covers released/persistent locks and preservation of an existing output; tests must not rerun the whole export to hide a failed save.
* **`EXPORTSESSION_01` — the PROCESS button is not a lock.** Export previously had exactly one mutual
  exclusion mechanism — `processButton.IsEnabled` — and the overlay's `CancelRequested` handler
  defeated it by re-enabling the button and dismissing the overlay **in the same breath as** signalling
  cancellation, while FFmpeg was still being killed (`ReadExitCodeSafely` alone grants 5 s of grace
  plus 2 more) and a multi-gigabyte job temp directory was still being deleted. Three consequences:
  two FFmpeg pipelines ran concurrently; the second export disposed the `CancellationTokenSource` the
  first worker still held registrations on; and both pipelines resolved the same output filename.
  * Cancel is now a **state transition**, not a UI reset: it signals the token and shows
    `CANCELLING...`. The overlay is dismissed and the button re-armed in exactly one place — the
    `MainWindow.ProcessVideoAsync`, after `ExportCoordinator.StartAsync` returns (session Idle).
  * Superseded in ownership (not in behaviour) by `EXPORTSESSION_02` below.
* **`EXPORTSESSION_02` — the lifecycle is owned by `ExportCoordinator`, not by `MainWindow` (Mission 7B).**
  `App/Services/ExportCoordinator.cs` (`IExportCoordinator`) owns the `Idle / Running / Cancelling`
  state, the `CancellationTokenSource`, the in-flight `Task`, the single-flight gate, `Cancel()`, the
  final `ExportCompletion` and the exactly-once completion transition. `MainWindow` no longer has
  `_processCts`, `_exportRunning` or `_exportInFlight`.
  * `StartAsync(ExportRequest)` accepts only from `Idle`; while `Running` **or** `Cancelling` it returns
    `ExportOutcome.Rejected` without touching the live session and without a completion notification.
  * `Cancel()` performs `Running -> Cancelling` and signals the token **under the gate**; it never
    transitions to `Idle`. `Idle` is reached in exactly one place, after the runner's `Task` completes:
    `Idle` -> dispose the source -> `StateChanged(Idle)` -> `Completed` (once). The source is cleared
    under the same gate before disposal, so a cancel can never land on a disposed source.
  * `ShutdownAsync(timeout)` cancels and waits bounded (`MainWindow.OnClosing`: 3 s); a pipeline that
    outlives the bound stays `Cancelling` — the coordinator never claims `Idle` for it.
  * A runner exception is never swallowed: it becomes `ExportOutcome.Failed` with
    `ExportCompletion.Error` (MainWindow shows the unchanged "Export failed" dialog) and a `Recoverable`
    breadcrumb in `IFaultSink`. Listener and dispose failures are reported through `IFaultSink`.
    `OperationCanceledException` is `Cancelled`, never a fault.
  * The coordinator does NOT own the FFmpeg graph, encoder policy, `ProcessWorker`, controls or
    dialogs — `ProcessVideoCoreAsync` runs the pre-flight and `ExecuteExportAsync`, and post-export
    dialogs (`FinishedDialogWindow`, `ErrorReporter`, `Close()`) run in `ProcessVideoAsync` via
    `RunPostExportUiAsync` only AFTER `ExportCoordinator.StartAsync` returns (`ExportState.Idle`),
    so clicking Exit or closing right after an export finishes never triggers `"Stop the export?"`.
    The immutable `ExportPayload` is still composed inside `ProcessVideoCoreAsync` after pre-flight,
    so the single-flight gate covers pre-flight and encoding without holding `Running` open across
    post-export dialogs.
  * Proven without a window by `ExportCoordinatorTests` (fake runner).
* **`CANCELREG_01` — `RunAsync`'s cancellation registration lives INSIDE its `try`.** Taken outside it,
  an `ObjectDisposedException` from a already-disposed source escaped `RunAsync` without ever reaching
  `EmitFinished`, so the controller's `TaskCompletionSource` never completed and the awaiting UI hung
  forever with the overlay already gone. `RunAsync`'s `finally` additionally asserts that
  `EmitFinished` has fired, reporting a failure rather than allowing any silent return to wedge a caller.
* **`OUTPATH_01` — `ResolveOutputPath` RESERVES, it does not test.** A `File.Exists` scan is a TOCTOU:
  two pipelines both saw the same index free and the later `File.Move(..., overwrite: true)` silently
  destroyed the earlier render. The name is now claimed with `FileMode.CreateNew` + `FileShare.None`
  (an atomic filesystem-level create-or-fail), bounded at 10,000 attempts; the zero-byte placeholder is
  overwritten by the pipeline's own move, and removed if that move fails.
* **`WORKERLIFETIME_01` / `WORKERLIFETIME_02` — `ProcessWorker` is `IDisposable` and MUST be disposed.**
  `MainMediaController` let every instance fall out of scope, which made `ISSUE_11`'s kill-the-FFmpeg-tree
  backstop unreachable code — the exact orphan it describes (fans at full tilt, pegged CPU, nothing on
  screen). The worker is now `using`-scoped as the outermost scope so disposal happens strictly after
  `await tcs.Task`, the `ct.Register` handle is `using`-scoped instead of discarded, the
  `TaskCompletionSource` is created `RunContinuationsAsynchronously`, and a fault continuation on
  `RunAsync` converts any escape into a reported failure instead of a hang.
* **`PROCGATE_01` / `PROCGATE_02` — the live child process is handed between threads under a gate.**
  `_currentProcess` was a non-volatile field (its two neighbours were already `volatile`) tested for
  null and then `Kill`ed as two separate reads, so a cancel could land in the window where the export
  thread had nulled and disposed it — `ObjectDisposedException`, swallowed, cancel silently lost, after
  the log had already announced *"Terminating FFmpeg process tree."* All access is now through
  `SetCurrentProcess` / `TakeCurrentProcess` / `PeekCurrentProcess` under `_procGate`, held for a
  reference copy only and never across a `Kill`, a `Dispose` or any I/O. `TakeCurrentProcess` claims the
  reference and clears the slot atomically, so exactly one caller can ever dispose a given `Process`.
  The **thumbnail grab** — previously the one child process published nowhere, registered against no
  token and unknown to `ChildProcessTracker` — is now wired like every other.
* **`PIPEDRAIN_01` — drain before dispose, on every path including cancellation.** The two-pass tail
  returned early on `OperationCanceledException` straight into a `finally` that disposed the `Process`,
  closing the `StandardOutput`/`StandardError` pipe handles while both reader tasks were still inside
  `ReadLineAsync`. Both faulted unobserved and the anonymous pipe pair survived to finalization. Both
  readers are now awaited (bounded at 5 s) before the process is disposed, exactly as the main encode
  loop already did.

---

## 8c. Automatic Output File Names  {#FFM-OUTNAME}
* **`OUTNAME_01` / `SETNAMEONE_01` — one editable base name, the Merger adds "-merged".**
  `ProcessWorker.OutputBaseName` comes from `AppSettings.MainOutputBaseName` (default
  `FreeVideoStudio`); `MergerWorker.OutputBaseName` is `OutputFileNaming.MergerBaseFor(MainOutputBaseName)`
  = that name + `-merged` (default `FreeVideoStudio-merged`, kept within 80 characters). Edited in
  Settings › Files & Folders (`04` UI-SETTINGS-ABOUT); `AppSettings.MergerOutputBaseName` was removed
  (an old value is ignored). The finished file is
  `OutputFileNaming.NumberedFileName(base, N)` = `<base>-<N>.mp4`, N = first free index from 1.
  The Main App still RESERVES the name (OUTPATH_01); the Merger keeps its existence scan.
* **The base name is user input in a path.** Both workers re-run `OutputFileNaming.Sanitize`
  (defence in depth): invalid file-name characters and separators become `_`, control characters
  are dropped, leading spaces/dots and trailing dots/spaces/dashes/underscores are trimmed,
  reserved device names (`CON`, `NUL`, `COM1`…) and empty results fall back to the default, and
  the length is clamped to 80 without splitting a surrogate pair (OUTNAME_02: half an emoji became U+FFFD in FFmpeg's UTF-8 arguments). A bad setting can never fail an export or leave its folder.
* **Rescued renders keep fixed prefixes** (`FreeVideoStudio-RECOVERED-`, `Merged-Videos-RECOVERED-`,
  RESCUE_01) so the user and the crash digest can always tell which tool produced them.
  A rescue whose move fails removes its own zero-byte name reservation (RESCUE_02), so a
  `…-RECOVERED-…mp4` in the temp root always holds a real render.
  RESCUE_03: the Main App reserves the output name INSIDE the rescue try, so a destination that fails at Finalizing (drive removed, folder replaced, access denied) rescues the render as a DestinationError instead of deleting it with the job folder as a "could not start" error.

---

## 9. Production Binary Discovery Hierarchy  {#FFM-BINPATH}
* **Strict Search Order:** `BinaryPathResolver.Resolve(name, "backend", "binaries")` (used by `ProcessWorker`, `MergerWorker`, `EncoderManager` and the App, including the Video Merger window's clip analysis — MERGERPROBE_01: a hand-rolled "five folders up" guess missed `binaries\` from deeper output folders, every clip analysis failed and the merged preview stopped at the first join) checks, from the exe's folder (`Environment.ProcessPath`, else `AppContext.BaseDirectory`), and stops at the first hit:
  1. `backend\` — **ALWAYS PROBED FIRST.**
  2. `..\..\..\..\..\backend\`
  3. `binaries\`, then `..\..\..\..\..\binaries\`
  4. Nothing found → the bare name (`ffmpeg.exe`) is returned, so Windows searches the system PATH. ⚠ RISK: this can bind a system FFmpeg of unknown version — exactly what the next bullet forbids.
* **Why The Order Is Non-Negotiable:** The production installer (Inno Setup, staged by `FvsBuild` `Staging.cs`) installs the binaries into `backend\` beside the executable. Probing anything else first lets a production build either fail to locate its executables or silently bind a system-wide FFmpeg of unknown version and build flags — a filtergraph this suite depends on (`cas`, `acrossover`, `sidechaincompress`) may not exist in that binary.
* **Dev/Prod Parity:** Because MSBuild mirrors the installer's `backend\` layout into `bin\Debug`, the identical lookup satisfies both environments with no conditional compilation.
* **`ffplay.exe` Is Not Copied:** It is unused — music preview runs through an isolated `MpvIpcClient`.
* **BINPATH_01 — known divergence (unresolved):** Crop Tool (`BinaryPathProbe.ResolveForCropTool`: 8 candidates rooted at `Environment.ProcessPath`) and Voice Over (`ResolveForVoiceOver`: 4 candidates rooted at `AppContext.BaseDirectory`) do NOT use `BinaryPathResolver`. Under single-file AOT the two roots can differ. Unifying them changes behaviour and needs a real-install check.

---

## 10. Centralized Meme Library, Probe & Cloud Delta Sync  {#FFM-MEMELIB}
* **Default Asset Directory (MEMEFOLDER_02):**
  ```text
  %USERPROFILE%\Videos\FreeVideoStudio\Memes
  ```
  Resolved via `MemeDirectory.GetDefault()` = `MyVideos\` + `ApplicationPaths.AppDirectoryName` + `\Memes`, overridable in global settings. Folder names never contain spaces (NOSPACE_01, `05` SYS-NOSPACE).
  * **MEMEPURE_01 — the lookup has no side effects.** `ResolveActive(configured)` / `GetActive()` only compute the path (no folder creation, no settings write, no migration). `EnsureActiveExists()` is the one entry point that creates the folder, used by the scan, the download, the starter delivery and Settings › Open folder.
  * **Move of the old default:** builds before MEMEFOLDER_02 used `Videos\Free Video Studio\Memes`. `MemeDirectory.EnsureLegacyDefaultMigrated` runs once per process, started explicitly at app startup off the UI thread (`StartLegacyMigration`, MEMEPURE_01); the scan, the starter delivery and the recovery restore await `WhenReadyAsync()` first, so no caller ever sees a half-moved folder. It moves every file into the new folder. Never overwrites: an identical duplicate in the old folder is deleted, a different same-named file stays in the old folder and is logged. Empty old folders are removed. A Settings override pointing AT the old default is cleared; any other custom folder is untouched. The move is appended to `migration-paths.json` (UPGRADE_05), and the recovery restore paths call `MigrationPathResolver.ResolveSavedFile`, so projects and recovery files that name a meme by its old full path still open it.
* **Boot Scan Contract:** Scans `.mp4`, `.mkv`, `.avi`, `.png`, `.jpg`, `.jpeg` (`MemeCatalog`) and **SKIPS 0-byte files**. Each survivor is probed for native dimensions and its aspect ratio (Width / Height) is computed and cached for the portrait validation rule in `04_UI_UX_AVALONIA_SPEC.md` (UI-MEMESELECT).
* **Directory Management:** Settings exposes the path plus `Open Folder` / `Change Folder`. A change updates global config and triggers a re-scan; an `UnauthorizedAccessException` reverts the path in a try-catch rather than leaving the app pointed at an unreadable folder.
* **Dynamic Cloud Retrieval (Delta Sync):** `"Download more meme videos..."` / `"Download more meme pictures..."` in the meme selector and the `⬇ More videos` / `⬇ More pictures` buttons in the meme picker open a confirmation dialog, then list the repository folder. **Only files MISSING locally (or present only as an LFS pointer / 0 bytes) are downloaded** — a full re-pull is forbidden. Every open meme list refreshes on completion through `MemeDirectory.NotifyChanged`.
  * **One repository folder (MEMEFOLDER_01):** all memes live in `meme/` (`MemeCatalog.CloudMemeFolder`); the former `mp4/` and `jpeg/` folders are gone. `MemeCategory.Video` / `MemeCategory.Image` (MEMECAT_01) filter that folder by extension (`MemeCatalog.ExtensionsFor`). Clients older than MEMEFOLDER_01 get a "not found" error and must update.
  * **Listing (MEMESYNC_01):** `GET api.github.com/repos/{owner}/{repo}/git/trees/HEAD:meme` — up to 100,000 entries with blob sizes. The contents API it replaced stopped at 1,000 entries with no paging.
  * **A failed listing is an error (MEMESYNC_02):** 404 → "The online library could not be found. Update Free Video Studio…"; 403/429 → rate-limit message; any other status → error. It is never reported as "you already have everything".
  * **LFS first (MEMESYNC_03):** a blob of at most 1,024 bytes is an LFS pointer, so it is fetched from `media.githubusercontent.com/media/{owner}/{repo}/HEAD/meme/{name}` first, otherwise from `raw.githubusercontent.com/{owner}/{repo}/HEAD/meme/{name}`; the other host is the fallback (`media.` answers 404 for a non-LFS file). A result that is still a pointer or empty counts as a failure. Downloads land in `{name}.part` and are renamed only when complete.
* **Starter set (`STARTER_01` / `STARTERLIST_01`):** the installer ships `starter\meme` (staged from `build\starter_meme\` — the two generated Countdown clips, Quick Flash clip, three generated pictures and `oopsie.png` — so generated starter tests stay separate from the user's `meme\` folder) and `starter\mp3` (two Creative-Commons songs — Savfk "The Travelling Symphony", CC BY 4.0, and System Recall "Aftertune", CC BY 3.0 — each with its attribution `.txt`; **OSSMEDIA_01** (2026-11-11): the installer ships only openly licensed media, a condition of open-source code signing; the NCS track and the uncredited song left the starter set). **Songs (owner decision 2026-11-11):** ALL songs, licensed or not, live in `mp3\` with no exception (35 missing tracks restored from local LFS cache), and "Download more" offers every one of them; a credit `.txt` sits beside a song only where one exists. Only the installer starter set (`StarterMp3` / `MemeAssets.StarterFiles`) is restricted to openly licensed, credited songs (`OSSMEDIA_01`). `MemeAssets.StarterFiles` and `Staging.StarterMeme` must list the same names (`MemeLibraryTests.StarterListsMatchTheStagingLists`); a missing file halts staging. Delivery happens once (`starter_meme.delivered`); an existing `starter_mp4.delivered` or `starter_jpeg.delivered` marker counts as delivered, so a user's deletions stay deleted and new starter files reach existing users through "Download more".
* **External Meme Ingestion:** A meme chosen from outside the directory is COPIED into the active directory, and its path is serialized into the recovery state and verified for existence on boot.
* **Runtime Logging:** `MemeSelected` is logged with `FileType`, `FilePath`, `Width`, `Height`, `AspectRatio`.
* **Image Meme Duration:** `.png` / `.jpg` / `.jpeg` show for the length chosen in the picker, 1–10 s (`MemePlacement.MinStillDurationSec` / `MaxStillDurationSec`), default `StillImageDurationSec` = 4.0, via `-loop 1 -framerate {targetFps}` … `-t {D}`. Video memes play their chosen part (`-ss ClipIn -t D`, MEMETRIM_01).

---

## 11. Colour Management  {#FFM-COLOR}
* **COLOR_01:** every delivered file is SDR BT.709, TV range, and TAGGED (`ExportColorPolicy.OutputTagArgs` in `EncoderManager.GetCodecFlags` and `TwoPassEncoding`).
* `MediaProber.GetVideoColorInfoAsync` reads `pix_fmt`/`color_*`. `ExportColorPolicy.BuildConversionChain` decides:
  * SDR 709 limited → nothing added (GPU route kept).
  * full range or BT.601 matrix → `colorspace=…:range=tv`.
  * HDR (PQ/HLG) → `zscale`+`tonemap=hable` when the bundled FFmpeg lists both filters, else Degraded (export continues).
* Insertion point: `ProcessWorker`, right after the timing stage (speed/cuts/CFR) on BOTH the main and HUD branches, and BEFORE fades, intro, portrait crop, HUD overlays and memes. `MergerWorker` applies it per input before concat.
* Any conversion filter is outside `ExportVideoPipeline`'s CUDA table, so HDR/full-range sources take the CPU filter route automatically.
* **Preview (PREVIEWFIDELITY_01):** mpv decodes full-range and BT.601 sources by their own tags, so the converted SDR export looks the same — not a difference. An HDR source is tone-mapped by mpv's renderer, not by this chain, so the Main App lists it on the preview-fidelity marker. The HDR Degraded notice is raised by real exports only; the background preview-mix render (`AudioPreviewOutputPath` set) no longer re-raises it after every edit.

---

## 12. Thumbnail Intro Tag & The Merger's Thumbnail Scraper  {#FFM-SCRAPER}
* **SCRAPER_01 — the tag.** Every output that starts with the 0.1 s still thumbnail intro (the frame SMS/WhatsApp show, so a shared clip is never a black thumbnail) is stamped `fvs_intro_sec=<seconds, F3>` via `IntroTag.OutputArgs` (`-metadata … -movflags +faststart+use_metadata_tags`). Written at EVERY final write: `ProcessWorker` single-pass, slow pass 2 and the two-pass tail; `MergerWorker` the same three. A plain remux DROPS mdta keys, so no path may rely on the tag surviving a copy.
* **SHARECOVER_01 — the cover shows the whole thumbnail (owner 2026-11-27).** Chat apps (WhatsApp, WhatsApp Web, MMS) build their preview from the first frame and crop tall videos slightly. In a PORTRAIT export the intro frames are rebuilt as the frame scaled to `ShareCover.Fraction = 0.92` (both sides, aspect unchanged, even sizes) centred on a blurred (`boxblur` 40) and darkened (`eq=brightness=-0.12`) copy of itself, so a crop of up to 4% per edge loses nothing. `ProcessWorker` applies it LAST, after memes and captions (`ShareCover.ShrinkLeading`: `split` → `trim=duration=intro` → shrink → `overlay=eof_action=pass` over the full stream), so the length, frame count, `fvs_intro_sec` and `fvs_timing` are unchanged and only frames `[0, intro)` differ; the Merger shrinks its custom-thumbnail still (`ShrinkFrames`) for portrait output, and a kept clip-1 intro already carries it. Landscape exports are untouched. Portrait graphs were already on the CPU route (overlay/crop), so encoder routing does not change. Verified with the bundled FFmpeg: 120/120 frames, frame 5 = cover, frame 6 = original.
* **Detection is tag-only.** `IntroTag.Read` accepts `0 < v ≤ 2.0` and `v ≤ duration/2`, else 0. Untagged files (older exports, other programs) are never cut. No pixel heuristics.
* **SCRAPER_02 — `MergedTimeline` is the single clock** for the merger preview, the Music Wizard's lanes (`MusicWizardWindow.MergerClipWindows`), the merger music preview and the export (`MergerWorker.ClipIntroSkipSec`). Merged seconds = kept clip content end to end, 1.0x, EXCLUDING the synthetic custom-thumbnail intro.
  * Clips 2..N: tagged intro removed while the scraper is on.
  * Clip 1: kept, UNLESS a custom thumbnail (**SCRAPER_04** — SET / MOVE HERE / REMOVE THUMBNAIL + draggable camera marker; the frame is clamped out of any removed intro) is set → removed regardless of the scraper, replaced by a 0.1 s still of the chosen frame (`ThumbnailClipIndex`/`ThumbnailSourceSec`), prepended with silence AFTER speed, concat and the music mix (music never moves).
  * Fades are untouched. A removal that would leave < 0.05 s of content is refused.
  * `Remap` re-anchors a merged position through (clip, source second). The music window is remapped whenever the layout changes, so a song starts on the same clip moment in preview and file.
* **SCRAPER_03 — analysis is background.** `MergeClipAnalyzer`: one metadata probe per file (in-process libav, ffprobe fallback — FFM-LIBAVPROBE) on the thread pool, 2..4 in parallel, cached by path+size+mtime. The UI awaits finished tasks only; MERGE/ADD MUSIC await `EnsureTimelineReadyAsync`.
* **Merged output tag:** custom thumbnail → 0.100; clip 1 intro kept and untrimmed → its tag ÷ speed; else no intro — `fvs_intro_sec` is omitted, but `fvs_timing` is always written (`intro=0`).
* **SCRAPER_05 — setting** `MergerThumbnailScraper` (default ON; settings schema v8 forces it ON for upgraders; v9 = REMOVEUX_01; UI label: "Skip cover pictures"). Surfaces: merger bottom-left checkbox, Settings › Editing › Video Merger.
* **TIMINGTAG_02 — frame-exact timing tag.** Every export also carries `fvs_timing=v=2;fps=N/D;intro=F;fadein=F;fadeout=F` (frames at the export CFR). File layout: `[intro][fade-in … body … fade-out]`. A fade key is OMITTED (unknown) when a meme sits at that edge; `0` means no fade. `ExportTimingTag.Read` prefers v2 and falls back to the v1 seconds key. Merged outputs write fades too (OUTTAG_01).
* **FRAMESNAP_01 — cuts land on real frame pts.** When a queued clip's timing tag has `intro=F>0`, `MergeClipAnalyzer` runs `FramePtsProbe` (ffprobe `frame=best_effort_timestamp_time`, first F+16 packets, sorted, µs relative to `format.start_time`) and the intro cut is the pts of frame F, not F/fps. Merger trims are written with 6 decimals and the start backed off by `TrimStartEpsilonSec` (0.5 ms) so the frame at the cut is kept. Verified on 60, 59.94 and VFR clips (a nominal F/fps cut drops one real frame on the VFR clip).
* **CLIPFRAMES_01 — every plain clip has exactly the composite's frame count (P9).** `fps=60` over a whole file emits up to the last frame's END, one frame more than `round(keep × 60)` on e.g. a 59.94 source. When `MergerWorker.Edl` describes the queue, each clip WITHOUT effects gets `tpad=stop_mode=clone:stop=1,trim=end_frame=N` after `fps=60` and its audio `apad,atrim=end=N/60` (silence of N/60 when it has none), N = `round(clip.OutputLengthSec × 60)`. Harness (odd lengths, 59.94/30/60 sources, scraper on): plain 380/380 frames at 1.0x and 253/253 at 1.5x, effects chain 410/410 and 293/293, audio = video.
* **MERGEGRAPH_01 — Merger clips with granular effects (P7.1).** `MergerWorker.Edl` (set from the Merger's edit list; ignored unless it has the same clips in the same order as `InputFiles`). A clip WITHOUT effects keeps the plain chain unchanged. A clip WITH effects goes through `MergeClipGraph.Build`: trim kept window (FRAMESNAP epsilon) → the Main App's `GranularSpeedBuilder.Build` in SOURCE pixels (speed segments absolute, freezes = speed-0 segments, zoom, cuts clip-relative, base speed outside segments = D19, no HUD branch) with every internal label prefixed `c{i}_` → canvas chain + fps=60 → memes spliced at their output times (Build's time mapper; AtStart 0 / AtEnd fade-out start / Mid; memes fit-padded to the canvas, CFR, own audio padded or silence) → `concat` → `[v{i}][a{i}]`. Meme files are extra inputs after the thumbnail input (images `-loop 1 -framerate 60 -t D`); a missing meme file is skipped and logged. `outputDuration` = `CompositeTimeline.ClipsOutputSec` when any clip has effects. Harness (container): 3 clips (cut + image meme / 0.5x ramp / freeze + video meme AtEnd) → 15.800 s exactly as predicted, audio = video, no intro frames, every run the expected frame count; 4-clip variant within +1 frame. **Meme level in the Merger (now MEMELEVEL_02; P9 shipped MEMELEVEL_01):** a meme with sound is measured once per file (`MemeLoudness.MeasureLufsAsync` → `AudioLoudnessProbe`) and gets the Main App's rule — `MemeLoudness.GainFor`: gain = measured gameplay − measured meme, clamped −24…+12 dB; either side unmeasured = as recorded; no per-meme limiter (the final-mix safety limiter covers it; see "Meme Loudness (MEMELEVEL_02)" above). The figures below were measured under MEMELEVEL_01. P9.2 harness: 3 clips (cut + AtStart video meme / 0.5x ramp + Mid video meme / freeze + AtEnd image meme) → 16.500 s = prediction, audio = video; meme -20.6 LUFS raised (+6.6 dB), clip audio unchanged.
* **MUSICMAP_01 — music by output time (P7.2, D8).** The Merger converts the music window's merged-clock start/end to finished-body seconds with `CompositeTimeline.MergedSecToBodyOutputSec` (effects and base speed before that moment move it; the thumbnail intro is excluded because it is prepended after the mix). The music itself is never stretched. Harness: music placed at merged 6.0 s after a cut and a 1.5 s meme → heard from 8.0 s (predicted 8.0000) to 11.05 s.
* **OUTTAG_01 — merged output fades (P7.3).** The merged file's `fvs_timing` carries clip 1's fade-in and the last clip's fade-out (60 fps frames, divided by the base speed) when they survive unchanged: tag known, kept window still contains the fade, no granular effects on that clip. Otherwise the key is omitted (unknown). Harness: `v=2;fps=60/1;intro=6;fadein=30;fadeout=60`.

---

## 13. In-Process Metadata Probe (libav)  {#FFM-LIBAVPROBE}
* **LIBAVPROBE_03 — one router.** `MediaProber.ProbeAsync` and `OutputSizeEstimator.ReadMediaAsync` call `MediaMetadataProbe.ProbeAsync(ffprobePath, path, 15 s, token)`. The answer is ffprobe `-show_format -show_streams` JSON in both backends, so every accessor keeps its existing stream-selection rule bit-for-bit: FIRST `codec_type=video` stream (attached pictures included — MP3 cover art is a video stream, as ffprobe reports it), ANY audio stream, `format.duration` then the first video stream's `duration`, first stream `bit_rate` > 0 then `format.bit_rate`, `format.tags` for `fvs_timing`/`fvs_intro_sec`, `avg_frame_rate` for the size estimate.
* **Fields emitted (only what a consumer reads):** `format.duration` (`%f` seconds, omitted at AV_NOPTS_VALUE), `format.bit_rate` (> 0), `format.tags`; per stream in container order `index`, `codec_type`, video `width`/`height`/`pix_fmt`/`color_range`/`color_space`/`color_transfer`/`color_primaries` (colour keys omitted when UNSPECIFIED — ffprobe's optional-field rule), `avg_frame_rate` `num/den`, `duration`, `bit_rate`. Rotation, sample rate, channel layout and codec names are NOT emitted: no caller reads them (rotation would be `codecpar->coded_side_data` + `av_packet_side_data_get(AV_PKT_DATA_DISPLAYMATRIX)` + `av_display_rotation_get`; `av_stream_get_side_data` does not exist in this build; channel layout would be `AVCodecParameters.ch_layout`).
* **Fallback (explicit, bounded, logged, one-way):** native `Unavailable` (DLLs missing, version or layout guard; latched per process, logged once) → ffprobe. Native `MediaError` → ffprobe ONCE with the remaining budget, reported `Faults.Recoverable("LIBAV-FALLBACK")` (log-only). Cancellation → re-thrown, never a fault, never a fallback. Native timeout → `OperationCanceledException`, as `AsyncProcessRunner` always threw. ffprobe never falls back to native. `FVS_MEDIA_PROBE=ffprobe` (or `MediaProbeBackend.Ffprobe`) forces the subprocess; the subprocess path is the pre-existing code, unchanged.
* **LIBAVPROBE_02 — loading.** Once per process, by absolute path, from the first directory holding avutil-60/swresample-6/avcodec-62/avformat-62: the resolved `ffprobe.exe`'s directory, then FFM-BINPATH's `backend\` → `binaries\` order. Loaded in dependency order (avutil → swresample → avcodec → avformat) so every dependent binds by module name to the copy already loaded. The 21 entry points are unmanaged function pointers bound with `NativeLibrary.GetExport` against those exact handles — NOT `[LibraryImport]` + `DllImportResolver`, because .NET allows one resolver per assembly and Core's libmpv P/Invokes already need that slot (MediaPipelineChecks registers it; the two collided). NativeAOT-safe (no stubs, no `GetDelegateForFunctionPointer`, no reflection). Never the user's PATH. Never unloaded.
* **LIBAVPROBE_01 — ABI.** Struct offsets are pinned to FFmpeg commit `1e5c65f539` (bundled build `N-119166-g1e5c65f539-20250408`; Lavf 62.0.100 / Lavc 62.0.101 / Lavu 60.1.100), compiled with `x86_64-w64-mingw32-gcc` against that revision's headers. Guards: exact major.minor of all three libraries; `AVFormatContext.av_class == avformat_get_class()`; each `AVStream.av_class == av_stream_get_class()`, `index == slot`, `codecpar != NULL`. A failed guard disables native for the process → ffprobe. **Replacing the bundled FFmpeg requires re-deriving the offsets** (until then the app silently uses ffprobe, which is correct but slower).
* **Ownership:** all native resources live and die on the probing thread inside `ProbeBlocking`. `AVDictionary` options → `av_dict_free` in `finally`. `avformat_open_input` failure → libav already freed the context and nulled the pointer (demux.c `fail:`), nothing to free. Success → `FormatContextHandle` (SafeHandle) → `avformat_close_input(&p)`. The interrupt block is native memory in `InterruptStateHandle`, disposed after the context. No pointer leaves `Media/Native`.
* **Interruption:** `AVIOInterruptCB` is installed before `avformat_open_input`; its `[UnmanagedCallersOnly]` callback reads a cancel flag and a Stopwatch deadline from native memory (no delegate, no GCHandle). Measured: 300 random-delay cancellations, worst completion 1–5 ms; a 1-tick budget aborts in < 15 ms.
* **Known difference:** non-ASCII tag VALUES differ — the ffprobe path decodes stdout with the console OEM code page (mojibake), libav returns real UTF-8. No consumer reads such a tag.
* **Measured on Windows (2026-10-03):** cold (fresh process, first probe) 20.1 ms native vs 40.0 ms ffprobe (2 s clip), 28.1 vs 47.8 ms (1080p 8.6 s clip); warm 0.84 vs 28.9 ms and 8.5 vs 36.8 ms (medians). 1000 valid + 500 invalid + 300 cancelled probes: private bytes flat (47–51 MB, no trend), handles 320 → 321, threads 19 → 19, sources not locked.
* **Baseline MediaPipelineChecks failures (pre-existing, NOT caused by LIBAVPROBE, out of scope for this stage):** on the 2026-10-03 Windows run, 5 checks failed identically with the native probe ON and with it OFF (`FVS_MEDIA_PROBE=ffprobe`, `--skip-libav`): (1) "Actual mpv preview audio matches linear Wizard/export levels" — A task was canceled; (2) "GPU: complete Main export keeps intro and speed changes in VRAM", (3) "GPU: complete Merger scales and joins multiple clips in VRAM", (4) "GPU: size-locked NVENC export probes complexity…" — resident graph fell back (`Impossible to convert between the formats supported by the filter 'Parsed_scale_cuda_…' and 'auto_scale_0'`); (5) "A/V sync drift: cut and speed seams…" — beep 1 at +10.98 ms (budget 5 ms). All three `LIBAV:` checks pass. **Resolved 2026-10-11:** (2)–(4) by CUDATAG_01 and MERGESCRIPT_01 (FFM-HWENC); (5) was really beep 5 (+8.7 ms on the 0.5x seam; beep 1 is inside its 12 ms allowance and the message named the wrong beep) — fixed by AVSYNC_02 (FFM-TEMPO) and AVSYNC_03 (02 AUD-MASTERING), and the check now names the beep that broke its own budget.
* **LIBAVPROBE_04 — the resource-growth test runs alone.** `LibAvMetadataProbeTests` is in a collection with `DisableParallelization = true`: its check reads process-wide private bytes and handles, and on 2026-11-13 a test running beside it added +375 MB / +133 handles in the last block (probes were flat for the first 240 of 300 pairs), failing the gate. The 32 MB / 50-handle budgets are unchanged.
* **Native roadmap (order is deliberate):** 1. metadata probe (this section, done) → 2. single-frame decode (§14 FFM-LIBAVFRAME, done) → 3. thumbnail batching → 4. waveform/peaks → 5. `FramePtsProbe` LAST (its PTS/VFR semantics are the most timing-sensitive).
* **Out of scope (still subprocess by design):** final encodes (`ProcessWorker`, `MergerWorker`), `AudioLoudnessProbe`, `HudAutoDetector`, hardware/capability probes, `AudioTempoFilterBuilder` capability probe, `UpgradeInstallWorker` ffprobe version check, Gemini proxy encode, VoiceOver WAV trim/remux. Not yet migrated: thumbnail strips/filmstrips (batching), waveforms, `CornerMemeOverlayPresenter` frame sequences, `FramePtsProbe` (last). Single-frame decode and Gemini still extraction: §14.

---

## 14. In-Process Single-Frame Decode (libav)  {#FFM-LIBAVFRAME}
* **FRAMECANCELISO_01 (2026-11-20):** `LibAvFrameDecodeTests.RapidCancellationIsBoundedAndLeavesNoLock` copies its selected source to a unique file under the Core suite work directory before its 150 cancellation attempts. The final FileShare.None assertion checks only the decoder's own input, not a shared library asset another reader can legitimately hold. The 3-second budget and exclusive-open assertion are unchanged.

* **Scope — "decode ONE video frame at T", nothing else.** Call-site inventory (2026-10-04): (1) `MemeThumbnailCache` video thumbnail `-ss {0.5|0} -i f -frames:v 1 -vf scale=160:-2 → PNG pipe` — **migrated** (LIBAVFRAME_04); (2) `GeminiTrackingService.ExtractStillAsync` `-ss T -i f -frames:v 1 -q:v 2 → .jpg` — **migrated** (LIBAVFRAME_05); (3) `ProcessWorker` export thumbnail `-ss T -i finalOutput -vframes 1 -q:v 2` — a genuine single frame but **left on the subprocess**: it is a step of the export job (PROCGATE_02 cancellation ladder, `CompletionWarning`, `_currentProcess`), and export work is out of scope for this stage. Not single-frame (multi-frame or filter-graph outputs, deliberately untouched): `ThumbnailStripGenerator`/`FilmstripPrewarm`/Merger lanes (`-frames:v 1` of a tiled/hstack graph), Music Wizard waveform picture, `WaveformGenerator`/`WaveformPeaks`, `CornerMemeOverlayPresenter` (frame sequence), `HudAutoDetector`, `HardwareScanner` encoder probes, `MergerWorker` thumbnail (inside the encode graph), `FramePtsProbe`.
* **LIBAVFRAME_03 — one router.** `VideoFrameGrabber.GrabAsync(ffmpegPath, file, VideoFrameRequest, timeout, fromNative, subprocess, token)`. The caller passes its converter and its UNCHANGED subprocess code. Fallback — the FFM-LIBAVPROBE policy: native `Unavailable` → subprocess (no fault; loader logs once); native `MediaError`, or an unexpected managed exception in the native path or the converter → subprocess ONCE with the remaining budget, `Faults.Recoverable("LIBAV-FRAME-FALLBACK")`; native `NoFrame` (no frame at/after T, or no video stream — ffmpeg also outputs nothing) → terminal null, no subprocess; cancellation → re-thrown, never a fault, never a fallback; native timeout → `OperationCanceledException`; the subprocess never falls back to native. `FVS_FRAME_DECODE=ffmpeg|native` (or `VideoFrameBackend`) forces one path for parity measurement.
* **LIBAVFRAME_01 — what "the frame at T" means (mirrors fftools at 1e5c65f539).** `T` is parsed from the SAME `-ss` text the subprocess gets (`FfmpegTime`, av_parse_time: ≤ 6 fractional digits, truncated). Open = the shared `LibAvMediaBackend.OpenInputBlocking` (scan_all_pmts=1, interrupt callback, find_stream_info). Seek: `ts = T + ic->start_time`; if the demuxer lacks `AVFMT_SEEK_TO_PTS` and any stream has `video_delay`, seek `3·AV_TIME_BASE/23` earlier; `avformat_seek_file(ic, -1, INT64_MIN, ts, ts, 0)`; a failed seek is ignored (ffmpeg warns and continues). Stream: ffmpeg's `map_auto_video` score `w·h + 1e8·NEW_PACKETS + 5e6·DEFAULT`, attached pictures 1; all other streams `AVDISCARD_ALL`. Decoder: `avcodec_find_decoder(codec_id)`, `threads=auto`, `pkt_timebase=stream tb`, opened after the seek and flushed. **Selection:** ffmpeg shifts packets by `av_rescale_q(-ts, 1/1e6, tb)` (round half away from zero) and its input trim (start 0) keeps the FIRST frame whose shifted pts ≥ 0, pts = `best_effort_timestamp`. Native: the first decoded frame with `best_effort_timestamp + offset ≥ 0`. Decoded timestamps and time_base only; nominal fps is never used. EOF first → `NoFrame`.
* **Orientation + scaling.** Frame `DISPLAYMATRIX` side data → ffmpeg's autorotate choice (transpose clock / cclock / cclock_flip / clock_flip, hflip+vflip, lone vflip); any other angle (ffmpeg's `rotate` filter) → `MediaError` → subprocess. Output size from the ORIENTED size, `scale=W:-2` = `av_rescale(W, h, 2w)·2`. ONE `sws_scale_frame` (dynamic mode, swscale defaults = bicubic, `threads=auto`, frame colour properties; interlaced flag cleared and chroma location reset exactly as vf_scale's defaults) from the decoded format straight to **BGRA at the target size** — an 8K source never becomes an 8K managed buffer. 90° transposes are applied to the small BGRA result in managed code (`FrameOrientation.Apply`, vf_transpose's pixel map). Output contract `DecodedVideoFrame`: managed BGRA (alpha 255), width, height, stride, decoded timestamp. No pointer, no UI type.
* **Not reproduced → subprocess:** attached-picture streams, container cropping (`AV_PKT_DATA_FRAME_CROPPING`), non-90° rotation, frames without any timestamp. Not handled: MPEG-TS wrap/discontinuity correction.
* **Callers.** `MemeThumbnailCache` (LIBAVFRAME_04): 0.5 s then 0 retry, 160 px wide, even height, null on failure, own 10 s timeout → null, caller cancellation re-thrown, cache keys and the 3-lane `SemaphoreSlim` unchanged (the native decode runs INSIDE a lane, on the pool; cache storage and bitmap ownership: `04` UI-MEMESELECT CACHEBOUND_02). BGRA → `new Bitmap(Bgra8888, Opaque, ptr, size, 96 dpi, stride)` (copies). `GeminiTrackingService` (LIBAVFRAME_05): timestamps, `cand_f*_{guid}.jpg` names, 10 s budget, "no frame → no file" unchanged; full-size BGRA → SkiaSharp JPEG quality 95 (ffmpeg `-q:v 2` equivalent within the parity tolerance).
* **LIBAVFRAME_02 — loading.** NOT a second loader: `LibAvLibrary.TryEnsureFrameTierLoaded` runs after the metadata tier, loads `swscale-9.dll` (imports avutil-60 only) by absolute path from the SAME directory and binds the 24 frame-tier entry points (`LibAvFrame.Imports`, all present in the bundled export tables) against the module handles already held. Guard: swscale major.minor 9.0. Latched separately: a missing or mismatched swscale disables frame decoding only, never metadata.
* **ABI (compiled from the 1e5c65f539 headers with x86_64-w64-mingw32-gcc).** New offsets: `AVFormatContext.iformat` 8, `.start_time` 96; `AVInputFormat.flags` 16; `AVStream.disposition` 64, `.discard` 68, `.event_flags` 200; `AVCodecParameters.codec_id` 4, `.coded_side_data` 32, `.nb_coded_side_data` 40, `.video_delay` 120; `AVPacket` (104 B) `pts` 8, `dts` 16, `data` 24, `size` 32, `stream_index` 36; `AVFrame` (416 B) `data` 0, `linesize` 64, `extended_data` 96, `width` 104, `height` 108, `format` 116, `pts` 136, `time_base` 152, `flags` 276, colour fields 280–296, `best_effort_timestamp` 304, `duration` 408; `AVFrameSideData` type 0 / data 8 / size 16; `AVPacketSideData` data 0 / size 8 / type 16. Constants: `AV_PIX_FMT_BGRA` 28, `AV_FRAME_DATA_DISPLAYMATRIX` 6, `AV_PKT_DATA_FRAME_CROPPING` 36, `AVERROR(EAGAIN)` −11, `AVERROR_EOF`, `AVFMT_SEEK_TO_PTS` 0x4000000, `AVDISCARD_ALL` 48. Extra guards on every decode: fresh `AVFrame`/`AVPacket` must equal libav's documented defaults (extended_data == data, NOPTS timestamps, {0,1} rationals, UNSPECIFIED colour), `iformat` non-null, every `AVStream.discard` = DEFAULT before it is written. A failed guard disables native libav for the process (both tiers).
* **Ownership.** All on one pool thread inside `DecodeBlocking`, released in reverse order: `SwsContextHandle` (sws_free_context) → dst/decoded `FrameHandle` (av_frame_free) → `PacketHandle` (av_packet_free) → `CodecContextHandle` (avcodec_free_context) → `FormatContextHandle` (avformat_close_input) → token registration → `InterruptStateHandle` (last). Decoder options dictionary → `av_dict_free` in `finally`. Each handle is created only from a non-NULL pointer. Pixels are copied to a managed array before release.
* **Cancellation.** The LIBAVPROBE interrupt block covers open/read; the token and the deadline are also checked between packets, between decoded frames and before the swscale pass.
* **Parity tolerance.** Frame SELECTION is compared exactly (frame-number "counter" fixtures: lossless H.264 with B-frames, 29.97 fps MKV, MJPEG MOV, rotated 90/180/270+hflip, Unicode path). Pixels: thumbnails vs the PNG subprocess — dimensions exact, MAE ≤ 2.5, PSNR ≥ 35 dB (same swscale scaler and matrix; only the packed writer rgb24 vs bgra, and transpose-before vs after-scale for rotated input, differ); full-size still vs ffmpeg's same frame as lossless PNG — the same tolerance; ffmpeg's `-q:v 2` JPEG is compared for dimensions and its MAE only reported, because ffmpeg writes BT.709-tagged sources as BT.709 YCbCr inside a JFIF file that decoders read as BT.601 (measured MAE ≈ 8.5 on saturated BT.709 test content, ≤ 2 on the repository memes) — the native still is the colour-correct one. Byte equality of PNG/JPEG files is never required. The swscale destination is rgb24 (ffmpeg's png format), widened to BGRA in managed code: a direct BGRA destination measured MAE 2.9–3.9 at 12–24× downscales on the first Windows run.
* **Measured on Windows (2026-10-04, after the rgb24 fix):** selection identical to ffmpeg at every tested timestamp (B-frame MP4, 29.97 fps MKV, MJPEG MOV, rotated 90/180/270+hflip, Unicode path); repository-meme thumbnails pixel-identical to the PNG subprocess (MAE 0.000, 24/24). Stress (500 decodes/seeks + 200 invalid + 200 cancels): private bytes 139.6 → 144.7 → 148.3 → 148.4 → 153.5 → 153.7 MB (step-wise, plateauing; the previous run of the same check went 145.8 → 111.2 → 148.4 → 151.0 → 152.0 → 149.8 MB, so the longer soak below was required for sign-off), handles 341 → 342, threads 20 → 22 (pool), worst cancel 36 ms, sources not locked. Benchmark median (p95), native vs ffmpeg: cold thumb 320x240 30.9 (31.7) vs 42.3 (43.1) ms; cold thumb 1080p 65.6 (66.6) vs 77.2 (78.7) ms; warm thumb 1080p 28.4 (33.1) vs 72.8 (74.3) ms; warm full-size still 1080p 27.1 (27.9) vs 80.0 (80.7) ms; random-timestamp thumb 1080p 35.9 (44.6) vs 79.1 (88.1) ms (1.2–3.0× faster). Totals: Core.Tests 737/737, App.Tests 195/195, FvsVerify.Tests 10/10, MediaPipelineChecks --libav-only all pass, dev_build.cmd (NativeAOT) passes.
* **Stage 2 (single-frame decode): COMPLETE.** The final Windows rerun passed the user-approved rule locked on 2026-10-04 in `tests/MediaPipelineChecks/Program.cs`; sign-off recorded 2026-10-07. Evidence (2026-10-07 run; the logs are not kept in the repository): soak.log 49/49 samples PASS, soak-summary.log exit 0, summary.log all six validation steps exit 0. A rerun writes to `logs\DecoderSoak_Results\` (TESTOUT_01). The final soak performed 9,900 native decodes (9,266 frames, 634 past-end NoFrame), 1,230 invalid-input attempts and 1,230 cancellation attempts (546 cancelled, worst 55 ms), with forced full managed GC before each measurement. Native heap bytes in use: Theil–Sen slope over rounds 1–48 **−4.4 KB per 1,000 decodes** (limit < 256), final minus baseline **−706 KB** (limit < 16 MB). Handles **320 → 313** (growth < 20), threads **19 → 15** (growth < 12); all **11 source files** reopened with FileShare.None. Cancellation completed below 3 s; decode-result and invalid-input backend checks passed.
* **Locked leak-safety interpretation and history.** Earlier soaks failed private-memory trend rules; the per-path diagnostic (`soak-diag.log`) found stable heap bytes actually in use, consistent with reusable heap retention/fragmentation. With user approval, the final rule judges native heap bytes in use, handle/thread stability, source-file unlock and cancellation/resource cleanup. Private memory, working set, GC-committed memory and heap-committed memory are reporting only. The final rerun used that locked rule unchanged and passed; this is evidence of no leak trend under the tested workload, not proof against every possible native leak. Thumbnail batching remains the next stage and has not started.

---

## 15. AI Live Commentary Captions Burn-In (`AICAPTION_EXPORT_01`)  {#FFM-CAPTIONS}
Governs export filtergraph subtitle integration in `ProcessWorker.cs`, `MergerWorker.cs`, and preview playback in `MpvWrapper.cs` / `MpvIpcClient.cs`.
* **Export Filtergraph Subtitle Burn-In:**
  When a `CaptionTrack` with lines is present on an export job:
  * In single-clip exports (`ProcessWorker`), source-time caption lines are mapped through `OutputTimeline.Create(actualExtractEndMs - actualExtractStartMs, SpeedSegments, SpeedFactor, actualExtractStartMs, cuts)` and offset by `introDurationSec`, matching speed ramps, action freezes, cuts, and the leading thumbnail still.
  * In multi-clip merges (`MergerWorker`), captions are mapped to composite timeline output seconds (accounting cleanly for inline meme splices without double-shifting and clipping captions at inline meme boundaries), pass portrait `hudRects` when configured, and offset by `_outputIntroSec`.
  * The resulting `.ass` script is written to a temporary job file (`captions.ass` / `captions_merge.ass`).
  * Windows paths with drive colons and backslashes are sanitized: backslashes become forward slashes and colons are escaped (`C\:/path/to/captions.ass`).
  * The subtitle burn-in is appended to the video chain before encoding: `${vOutputFinal}subtitles=filename='${escapedAssPath}'[v_subtitled]`.
* **The captions actually reach the export (`AICAPTION_EXPORT_02`, 2026-10-16):** `ExportPayload.CaptionTrack` carries the accepted track (`MainWindow.Export` fills it from `MainViewModel.CaptionTrack`) and `MainMediaController.ApplyPayload` sets `ProcessWorker.CaptionTrack`. Before this the payload had no caption slot, the worker property was never assigned, and EVERY export came out without the captions the editor preview showed. The editor logs how many caption lines it handed back; the export logs "Burn-in captions track (N line(s))".
* **HUD clearance and meme splices (`AICAPTION_LAYOUT_02`, `AICAPTION_MEMESHIFT_01`):** portrait exports pass `MobileFilterBuilder.HudCanvasRects(mobileCoords, ShowTeammates, ShowSpectating)` — the user's own Crop Tool HUD pieces in finished 1080x1920 pixels (overlay x/y as stored, size = 1080p crop × scale) — so captions stay off health, shield, stamina and hotbar (`01` TL-CAPTIONS). The burn-in runs on the FINISHED stream, after memes are spliced in, so every caption is shifted by the memes cut in before it (`CaptionAssWriter.ShiftForSplices`; a caption running into a meme ends where the meme starts). Corner (overlay) memes do not shift time.
* **Look, size, placement and Hebrew reach the export unchanged (`CAPTIONLOOK_01`, `CAPTIONSIZE_01`, `CAPTIONPLACE_01`, `CAPTIONRTL_01`):** they live on the `CaptionTrack` and are written into the same `.ass` the preview loads (`01` TL-CAPTIONS), so the burn-in and the preview match. Hebrew relies on libass's bidi support (FriBidi, a required libass dependency, present in the bundled FFmpeg and libmpv).
* **One canvas (`CAPTIONCANVAS_01`):** both workers and the editor preview size the `.ass` with `CaptionAssWriter.ExportCanvas` (`01` TL-CAPTIONS).
* **Libmpv Live Preview Parity:**
  `MpvIpcClient.AddSubtitlesAsync` loads the identical `.ass` file dynamically using mpv's `sub-add "<path>" select` command, and clear tracks via `sub-remove`, ensuring pixel and timing parity between live preview and rendered deliverable. `sub-remove` without an id removes only the SELECTED track, so the speed editor keeps exactly ONE caption track loaded (`AICAPTION_PREVIEWSUB_01`, `GranularSpeedEditorWindow.MountPreviewCaptions`): the track it loaded is removed before the next is added.
* **Monotonic Progress & Leak Safety:**
  The `subtitles` filter operates in-graph frame-by-frame without secondary passes, preserving strict progress monotonicity ($P(n+1) \ge P(n)$) and avoiding deprecated `zoompan` leaks.

