using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.Core.Media;

public class ProcessWorker : IDisposable
{
    private readonly ApplicationPaths _paths;

    private readonly FfmpegJobLifetime _lifetime = new("Process", "FFmpeg");

    private bool _isCanceled
    {
        get => _lifetime.WasCanceled;
        set { if (value) _lifetime.MarkCanceled(); }
    }
    private bool _finishEmitted => _lifetime.FinishEmitted;
    private string _ffmpegPath;
    private string _ffprobePath;

    public event Action<int>? ProgressUpdate;
    public event Action<int, string, int>? PhaseUpdate;
    public event Action<bool, string>? Finished;

    private const double AnalysisBandMax = 8.0;
    private const double EncodeBandMax = 96.0;

    private const double TwoPassGraphFraction = 0.60;
    private const double TwoPassAnalysisFraction = 0.75;

    private const double TwoPassSlowPass1Fraction = 0.45;

    public string LastReportedSpeed { get; private set; } = "?";
    public string LastVideoPipeline { get; private set; } = "";
    public bool UsedGpuVideoProcessing { get; private set; }

    private int _lastEmittedPct = -1;

    private void EmitProgress(int phase, string title, int pct)
    {
        pct = Math.Clamp(pct, 0, 100);
        if (pct < _lastEmittedPct) pct = _lastEmittedPct;
        _lastEmittedPct = pct;
        ProgressUpdate?.Invoke(pct);
        PhaseUpdate?.Invoke(phase, title, pct);
    }

    public string InputPath { get; set; } = "";
    public double StartTimeMs { get; set; }
    public double EndTimeMs { get; set; }
    public string OriginalResolution { get; set; } = "1920x1080";
    public bool IsMobileFormat { get; set; } = true;
    public double SpeedFactor { get; set; } = 1.0;
    public bool ShowTeammates { get; set; }
    public bool ShowSpectating { get; set; } = true;
    public HudVisibility? HudVisibility { get; set; }
    public HudVisibility EffectiveHudVisibility => HudVisibility ?? HudVisibility.FromLegacy(ShowTeammates, ShowSpectating);
    public int QualityLevel { get; set; } = 2;
    public bool EnableFades { get; set; } = true;
    public string? MemeFile { get; set; }

    public List<MemePlacement> MemePlacements { get; set; } = new();
    public string? PortraitText { get; set; }
    public JsonObject? MusicConfig { get; set; }
    public List<SpeedSegment>? SpeedSegments { get; set; }
    public CaptionTrack? CaptionTrack { get; set; }

    public List<CutRange>? Cuts { get; set; }
    public string HardwareStrategy { get; set; } = "CPU";
    public List<MusicTrack>? MusicTracks { get; set; }

    public int? AudioTrackIndex { get; set; }

    private async Task<List<MusicTrack>> WithMusicChannelsAsync(List<MusicTrack> tracks)
    {
        var known = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<MusicTrack>(tracks.Count);
        foreach (var t in tracks)
        {
            if (!known.TryGetValue(t.Path, out int ch))
            {
                ch = 2;
                try { if (File.Exists(t.Path)) { int probed = await new MediaProber(_ffprobePath, t.Path).GetAudioChannelsAsync(); if (probed > 0) ch = probed; } }
                catch (Exception ex) { CoreLogger.Swallowed(ex); }
                known[t.Path] = ch;
            }
            result.Add(t with { Channels = ch });
        }
        return result;
    }
    public double? TargetMbOverride { get; set; }

    public bool ComplexityProbeRan { get; private set; }
    public double ComplexityProbeBitsPerSecond { get; private set; }
    public double ComplexityProbeScaleFactor { get; private set; } = 1.0;
    public string? LastComplexityProbeCommandLine { get; private set; }
    public double ThumbnailPosMs { get; set; }
    public double IntroStillSec { get; set; }

    private ExportTiming _exportTiming = new(60, 1, 0, null, null);
    public double? IntroAbsTimeMs { get; set; }

    public bool MemeAtStart { get; set; }
    public bool KeepMusicDuringMeme { get; set; }

    public bool MusicLeadFadeIn { get; set; } = true;

    public bool MusicTailFadeOut { get; set; } = true;

    public string? VoiceOverWavPath { get; set; }
    public double VoiceOverStartSec { get; set; } 
    public List<VoiceOverTake>? VoiceOverTakes { get; set; }
    public bool AutoSpikeFlattening { get; set; } = true;

    public double? GameplayLoudnessLufs { get; set; }
    public double? FreezeVideoLufs { get; set; }

    public string? AudioPreviewOutputPath { get; set; }

    internal static string StoppedLogLine(string? audioPreviewOutputPath) => string.IsNullOrEmpty(audioPreviewOutputPath)
        ? "Export cancelled."
        : "Preview sound render stopped; no export was running in it.";

    public AudioPreviewMap? AudioPreviewMap { get; private set; }

    public bool VoiceOverDuckAudio { get; set; }

    public bool VoiceOverProtectFromMusic { get; set; }

    public string? OutputDirectory { get; set; }

    public string? OutputBaseName { get; set; }

    public string? FailureDetail { get; private set; }

    public ExportFailure? LastFailure { get; private set; }

    private sealed class ResolvedMeme
    {
        public string Id = "meme";
        public string FilePath = "";
        public double AtSourceSecRelative;
        public double DurationSec;
        public bool IsImage;
        public bool HasAudio;
        public double? MeasuredLufs;
        public int InputIndex;
        public double CutOutputSec;
        public int SlotIndex;
        public MemeOverlayCorner Corner = MemeOverlayCorner.BottomRight;
        public MemeOverlaySize Size = MemeOverlaySize.Medium;
        public bool PlaySound = true;
        public bool IsCorner;
        public double ClipInSec;
        public double PosX = -1;
        public double PosY = -1;
        public MemeOverlayAnimation Animation = MemeOverlayAnimation.None;
        public MemeTransition Transition = MemeTransition.Cut;
        public bool MusicContinues;
        public int Channels = 2;

        public string VLabel => $"[{Id}_v]";
        public string ALabel => $"[{Id}_a]";
    }

    private static string SanitizeMemeLabel(string? raw, int index)
    {
        if (string.IsNullOrWhiteSpace(raw)) return MemePlacement.NewId(index);

        var chars = new List<char>(raw.Length);
        foreach (char c in raw)
            if (char.IsAsciiLetterOrDigit(c) || c == '_') chars.Add(c);

        if (chars.Count == 0 || char.IsAsciiDigit(chars[0])) return MemePlacement.NewId(index);
        return new string(chars.ToArray());
    }

    private static string CutSec(double seconds) =>
        Math.Max(0, seconds).ToString("F6", System.Globalization.CultureInfo.InvariantCulture);

    public ProcessWorker(ApplicationPaths? paths = null)
    {
        _paths = paths ?? ApplicationPaths.CreateDefault();
        _ffmpegPath = FreeVideoStudio.Core.Infrastructure.BinaryPathResolver.Resolve("ffmpeg.exe", "backend", "binaries");
        _ffprobePath = FreeVideoStudio.Core.Infrastructure.BinaryPathResolver.Resolve("ffprobe.exe", "backend", "binaries");
    }

    public const string CancelledMessage = "Export cancelled.";

    public bool WasCanceled => _isCanceled;

    public string? CompletionWarning { get; private set; }

    private void SetCurrentProcess(Process? proc) => _lifetime.SetCurrentProcess(proc);

    private Process? TakeCurrentProcess() => _lifetime.TakeCurrentProcess();

    private Process? PeekCurrentProcess() => _lifetime.PeekCurrentProcess();

    private void BeginCooperativeShutdown(Process? proc, string logTag, bool attemptQuitCommand)
        => _lifetime.BeginCooperativeShutdown(proc, attemptQuitCommand);

    private Task AwaitActiveShutdownAsync() => _lifetime.AwaitActiveShutdownAsync();

    public void Cancel() => _lifetime.Cancel(
        stoppingMessage: "Cancellation requested by user. Stopping the FFmpeg process tree (cooperative quit, then hard kill).",
        idleMessage: "Export worker released on shutdown (no encode was running).");

    private static int ReadExitCodeSafely(Process proc, string logTag, int graceMs = 5000, bool attemptQuitCommand = true)
        => CooperativeShutdownGate.ReadExitCodeSafely(proc, logTag, graceMs, attemptQuitCommand);

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        UsedGpuVideoProcessing = false;

        var earlierAttempts = new List<ExportFailure>();
        int attemptCounter = 0;

        CancellationTokenRegistration cancelMirror = default;

        try
        {
            if (cancellationToken.CanBeCanceled)
            {
                cancelMirror = cancellationToken.Register(() => _isCanceled = true);
            }
            var pipelineStopwatch = System.Diagnostics.Stopwatch.StartNew();
            var encoderMgr = await Task.Run(() => new EncoderManager(HardwareStrategy, _ffmpegPath), cancellationToken).ConfigureAwait(false);
            await AudioTempoFilterBuilder.EnsureProbedAsync(_ffmpegPath).ConfigureAwait(false);
            if (encoderMgr.EncoderPreflightError != null)
            {
                LastFailure = new ExportFailure
                {
                    Category = ExportFailureCategory.MissingEncoder,
                    Stage = ExportStage.Preflight,
                    Attempt = new ExportAttemptIdentity { AttemptIndex = 1, Operation = "EncoderPreflight", Encoder = HardwareStrategy, Description = $"Hardware encoder preflight ({HardwareStrategy})" },
                    Summary = "The requested video encoder is not available on this system.",
                    SpecificCause = encoderMgr.EncoderPreflightError,
                    DiagnosticLines = [encoderMgr.EncoderPreflightError]
                };
                FailureDetail = LastFailure.FormatDiagnosticReport();
                EmitFinished(false, LastFailure.Summary);
                return;
            }

            string jobId = Guid.NewGuid().ToString("N")[..8];
            string tempJobDir = Path.Combine(_paths.TempDirectory, $"fvs_job_{jobId}");
            Directory.CreateDirectory(tempJobDir);

            CoreLogger.Info("Process", $"Input Video: {Path.GetFileName(InputPath)}");
            CoreLogger.Info("Process", $"Input Path: {InputPath}");
            CoreLogger.Info("Process", $"Start Time: {StartTimeMs} ms, End Time: {EndTimeMs} ms");
            CoreLogger.Info("Process", $"Base Speed Factor: {SpeedFactor}");
            CoreLogger.Info("Process", $"Is Mobile Format: {IsMobileFormat}, Portrait Text: {PortraitText ?? "None"}");
            CoreLogger.Info("Process", $"Target Quality: {QualityLevel}, MB Override: {TargetMbOverride?.ToString() ?? "None"}");
            CoreLogger.Info("Process", $"Thumbnail Pos: {ThumbnailPosMs} ms");

            if (SpeedSegments != null && SpeedSegments.Count > 0)
            {
                foreach (var seg in SpeedSegments)
                {
                    CoreLogger.Info("Process", $"Granular Speed Segment: {seg.Speed}x from {seg.StartMs}ms to {seg.EndMs}ms");
                }
            }

            if (MusicTracks != null && MusicTracks.Count > 0)
            {
                foreach (var track in MusicTracks)
                {
                    CoreLogger.Info("Process", $"Music Selected: {Path.GetFileName(track.Path)} | Start Time: {track.Offset}s | Duration: {track.Duration}s");
                    CoreLogger.Info("Process", $"Music Path: {track.Path}");
                }
                if (MusicConfig != null)
                {
                    CoreLogger.Info("Process",
                        $"Music ducking flag: {MusicConfig["ducking_enabled"]?.ToString() ?? "default"}, " +
                        $"carving flag: {MusicConfig["carving_enabled"]?.ToString() ?? "default"}.");
                }
            }

            try
            {
                var prober = new MediaProber(_ffprobePath, InputPath);
                bool sourceHasAudio = await prober.HasAudioAsync();
                var sourceAudioStreams = sourceHasAudio ? await prober.GetAudioStreamsAsync() : Array.Empty<AudioStreamInfo>();
                int audioTrack = AudioTrackIndex is int pinned && sourceAudioStreams.Count > 0
                    ? Math.Clamp(pinned, 0, sourceAudioStreams.Count - 1)
                    : AudioTrackChoice.Resolve(InputPath, sourceAudioStreams);
                int sourceAudioChannels = sourceAudioStreams.Count > 0 ? sourceAudioStreams[audioTrack].Channels : 0;
                int sourceAudioKbps = await prober.GetAudioBitrateAsync();
                double sourceDuration = await prober.GetDurationAsync();
                OriginalResolution = await prober.GetResolutionStringAsync();

                VideoColorInfo sourceColor = await prober.GetVideoColorInfoAsync();
                bool canToneMap = sourceColor.IsHdr
                    && await ExportColorPolicy.HasFilterAsync(_ffmpegPath, "zscale")
                    && await ExportColorPolicy.HasFilterAsync(_ffmpegPath, "tonemap");
                string? colorChain = ExportColorPolicy.BuildConversionChain(sourceColor, canToneMap, out string colorDescription, out string? colorDegraded);
                CoreLogger.Info("COLOR", $"Source {sourceColor}. {colorDescription}");
                if (colorDegraded != null && string.IsNullOrEmpty(AudioPreviewOutputPath))
                {
                    FreeVideoStudio.Core.Abstractions.Faults.Degraded("EXPORT", colorDegraded, technicalDetail: colorDescription);
                }

                var config = new VideoConfig();
                var (keepHighestRes, targetMb, qualityLevel) = config.GetQualitySettings(QualityLevel, TargetMbOverride);

                string targetFps = "60";

                string? textPngPath = null;
                if (!string.IsNullOrEmpty(PortraitText))
                {
                    textPngPath = Path.Combine(tempJobDir, "portrait_text.png");
                    try
                    {
                        TextOverlayGenerator.GeneratePng(PortraitText, textPngPath);
                    }
                    catch (Exception ex)
                    {
                        textPngPath = null;
                        CoreLogger.Fail("Process", $"Failed to generate text PNG: {ex.Message}");
                    }
                }

                double maxPadSec = 1.0;
                double minPadSec = 0.5;

                double availStartSec = StartTimeMs / 1000.0;
                double availEndSec = Math.Max(0, sourceDuration - (EndTimeMs / 1000.0));

                double padStartHumanSec = EnableFades ? Math.Min(maxPadSec, availStartSec / SpeedFactor) : 0;
                if (padStartHumanSec < minPadSec) padStartHumanSec = 0;
                double sourcePadStartSec = padStartHumanSec * SpeedFactor;

                double padEndHumanSec = EnableFades ? Math.Min(maxPadSec, availEndSec / SpeedFactor) : 0;
                if (padEndHumanSec < minPadSec) padEndHumanSec = 0;
                double sourcePadEndSec = padEndHumanSec * SpeedFactor;

                var memes = new List<ResolvedMeme>();
                var cornerMemes = new List<ResolvedMeme>();
                {
                    var requested = new List<(string path, double atRel, string? id, MemePlacement? placement)>();
                    if (MemePlacements != null && MemePlacements.Count > 0)
                    {
                        foreach (var p in MemePlacements)
                        {
                            if (p == null || string.IsNullOrWhiteSpace(p.FilePath)) continue;
                            requested.Add((p.FilePath, p.AtSourceSecRelative, p.Id, p));
                        }
                    }
                    else if (!string.IsNullOrEmpty(MemeFile))
                    {
                        double clipLenSec = Math.Max(0, (EndTimeMs - StartTimeMs) / 1000.0);
                        requested.Add((MemeFile, MemeAtStart ? 0.0 : clipLenSec, "meme", null));
                    }

                    var usedIds = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < requested.Count; i++)
                    {
                        var (path, atRel, rawId, placement) = requested[i];
                        if (!File.Exists(path))
                        {
                            CoreLogger.Fail("Meme",
                                $"Meme file no longer exists and was skipped: '{Path.GetFileName(path)}'.");
                            continue;
                        }

                        string id = SanitizeMemeLabel(rawId, i);
                        while (!usedIds.Add(id)) id += "_d";

                        var m = new ResolvedMeme
                        {
                            Id = id,
                            FilePath = path,
                            AtSourceSecRelative = atRel,
                            IsCorner = placement?.IsCornerOverlay ?? false,
                            Corner = placement?.Corner ?? MemeOverlayCorner.BottomRight,
                            Size = placement?.Size ?? MemeOverlaySize.Medium,
                            PlaySound = placement?.PlaySound ?? true,
                            ClipInSec = Math.Max(0, placement?.ClipInSec ?? 0),
                            PosX = placement?.PosX ?? -1,
                            PosY = placement?.PosY ?? -1,
                            Animation = placement?.Animation ?? MemeOverlayAnimation.None,
                            Transition = placement?.Transition ?? MemeTransition.Cut,
                            MusicContinues = placement?.MusicContinues ?? (KeepMusicDuringMeme || MemePlacement.DefaultMusicContinues(path)),
                        };

                        string memeExt = Path.GetExtension(path).ToLowerInvariant();
                        m.IsImage = memeExt is ".png" or ".jpg" or ".jpeg";

                        var memeProber = new MediaProber(_ffprobePath, path);
                        if (!m.IsImage)
                        {
                            m.DurationSec = await memeProber.GetDurationAsync();
                            if (m.DurationSec <= 0.0) m.IsImage = true;
                            else m.HasAudio = await memeProber.HasAudioAsync();
                            if (m.HasAudio) m.Channels = await memeProber.GetAudioChannelsAsync();
                        }

                        if (m.IsImage)
                        {
                            m.ClipInSec = 0;
                            m.DurationSec = placement != null && placement.DurationSec > 0.01
                                ? Math.Clamp(placement.DurationSec, MemePlacement.MinStillDurationSec, MemePlacement.MaxStillDurationSec)
                                : MemePlacement.StillImageDurationSec;
                        }
                        else
                        {
                            double fileSec = m.DurationSec;
                            m.ClipInSec = Math.Clamp(m.ClipInSec, 0, Math.Max(0, fileSec - MemePlacement.MinClipDurationSec));
                            double want = placement != null && placement.DurationSec > 0.01 ? placement.DurationSec : fileSec;
                            m.DurationSec = Math.Max(Math.Min(MemePlacement.MinClipDurationSec, fileSec), Math.Min(want, fileSec - m.ClipInSec));
                        }

                        if (!m.PlaySound) m.HasAudio = false;

                        if (m.HasAudio && !m.IsImage)
                        {
                            m.MeasuredLufs = await MemeLoudness.MeasureLufsAsync(_ffmpegPath, path, cancellationToken).ConfigureAwait(false);
                        }

                        if (m.IsCorner) cornerMemes.Add(m);
                        else memes.Add(m);
                    }

                    if (memes.Count == 0)
                    {
                        MemeFile = null;
                    }
                    else
                    {
                        double clipLenSec = Math.Max(0, (EndTimeMs - StartTimeMs) / 1000.0);
                        bool aMemeEndsTheVideo = memes.Any(m => m.AtSourceSecRelative >= clipLenSec - 0.001);
                        if (aMemeEndsTheVideo)
                        {
                            padEndHumanSec = 0;
                            sourcePadEndSec = 0;
                        }
                        else
                        {
                            CoreLogger.Info("Meme",
                                "Every meme lands inside the clip, so the gameplay still ends the video — " +
                                "its closing fade pad is kept.");
                        }
                    }
                }

                double memeTotalDuration = 0;
                foreach (var m in memes) memeTotalDuration += m.DurationSec;

                double actualExtractStartMs = StartTimeMs - (sourcePadStartSec * 1000.0);
                double actualExtractEndMs = EndTimeMs + (sourcePadEndSec * 1000.0);

                var coreFilters = new List<string>();
                string baseAudioLabel = AudioTrackChoice.FilterInput(0, audioTrack, sourceAudioStreams.Count);
                if (sourceHasAudio)
                {
                    baseAudioLabel = AudioLayout.Input(baseAudioLabel, sourceAudioChannels, "[a_src_layout]", out string? layoutFilter);
                    if (layoutFilter != null) coreFilters.Add(layoutFilter);
                    CoreLogger.Info("Audio", $"{AudioLayout.Tag}: track {audioTrack + 1} of {sourceAudioStreams.Count}, {AudioLayout.Describe(sourceAudioChannels)}.");
                }

                string granularFilters = "";
                string gV = "", gVHud = "", gA = "";
                double gDur = (actualExtractEndMs - actualExtractStartMs) / 1000.0 / SpeedFactor;
                Func<double, double>? granularTimeMapper = null;

                var exportCuts = CutRange.ToClipRelative(Cuts, actualExtractStartMs);
                bool hasCuts = exportCuts.Count > 0;

                if ((SpeedSegments != null && SpeedSegments.Count > 0) || hasCuts)
                {
                    var (filterGraph, vLabel, hudLabel, aLabel, finalDur, timeMapper) = GranularSpeedBuilder.Build(
                        actualExtractEndMs - actualExtractStartMs,
                        SpeedSegments,
                        SpeedFactor,
                        actualExtractStartMs,
                        "[0:v]",
                        sourceHasAudio ? baseAudioLabel : null,
                        targetFps,
                        needHudBranch: IsMobileFormat,
                        cuts: exportCuts,
                        freezeVideoLufs: FreezeVideoLufs);
                    granularFilters = filterGraph;
                    gV = vLabel;
                    gVHud = hudLabel;
                    gA = aLabel;
                    gDur = finalDur;
                    granularTimeMapper = timeMapper;
                }

                double introDurationSec = Math.Max(0, IntroStillSec);
                double budgetDurationSec = gDur + introDurationSec + memeTotalDuration;

                int audioKbps = MediaProber.ChooseAudioBitrate(sourceAudioKbps, budgetDurationSec, targetMb);
                int? videoBitrateKbps;
                if (keepHighestRes && qualityLevel >= 20 && !targetMb.HasValue)
                {
                    videoBitrateKbps = null;
                }
                else
                {
                    string outputRes = IsMobileFormat ? "1080x1920" : OriginalResolution;
                    videoBitrateKbps = MediaProber.CalculateVideoBitrate(
                        budgetDurationSec, audioKbps, targetMb, keepHighestRes, qualityLevel, outputRes, targetFps);
                }

                if (targetMb.HasValue && videoBitrateKbps.HasValue
                    && HardwareStrategy != "CPU"
                    && budgetDurationSec >= 8.0
                    && encoderMgr.GetInitialEncoder(useCuda: true) == "h264_nvenc")
                {
                    double naiveKbps = videoBitrateKbps.Value;
                    string probeResolution = IsMobileFormat ? "1080x1920" : OriginalResolution;
                    double? appetiteBps = await RunNvencComplexityProbeAsync(
                        actualExtractStartMs, actualExtractEndMs, probeResolution, targetFps,
                        cancellationToken);

                    if (appetiteBps.HasValue && appetiteBps.Value > 0)
                    {
                        ComplexityProbeRan = true;
                        ComplexityProbeBitsPerSecond = appetiteBps.Value;

                        double budgetBps = naiveKbps * 1000.0;
                        double appetiteRatio = appetiteBps.Value / budgetBps;
                        double overheadMargin = 0.004;
                        double starveTail = appetiteRatio > 1.0
                            ? Math.Min(0.004, 0.002 * (appetiteRatio - 1.0))
                            : 0.0;
                        ComplexityProbeScaleFactor = 1.0 - overheadMargin - starveTail;

                        videoBitrateKbps = Math.Max(
                            300, (int)Math.Round(naiveKbps * ComplexityProbeScaleFactor));

                        CoreLogger.Info("FFmpeg",
                            $"PROBE_01 complexity probe: appetite {appetiteBps.Value / 1e6:F2} Mbps vs " +
                            $"{budgetBps / 1e6:F2} Mbps budget (ratio {appetiteRatio:F2}x) — scaling -b:v/-maxrate " +
                            $"{naiveKbps} -> {videoBitrateKbps} kbps (x{ComplexityProbeScaleFactor:F4}) to land on " +
                            $"{targetMb.Value:F1} MB first attempt.");
                    }
                }

                var musicTracks = MusicTracks != null ? new List<MusicTrack>(MusicTracks) : new List<MusicTrack>();
                if (musicTracks.Count > 0 && (padStartHumanSec > 0 || padEndHumanSec > 0))
                {
                    double firstBefore = musicTracks[0].TimelineStartDelay;
                    musicTracks = MusicPadAlignment.Align(musicTracks, padStartHumanSec, padEndHumanSec, gDur, MusicLeadFadeIn, MusicTailFadeOut);
                    CoreLogger.Info("Audio",
                        $"Music aligned to the preview: fade-in pad {padStartHumanSec:F3}s, fade-out pad {padEndHumanSec:F3}s; " +
                        $"first track starts at {musicTracks[0].TimelineStartDelay:F3}s of the body (was {firstBefore:F3}s from MARK START).");
                }
                musicTracks = await WithMusicChannelsAsync(musicTracks).ConfigureAwait(false);
                if (musicTracks.Count == 0 && MusicConfig != null)
                {
                    string? mPath = MusicConfig["path"]?.ToString();
                    if (!string.IsNullOrEmpty(mPath))
                    {
                        double mOffset = (double)(MusicConfig["file_offset_sec"]?.GetValue<double>() ?? 0);
                        musicTracks.Add(new MusicTrack(mPath, mOffset, gDur));
                    }
                }

                bool mixMusicAfterMeme = memes.Any(m => m.MusicContinues) && memeTotalDuration > 0 && musicTracks.Count > 0;

                int? introInputIndex = introDurationSec > 0.001 ? 1 + musicTracks.Count : null;
                string? textInputLabel = textPngPath != null
                    ? $"[{1 + musicTracks.Count + (introInputIndex.HasValue ? 1 : 0)}:v]"
                    : null;

                int memeInputBase = 1 + musicTracks.Count + (introInputIndex.HasValue ? 1 : 0) + (textPngPath != null ? 1 : 0);
                for (int i = 0; i < memes.Count; i++) memes[i].InputIndex = memeInputBase + i;
                for (int i = 0; i < cornerMemes.Count; i++) cornerMemes[i].InputIndex = memeInputBase + memes.Count + i;

                double renderDurationSec = gDur + introDurationSec;

                double fpsValue = double.TryParse(targetFps, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double parsedFps) && parsedFps > 0
                    ? parsedFps
                    : 60.0;

                foreach (var m in memes)
                {
                    double absSourceSec = StartTimeMs / 1000.0 + m.AtSourceSecRelative;
                    double bodyOutSec = granularTimeMapper != null
                        ? granularTimeMapper(absSourceSec)
                        : (absSourceSec - actualExtractStartMs / 1000.0) / SpeedFactor;

                    if (m.AtSourceSecRelative <= 0.0005) bodyOutSec = 0;

                    double cut = Math.Clamp(introDurationSec + bodyOutSec, introDurationSec, renderDurationSec);
                    m.CutOutputSec = Math.Clamp(Math.Round(cut * fpsValue) / fpsValue, 0, renderDurationSec);
                }
                memes.Sort((a, b) => a.CutOutputSec.CompareTo(b.CutOutputSec));

                const double MinPieceSec = 0.05;
                var memeCuts = new List<double>();
                {
                    var trailing = new List<ResolvedMeme>();
                    foreach (var m in memes)
                    {
                        if (m.CutOutputSec >= renderDurationSec - MinPieceSec)
                        {
                            m.CutOutputSec = renderDurationSec;
                            trailing.Add(m);
                            continue;
                        }

                        if (introDurationSec <= 0.001 && m.CutOutputSec <= MinPieceSec)
                        {
                            m.CutOutputSec = 0;
                            m.SlotIndex = 0;
                            continue;
                        }

                        if (memeCuts.Count > 0 && m.CutOutputSec - memeCuts[^1] < MinPieceSec)
                            m.CutOutputSec = memeCuts[^1];
                        else
                            memeCuts.Add(m.CutOutputSec);

                        m.SlotIndex = memeCuts.Count;
                    }
                    foreach (var m in trailing) m.SlotIndex = memeCuts.Count + 1;
                }
                int memePieceCount = memeCuts.Count + 1;

                double MemeTimeInsertedBefore(double renderedOutSec, bool landsAfter)
                {
                    double acc = 0;
                    foreach (var m in memes)
                    {
                        bool before = landsAfter
                            ? m.CutOutputSec <= renderedOutSec + 1e-9
                            : m.CutOutputSec < renderedOutSec - 1e-9;
                        if (before) acc += m.DurationSec;
                    }
                    return acc;
                }

                if (mixMusicAfterMeme)
                {
                    double windowStart = introDurationSec + (musicTracks.Count > 0 ? musicTracks[0].TimelineStartDelay : 0);
                    for (int i = 0; i < musicTracks.Count; i++)
                    {
                        double windowEnd = windowStart + musicTracks[i].Duration;
                        double shift = MemeTimeInsertedBefore(
                            introDurationSec + musicTracks[i].TimelineStartDelay, landsAfter: false);
                        bool lastTrack = i == musicTracks.Count - 1;
                        double inside = memes.Where(m => MusicPadAlignment.MemeInsideMusicWindow(m.CutOutputSec, windowStart, windowEnd, lastTrack))
                                             .Sum(m => m.DurationSec);
                        musicTracks[i] = musicTracks[i] with
                        {
                            Duration = musicTracks[i].Duration + inside,
                            TimelineStartDelay = introDurationSec + musicTracks[i].TimelineStartDelay + shift
                        };
                        windowStart = windowEnd;
                    }
                }

                {
                    long estimatedBytes = DiskSpaceGuard.EstimateOutputBytes(
                        renderDurationSec + memeTotalDuration, videoBitrateKbps, targetMb);
                    string plannedOutputDir = ResolveOutputDirectory();
                    var space = DiskSpaceGuard.Check(_paths.TempDirectory, plannedOutputDir, estimatedBytes);
                    if (!space.Ok)
                    {
                        LastFailure = new ExportFailure
                        {
                            Category = ExportFailureCategory.DiskFull,
                            Stage = ExportStage.Preflight,
                            Attempt = new ExportAttemptIdentity { AttemptIndex = 1, Operation = "DiskSpaceCheck", Description = "Target drive space check" },
                            Summary = "The drive ran out of free space or has insufficient space to export this video.",
                            SpecificCause = space.Message,
                            DiagnosticLines = space.Message != null ? [space.Message] : Array.Empty<string>()
                        };
                        FailureDetail = LastFailure.FormatDiagnosticReport();
                        EmitFinished(false, LastFailure.Summary);
                        return;
                    }
                }

                double encodeFloor = 0.0;

                double outIntro = introDurationSec;
                double bodyStart = outIntro, bodyEnd = outIntro + gDur;
                var costSpans = new List<(double s, double e, double w)>();
                if (outIntro > 0.001) costSpans.Add((0, outIntro, 0.3));
                costSpans.Add((bodyStart, bodyEnd, 1.0));
                if (SpeedSegments != null && granularTimeMapper != null)
                {
                    foreach (var seg in SpeedSegments)
                    {
                        double os, oe;
                        try { os = bodyStart + granularTimeMapper(seg.StartMs / 1000.0); oe = bodyStart + granularTimeMapper(seg.EndMs / 1000.0); }
                        catch (System.Exception swallowed10)
                        {
                            global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Swallowed(swallowed10);
                            continue;
                        }
                        os = Math.Max(bodyStart, os); oe = Math.Min(bodyEnd, oe);
                        if (oe <= os + 1e-3) continue;
                        bool freeze = seg.Speed < 0.01;
                        bool zoom = seg.ZoomW.HasValue && seg.ZoomH.HasValue;
                        double extra = zoom ? (seg.ZoomSlow ? 2.0 : 1.0) : (freeze ? -0.6 : 0.0);
                        if (Math.Abs(extra) > 1e-6) costSpans.Add((os, oe, extra));
                    }
                }
                if (memeTotalDuration > 0.001) costSpans.Add((bodyEnd, bodyEnd + memeTotalDuration, 1.0));
                double totalCostW = costSpans.Sum(sp => sp.w * (sp.e - sp.s));
                double EncodeFraction(double outSec)
                {
                    if (totalCostW <= 1e-6) return Math.Clamp(outSec / Math.Max(1e-6, bodyEnd + memeTotalDuration), 0, 1);
                    double acc = 0;
                    foreach (var sp in costSpans)
                    {
                        double hi = Math.Min(sp.e, outSec);
                        if (hi > sp.s) acc += sp.w * (hi - sp.s);
                    }
                    return Math.Clamp(acc / totalCostW, 0, 1);
                }

                double? gameplayLufs = null;
                bool memesNeedLevel = memes.Any(mm => mm.MeasuredLufs.HasValue) || cornerMemes.Any(mm => mm.MeasuredLufs.HasValue);
                if (sourceHasAudio && (AutoSpikeFlattening || memesNeedLevel))
                {
                    EmitProgress(1, "Analyzing Audio Peaks", 0);
                    var gameReading = await AudioLoudnessProbe.MeasureAsync(
                        _ffmpegPath, InputPath, cancellationToken,
                        segmentStartSec: Math.Max(0, StartTimeMs / 1000.0),
                        segmentDurationSec: Math.Max(0, (EndTimeMs - StartTimeMs) / 1000.0), audioTrack: audioTrack).ConfigureAwait(false);
                    gameplayLufs = gameReading?.IntegratedLufs ?? GameplayLoudnessLufs;
                    CoreLogger.Info("Audio", gameplayLufs.HasValue
                        ? $"Gameplay loudness {gameplayLufs:F2} LUFS ({(gameReading != null ? "measured over the export range" : "upload-time fallback")})."
                        : "Gameplay loudness unknown: no peak tamer, memes left as recorded.");
                }

                EmitProgress(2, "Encoding Video Pipeline", (int)Math.Round(encodeFloor));

                JsonObject mobileCoords = await VideoConfig.GetMobileCoordinatesAsync(_paths);

                string vOutputPad, vStabilizedPad, aPreparedPad;

                if (!string.IsNullOrEmpty(granularFilters))
                {
                    coreFilters.Add(granularFilters);
                    vStabilizedPad = gV;
                    aPreparedPad = gA;
                }
                else
                {
                    string cfrFilter = $"fps={targetFps}:start_time=0:round=near";
                    coreFilters.Add($"[0:v]setpts='PTS/{SpeedFactor.ToString("F4", CultureInfo.InvariantCulture)}',{cfrFilter}[v_stabilized]");
                    vStabilizedPad = "[v_stabilized]";

                    if (sourceHasAudio)
                    {
                        string baseAtempoSegment = AudioTempoFilterBuilder.Segment(SpeedFactor, leadingComma: true,
                            (actualExtractEndMs - actualExtractStartMs) / 1000.0);
                        coreFilters.Add($"{baseAudioLabel}aresample=48000:async=1,asetpts=PTS{baseAtempoSegment}[a_prepared_base]");
                        aPreparedPad = "[a_prepared_base]";
                    }
                    else
                    {
                        coreFilters.Add($"anullsrc=r=48000:cl=stereo,atrim=duration={gDur.ToString("F4", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS[a_prepared_base]");
                        aPreparedPad = "[a_prepared_base]";
                    }
                }

                if (colorChain != null)
                {
                    coreFilters.Add($"{vStabilizedPad}{colorChain}[v_color]");
                    vStabilizedPad = "[v_color]";
                    if (!string.IsNullOrEmpty(gVHud))
                    {
                        coreFilters.Add($"{gVHud}{colorChain}[gVHud_color]");
                        gVHud = "[gVHud_color]";
                    }
                }

                if (sourceHasAudio && AutoSpikeFlattening && PeakSafety.TamerFilter(gameplayLufs) is string tamer)
                {
                    coreFilters.Add($"{aPreparedPad}{tamer}[a_tamed]");
                    aPreparedPad = "[a_tamed]";
                    CoreLogger.Info("Audio",
                        $"PEAK TAMER ON: gameplay peaks above {PeakSafety.TamerThresholdDb(gameplayLufs!.Value):F1} dBFS " +
                        $"({PeakSafety.TamerHeadroomLu:F0} LU over its {gameplayLufs:F1} LUFS average) are compressed {PeakSafety.TamerRatio:F0}:1.");
                }
                else
                {
                    CoreLogger.Info("Audio", $"Peak tamer OFF ({(AutoSpikeFlattening ? "gameplay loudness unknown" : "switched off")}).");
                }

                var effectiveTakes = GetEffectiveVoiceOverTakes();

                string? voicePulseExpr = null;
                string? voiceMusicPulseExpr = null;
                string? narrationPulseExpr = null;
                string? narrationMusicPulseExpr = null;
                var narrationTake = GetEffectiveVoiceOverTakes().FirstOrDefault(t => t.Protects);
                var voiceDurations = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var take in effectiveTakes)
                    voiceDurations[take.Path] = await new MediaProber(_ffprobePath, take.Path).GetDurationAsync();

                if (effectiveTakes.Count > 0)
                {
                    var gameWindows = new List<DuckWindow>();
                    var musicWindows = new List<DuckWindow>();
                    var narrationWindows = new List<DuckWindow>();
                    foreach (var take in effectiveTakes)
                    {
                        double dur = voiceDurations[take.Path];
                        double voStartOutSec = granularTimeMapper != null
                            ? granularTimeMapper(take.StartSec)
                            : (take.StartSec - actualExtractStartMs / 1000.0) / SpeedFactor;
                        voStartOutSec += take.OutputOffsetSec;
                        gameWindows.AddRange(VoiceDuck.GameWindows(take, voStartOutSec, dur, VoiceOverDuckAudio));
                        musicWindows.AddRange(VoiceDuck.MusicWindows(take, voStartOutSec, dur, VoiceOverProtectFromMusic));
                        narrationWindows.AddRange(VoiceDuck.NarrationWindows(take, voStartOutSec, dur));
                    }
                    voicePulseExpr = VoiceDuck.PulseExpr(musicWindows);
                    string? gamePulseExpr = VoiceDuck.PulseExpr(gameWindows);
                    narrationPulseExpr = VoiceDuck.PulseExpr(narrationWindows);
                    narrationMusicPulseExpr = narrationPulseExpr;

                    if (sourceHasAudio && narrationPulseExpr != null && narrationTake != null)
                    {
                        coreFilters.AddRange(AudioFilterChain.NarrationProtection(aPreparedPad, narrationPulseExpr, narrationTake.Ducks ? narrationTake.GameDip!.Value : 0, narrationTake.Carve, "npg", "[a_narr_protected]"));
                        aPreparedPad = "[a_narr_protected]";
                        CoreLogger.Info("Audio", $"{VoiceDuck.ChoiceTag}: {VoiceDuck.Describe(narrationTake)}.");
                    }
                    else if (VoiceDuck.CountNarration(effectiveTakes) > 0)
                        CoreLogger.Info("Audio", $"{VoiceDuck.ChoiceTag}: game and music stay at full volume while the AI voice speaks (both boxes off).");

                    if (sourceHasAudio && gamePulseExpr != null)
                    {
                        coreFilters.AddRange(AudioFilterChain.GatedVoiceProtection(aPreparedPad, gamePulseExpr, "vpg", "[a_ducked]"));
                        aPreparedPad = "[a_ducked]";
                        int narration = VoiceDuck.CountNarration(effectiveTakes);
                        CoreLogger.Info("Audio", $"Voice protection: game bus ducked 85% and carved at 2.5 kHz during {effectiveTakes.Count - narration} voice-over take(s) only.");
                    }

                    int voBaseIndex = 1 + musicTracks.Count + (introDurationSec > 0.001 ? 1 : 0) + (textPngPath != null ? 1 : 0) + memes.Count + cornerMemes.Count;
                    var musicProtectionWindows = new List<(double Start, double End)>();
                    var narrationSplicedWindows = new List<DuckWindow>();

                    string? finalVoLabel = null;
                    if (effectiveTakes.Count > 0)
                    {
                        var voMixedLabels = new List<string>();
                        for (int t = 0; t < effectiveTakes.Count; t++)
                        {
                            var take = effectiveTakes[t];
                            int inputIdx = voBaseIndex + t;
                            double voStartOutSec = granularTimeMapper != null
                                ? granularTimeMapper(take.StartSec)
                                : (take.StartSec - actualExtractStartMs / 1000.0) / SpeedFactor;
                            voStartOutSec += take.OutputOffsetSec;
                            if (mixMusicAfterMeme)
                            {
                                var pieces = VoiceOverSplice.Place(voStartOutSec, voiceDurations[take.Path], gDur, introDurationSec,
                                    memes.Select(m => (m.CutOutputSec - introDurationSec, m.DurationSec)));
                                string postMemeLabel = $"[vo_delayed_{t}]";
                                coreFilters.AddRange(VoiceOverSplice.Filters(inputIdx, postMemeLabel, $"vo_splice{t}", pieces, take.Gain));
                                voMixedLabels.Add(postMemeLabel);
                                if (!take.IsNarration)
                                    musicProtectionWindows.AddRange(pieces.Select(p => (p.OutputStartSec, p.OutputStartSec + p.DurationSec)));
                                else if (take.Protects)
                                    narrationSplicedWindows.AddRange(VoiceDuck.NarrationWindows(take, voStartOutSec, voiceDurations[take.Path])
                                        .SelectMany(w => VoiceOverSplice.Place(w.StartSec, w.EndSec - w.StartSec, gDur, introDurationSec,
                                            memes.Select(m => (m.CutOutputSec - introDurationSec, m.DurationSec))))
                                        .Select(p => new DuckWindow(p.OutputStartSec, p.OutputStartSec + p.DurationSec, 1)));
                                continue;
                            }
                            string trimFilter = "";
                            if (voStartOutSec < 0)
                            {
                                trimFilter = $"atrim=start={(-voStartOutSec).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS,";
                                voStartOutSec = 0;
                            }

                            double voDelaySec = voStartOutSec;

                            int delayMs = Math.Max(0, (int)Math.Round(voDelaySec * 1000.0));
                            string delayLabel = $"[vo_delayed_{t}]";

                            coreFilters.Add($"[{inputIdx}:a]{VoiceOverLevel.Filter(take.Gain)},aresample=48000:async=1,{trimFilter}adelay={delayMs}|{delayMs}{delayLabel}");
                            voMixedLabels.Add(delayLabel);
                        }
                        if (mixMusicAfterMeme)
                            narrationMusicPulseExpr = VoiceDuck.PulseExpr(narrationSplicedWindows);
                        if (mixMusicAfterMeme && musicProtectionWindows.Count > 0)
                        {
                            string F(double n) => n.ToString("0.#########", System.Globalization.CultureInfo.InvariantCulture);
                            voiceMusicPulseExpr = "clip(" + string.Join("+", musicProtectionWindows.Select(w =>
                                $"clip((t-({F(w.Start)}-0.3))/0.3,0,1)*clip((({F(w.End)}+0.3)-t)/0.3,0,1)")) + ",0,1)";
                        }

                        if (voMixedLabels.Count > 1)
                        {
                            string mixInputs = string.Join("", voMixedLabels);
                            string weights = string.Join(" ", Enumerable.Repeat("1", voMixedLabels.Count));
                            finalVoLabel = $"[vo_mixed_all]";
                            coreFilters.Add($"{mixInputs}amix=inputs={voMixedLabels.Count}:duration=longest:dropout_transition=0:weights='{weights}':normalize=0{finalVoLabel}");
                        }
                        else
                        {
                            finalVoLabel = voMixedLabels[0];
                        }
                    }
                }

                string? finalVoLabelScope = effectiveTakes.Count > 0 ? "[vo_mixed_all]" : null;

                string? freezeDipBody = null, freezeDipFinal = null;
                if (musicTracks.Count > 0 && SpeedSegments != null && SpeedSegments.Any(sg => sg.Speed < 0.01))
                {
                    var freezeWindows = OutputTimeline.Create(
                        actualExtractEndMs - actualExtractStartMs,
                        SpeedSegments,
                        SpeedFactor,
                        actualExtractStartMs,
                        cuts: exportCuts).FreezeOutputRanges();
                    freezeDipBody = FreezeSoundEffect.MusicDipPulse(freezeWindows);
                    freezeDipFinal = FreezeSoundEffect.MusicDipPulse(freezeWindows.Select(w =>
                    {
                        double shift = introDurationSec + memes
                            .Where(m => m.CutOutputSec - introDurationSec <= w.StartOutputSec + 1e-6)
                            .Sum(m => m.DurationSec);
                        return (w.StartOutputSec + shift, w.EndOutputSec + shift);
                    }));
                }

                string? memeStopMusicPulse = null;
                if (mixMusicAfterMeme)
                {
                    var stopWindows = new List<(double Start, double End)>();
                    double inserted = 0;
                    foreach (var m in memes.OrderBy(x => x.CutOutputSec))
                    {
                        double start = m.CutOutputSec + inserted;
                        if (!m.MusicContinues) stopWindows.Add((start, start + m.DurationSec));
                        inserted += m.DurationSec;
                    }
                    memeStopMusicPulse = MemeMusicStop.Pulse(stopWindows);
                    if (memeStopMusicPulse != null)
                        CoreLogger.Info("Audio", $"Music stops under {stopWindows.Count} meme(s) and continues under the others.");
                }

                string currentALabel = aPreparedPad;
                if (!mixMusicAfterMeme)
                {
                    var built = AudioFilterChain.Build(
                        MusicConfig,
                        actualExtractStartMs / 1000.0,
                        actualExtractEndMs / 1000.0,
                        SpeedFactor,
                        false,
                        0,
                        null,
                        48000,
                        musicTracks,
                        1,
                        gDur,
                        aPreparedPad,
                        musicLeadFadeIn: MusicLeadFadeIn,
                        musicTailFadeOut: MusicTailFadeOut,
                        voiceOverLabel: effectiveTakes.Count > 0 ? (effectiveTakes.Count > 1 ? "[vo_mixed_all]" : "[vo_delayed_0]") : null,
                        voiceProtectMusicPulse: VoiceOverProtectFromMusic ? voicePulseExpr : null,
                        freezeMusicDipPulse: freezeDipBody,
                        narrationMusicPulse: narrationMusicPulseExpr,
                        narrationMusicDip: narrationTake is { Ducks: true } ? narrationTake.GameDip!.Value : 0,
                        narrationMusicCarve: narrationTake?.Carve == true);

                    foreach (var part in built.chains)
                    {
                        coreFilters.Add(part);
                    }
                    currentALabel = built.finalLabel;
                }

                if (padStartHumanSec > 0 || padEndHumanSec > 0)
                {
                    double fadeVideoLengthSec = gDur; 
                    double fadeOutStart = Math.Max(0, fadeVideoLengthSec - padEndHumanSec);

                    var vFades = new List<string>();
                    var aFades = new List<string>();

                    if (padStartHumanSec > 0)
                    {
                        vFades.Add($"fade=t=in:st=0:d={padStartHumanSec.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}");
                        aFades.Add($"afade=t=in:st=0:d={padStartHumanSec.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}");
                    }
                    if (padEndHumanSec > 0)
                    {
                        vFades.Add($"fade=t=out:st={fadeOutStart.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}:d={padEndHumanSec.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}");
                        aFades.Add($"afade=t=out:st={fadeOutStart.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}:d={padEndHumanSec.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}");
                    }

                    if (vFades.Count > 0)
                    {
                        coreFilters.Add($"{vStabilizedPad}{string.Join(",", vFades)}[v_faded]");
                        vStabilizedPad = "[v_faded]";

                        if (!string.IsNullOrEmpty(gVHud))
                        {
                            coreFilters.Add($"{gVHud}{string.Join(",", vFades)}[gVHud_faded]");
                            gVHud = "[gVHud_faded]";
                        }

                        coreFilters.Add($"{currentALabel}{string.Join(",", aFades)}[a_faded]");
                        currentALabel = "[a_faded]";
                    }
                }

                if (introDurationSec > 0 && introInputIndex.HasValue)
                {
                    int introFrames = Math.Max(1, (int)Math.Round(introDurationSec * 60.0));
                    int loopFrames = Math.Max(0, introFrames - 1);

                    coreFilters.Add($"[{introInputIndex}:v]trim=duration={Math.Max(0.2, introDurationSec + 0.1).ToString("F4", CultureInfo.InvariantCulture)}," +
                                   $"setpts=PTS-STARTPTS,select='eq(n\\,0)',setsar=1," +
                                   $"loop=loop={loopFrames}:size=1:start=0," +
                                   $"fps={targetFps}:round=near," +
                                   $"trim=duration={introDurationSec.ToString("F4", CultureInfo.InvariantCulture)},setpts=PTS-STARTPTS[v_intro_same_frame]");
                    coreFilters.Add($"{vStabilizedPad}setsar=1[v_main_after_intro]");
                    coreFilters.Add("[v_intro_same_frame][v_main_after_intro]concat=n=2:v=1:a=0[v_with_intro]");
                    vStabilizedPad = "[v_with_intro]";

                    if (!string.IsNullOrEmpty(gVHud))
                    {
                        coreFilters.Add($"[{introInputIndex}:v]trim=duration={Math.Max(0.2, introDurationSec + 0.1).ToString("F4", CultureInfo.InvariantCulture)}," +
                                       $"setpts=PTS-STARTPTS,select='eq(n\\,0)',setsar=1," +
                                       $"loop=loop={loopFrames}:size=1:start=0," +
                                       $"fps={targetFps}:round=near," +
                                       $"trim=duration={introDurationSec.ToString("F4", CultureInfo.InvariantCulture)},setpts=PTS-STARTPTS[v_intro_hud_same_frame]");
                        coreFilters.Add($"{gVHud}setsar=1[gVHud_after_intro]");
                        coreFilters.Add("[v_intro_hud_same_frame][gVHud_after_intro]concat=n=2:v=1:a=0[gVHud_with_intro]");
                        gVHud = "[gVHud_with_intro]";
                    }
                }

                if (introDurationSec > 0)
                {
                    coreFilters.Add($"anullsrc=r=48000:cl=stereo," +
                                   $"atrim=duration={introDurationSec.ToString("F4", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS[a_intro_silence]");
                    coreFilters.Add($"[a_intro_silence]{currentALabel}concat=n=2:v=0:a=1[a_with_intro]");
                    currentALabel = "[a_with_intro]";
                }

                if (IsMobileFormat)
                {
                    string finalMainPad = vStabilizedPad;
                    string finalHudPad = gVHud;
                    if (string.IsNullOrEmpty(finalHudPad))
                    {
                        coreFilters.Add($"{vStabilizedPad}split=2[v_mob_main][v_mob_hud]");
                        finalMainPad = "[v_mob_main]";
                        finalHudPad = "[v_mob_hud]";
                    }
                    var (mobileChain, mobileOut) = MobileFilterBuilder.Build(
                        finalMainPad, finalHudPad, mobileCoords, EffectiveHudVisibility,
                        textInputLabel, false, OriginalResolution);
                    coreFilters.Add(mobileChain);
                    vOutputPad = mobileOut;
                }
                else
                {
                    if (!string.IsNullOrEmpty(gVHud))
                    {
                        coreFilters.Add($"{gVHud}nullsink");
                    }
                    vOutputPad = vStabilizedPad;
                }

                coreFilters.Add($"{vOutputPad}fps={targetFps}:start_time=0:round=near," +
                               $"setpts=N/({targetFps})/TB,format=yuv420p{(cornerMemes.Count > 0 ? "[v_render_base]" : "[v_render_out]")}");

                string vOutputFinal = "[v_render_out]";
                string aOutputFinal = currentALabel;

                if (cornerMemes.Count > 0)
                {
                    int frameW, frameH;
                    if (IsMobileFormat) { frameW = CoordinateConstants.PortraitW; frameH = CoordinateConstants.PortraitH; }
                    else
                    {
                        var (srcW, srcH) = CoordinateMath.GetResolutionInts(OriginalResolution);
                        frameW = Math.Max(2, srcW - (srcW % 2));
                        frameH = Math.Max(2, srcH - (srcH % 2));
                    }
                    var cornerInputs = new List<CornerMemeInput>();
                    foreach (var cm in cornerMemes)
                    {
                        double absSourceSec = StartTimeMs / 1000.0 + cm.AtSourceSecRelative;
                        double bodyOutSec = granularTimeMapper != null
                            ? granularTimeMapper(absSourceSec)
                            : (absSourceSec - actualExtractStartMs / 1000.0) / SpeedFactor;
                        if (cm.AtSourceSecRelative <= 0.0005) bodyOutSec = padStartHumanSec;
                        double start = Math.Round((introDurationSec + bodyOutSec) * fpsValue) / fpsValue;
                        var vis = MemePlacement.VisibleInterval(start, cm.DurationSec, Math.Max(0, renderDurationSec - padEndHumanSec));
                        if (vis is not { } v)
                        {
                            CoreLogger.Warn("Meme", $"Corner meme '{Path.GetFileName(cm.FilePath)}' falls after the end of the video and was skipped.");
                            continue;
                        }
                        double gain = cm.HasAudio ? MemeLoudness.GainFor(cm.MeasuredLufs, gameplayLufs) : 0;
                        cornerInputs.Add(new CornerMemeInput(cm.InputIndex, cm.IsImage, cm.HasAudio, v.StartSec, v.EndSec,
                            cm.Corner, cm.Size, cm.PlaySound, gain, cm.PosX, cm.PosY, cm.Animation));
                        CoreLogger.Info("Meme",
                            $"Corner meme '{Path.GetFileName(cm.FilePath)}' {cm.Corner}/{cm.Size} over {v.StartSec:F3}-{v.EndSec:F3}s " +
                            $"of the rendered video (sound {(cm.HasAudio ? $"{gain:+0.00;-0.00} dB" : "off")}); the video length is unchanged.");
                    }
                    var overlaid = CornerMemeOverlayGraph.Build("[v_render_base]", aOutputFinal, cornerInputs, frameW, frameH, targetFps, "pw_");
                    coreFilters.AddRange(overlaid.Filters);
                    coreFilters.Add($"{overlaid.VideoLabel}format=yuv420p[v_render_out]");
                    aOutputFinal = overlaid.AudioLabel;
                }

                if (memes.Count > 0)
                {
                    string canvas;
                    if (IsMobileFormat)
                    {
                        canvas = $"{CoordinateConstants.PortraitW}:{CoordinateConstants.PortraitH}";
                    }
                    else
                    {
                        var (srcW, srcH) = CoordinateMath.GetResolutionInts(OriginalResolution);
                        int memeCanvasW = Math.Max(2, srcW - (srcW % 2));
                        int memeCanvasH = Math.Max(2, srcH - (srcH % 2));
                        canvas = $"{memeCanvasW}:{memeCanvasH}";
                    }
                    CoreLogger.Info("FFmpeg", $"Meme canvas sized to {canvas.Replace(':', 'x')} to match the video output.");

                    foreach (var m in memes)
                    {
                        string memeScale =
                            $"scale={canvas}:force_original_aspect_ratio=decrease," +
                            $"pad={canvas}:(ow-iw)/2:(oh-ih)/2:color=black," +
                            $"scale=w=floor(iw/2)*2:h=floor(ih/2)*2,format=yuv420p,setsar=1,fps={targetFps}:start_time=0:round=near";

                        string memeAudio = AudioLayout.Prefix(m.Channels) + "aresample=48000:async=1";

                        double memeGainDb = MemeLoudness.GainFor(m.MeasuredLufs, gameplayLufs);
                        memeAudio += MemeLoudness.Chain(memeGainDb);
                        if (m.HasAudio)
                        {
                            CoreLogger.Info("Audio",
                                $"MEME LEVEL: '{Path.GetFileName(m.FilePath)}' {(m.MeasuredLufs is double ml ? $"{ml:F2}" : "unmeasured")} LUFS " +
                                $"-> gameplay {(gameplayLufs is double gl ? $"{gl:F2}" : "unmeasured")} LUFS = {memeGainDb:+0.00;-0.00} dB.");
                            memeAudio += MemeLoudness.SpliceFade(m.DurationSec);
                        }

                        bool memeTrails = m.SlotIndex == memePieceCount;
                        bool memeLeads = m.CutOutputSec <= introDurationSec + 1e-9;
                        bool fadeThisMeme = memeTrails || memeLeads;

                        if (EnableFades && fadeThisMeme && m.DurationSec >= 0.5)
                        {
                            double memeFadeDur = Math.Min(1.0, m.DurationSec / 2.0);
                            double memeFadeStart = Math.Max(0, m.DurationSec - memeFadeDur);
                            memeScale += $",fade=t=out:st={memeFadeStart.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}:d={memeFadeDur.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}";

                            if (!mixMusicAfterMeme && m.HasAudio)
                            {
                                memeAudio += $",afade=t=out:st={memeFadeStart.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}:d={memeFadeDur.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}";
                            }
                        }

                        memeScale += MemeTransitions.VideoFilters(m.Transition, m.DurationSec, canvas);
                        if (m.HasAudio) memeAudio += MemeTransitions.AudioFilters(m.Transition, m.DurationSec);

                        coreFilters.Add($"[{m.InputIndex}:v]{memeScale}{m.VLabel}");
                        if (m.HasAudio)
                            coreFilters.Add($"[{m.InputIndex}:a]{memeAudio}{m.ALabel}");
                        else
                            coreFilters.Add($"anullsrc=r=48000:cl=stereo,atrim=duration={m.DurationSec.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS{m.ALabel}");
                    }

                    var cuts = memeCuts;
                    int pieceCount = memePieceCount;

                    var vPieces = new List<string>();
                    var aPieces = new List<string>();

                    if (pieceCount == 1)
                    {
                        vPieces.Add("[v_render_out]");
                        aPieces.Add(aOutputFinal);
                    }
                    else
                    {
                        var vSrc = new List<string>(pieceCount);
                        var aSrc = new List<string>(pieceCount);
                        for (int i = 0; i < pieceCount; i++)
                        {
                            vSrc.Add($"[v_cut{i}_src]");
                            aSrc.Add($"[a_cut{i}_src]");
                        }
                        coreFilters.Add($"[v_render_out]split={pieceCount}{string.Join("", vSrc)}");
                        coreFilters.Add($"{aOutputFinal}asplit={pieceCount}{string.Join("", aSrc)}");

                        for (int i = 0; i < pieceCount; i++)
                        {
                            string startArg = i == 0 ? "0" : CutSec(cuts[i - 1]);
                            string endArg = i == pieceCount - 1 ? "" : $":end={CutSec(cuts[i])}";
                            coreFilters.Add($"[v_cut{i}_src]trim=start={startArg}{endArg},setpts=PTS-STARTPTS[v_cut{i}]");
                            double pieceStart = i == 0 ? 0 : cuts[i - 1];
                            double pieceEnd = i == pieceCount - 1 ? renderDurationSec : cuts[i];
                            coreFilters.Add($"[a_cut{i}_src]atrim=start={startArg}{endArg},asetpts=PTS-STARTPTS{MemeLoudness.SpliceFade(pieceEnd - pieceStart)}[a_cut{i}]");
                            vPieces.Add($"[v_cut{i}]");
                            aPieces.Add($"[a_cut{i}]");
                        }

                        if (pieceCount > 8)
                        {
                            CoreLogger.Fail("Meme",
                                $"HIGH CUT COUNT: {cuts.Count} meme insertion point(s) means {pieceCount} parallel " +
                                "branches off the rendered stream. FFmpeg buffers frames on every branch concat has " +
                                "not reached yet, so peak RAM grows with this number.");
                        }
                    }

                    var concatOrder = new List<string>();
                    int concatSegments = 0;
                    for (int slot = 0; slot <= pieceCount; slot++)
                    {
                        foreach (var m in memes)
                        {
                            if (m.SlotIndex != slot) continue;
                            concatOrder.Add(m.VLabel);
                            concatOrder.Add(m.ALabel);
                            concatSegments++;
                        }
                        if (slot < pieceCount)
                        {
                            concatOrder.Add(vPieces[slot]);
                            concatOrder.Add(aPieces[slot]);
                            concatSegments++;
                        }
                    }

                    coreFilters.Add($"{string.Join("", concatOrder)}concat=n={concatSegments}:v=1:a=1[v_final][a_final_before_music]");

                    foreach (var m in memes)
                    {
                        string where =
                            m.SlotIndex == 0 ? "leading the gameplay"
                            : m.SlotIndex == pieceCount ? "at the very end"
                            : $"cutting in at {m.CutOutputSec:F3}s of the rendered video";
                        CoreLogger.Info("Meme",
                            $"'{Path.GetFileName(m.FilePath)}' ({m.DurationSec:F2}s) {where} " +
                            $"— placed at {m.AtSourceSecRelative:F3}s of the clip.");
                    }
                    CoreLogger.Info("Meme",
                        $"{memes.Count} meme(s) spliced into {pieceCount} piece(s) of rendered video " +
                        $"(concat=n={concatSegments}); the finished video grows by {memeTotalDuration:F3}s. " +
                        (introDurationSec > 0.001
                            ? "The frozen thumbnail frame stays FIRST, so the share thumbnail is still the frame you chose."
                            : "No thumbnail intro on this export."));

                    vOutputFinal = "[v_final]";
                    aOutputFinal = "[a_final_before_music]";
                }

                if (mixMusicAfterMeme)
                {
                    var built = AudioFilterChain.Build(
                        MusicConfig,
                        actualExtractStartMs / 1000.0,
                        actualExtractEndMs / 1000.0,
                        SpeedFactor,
                        false,
                        0,
                        null,
                        48000,
                        musicTracks,
                        1,
                        renderDurationSec + memeTotalDuration,
                        aOutputFinal,
                        musicLeadFadeIn: MusicLeadFadeIn,
                        musicTailFadeOut: MusicTailFadeOut,
                        voiceOverLabel: effectiveTakes.Count > 0 ? (effectiveTakes.Count > 1 ? "[vo_mixed_all]" : "[vo_delayed_0]") : null,
                        voiceProtectMusicPulse: VoiceOverProtectFromMusic ? voiceMusicPulseExpr : null,
                        freezeMusicDipPulse: freezeDipFinal,
                        memeStopMusicPulse: memeStopMusicPulse,
                        narrationMusicPulse: narrationMusicPulseExpr,
                        narrationMusicDip: narrationTake is { Ducks: true } ? narrationTake.GameDip!.Value : 0,
                        narrationMusicCarve: narrationTake?.Carve == true);

                    foreach (var part in built.chains)
                    {
                        coreFilters.Add(part);
                    }
                    aOutputFinal = built.finalLabel;

                    double lastMemeDuration =
                        memes.Count > 0 && memes[^1].SlotIndex == memePieceCount ? memes[^1].DurationSec : 0;
                    if (EnableFades && lastMemeDuration >= 0.5)
                    {
                        double memeFadeDur = Math.Min(1.0, lastMemeDuration / 2.0);
                        double totalOutDur = renderDurationSec + memeTotalDuration;
                        double memeFadeStart = Math.Max(0, totalOutDur - memeFadeDur);
                        coreFilters.Add($"{aOutputFinal}afade=t=out:st={memeFadeStart.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}:d={memeFadeDur.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}[a_final_music_faded]");
                        aOutputFinal = "[a_final_music_faded]";
                    }
                }

                coreFilters.Add($"{aOutputFinal}{PeakSafety.SafetyLimiterFilter()}[a_flattened]");
                aOutputFinal = "[a_flattened]";
                CoreLogger.Info("Audio", $"SAFETY LIMITER: true-peak ceiling {PeakSafety.SafetyCeilingDbtp:F1} dBTP (4x oversampled, no auto-level).");

                if (CaptionTrack != null && CaptionTrack.Lines is { Count: > 0 })
                {
                    var timeline = OutputTimeline.Create(
                        actualExtractEndMs - actualExtractStartMs,
                        SpeedSegments,
                        SpeedFactor,
                        actualExtractStartMs,
                        cuts: exportCuts);

                    var (origW, origH) = CoordinateMath.GetResolutionInts(OriginalResolution);
                    var (canvasWidth, canvasHeight) = CaptionAssWriter.ExportCanvas(false, IsMobileFormat, origW, origH);

                    var captionHud = IsMobileFormat
                        ? MobileFilterBuilder.HudCanvasRects(mobileCoords, EffectiveHudVisibility)
                        : null;
                    var captionSplices = memes.Where(m => m.DurationSec > 0)
                        .Select(m => (m.CutOutputSec, m.DurationSec))
                        .ToList();
                    string assContent = CaptionAssWriter.GenerateAss(
                        CaptionTrack,
                        timeline,
                        canvasWidth,
                        canvasHeight,
                        isPortrait: IsMobileFormat,
                        hudRects: captionHud,
                        baseOffsetSec: introDurationSec,
                        splices: captionSplices);

                    string assPath = Path.Combine(tempJobDir, "captions.ass");
                    await File.WriteAllTextAsync(assPath, assContent, cancellationToken).ConfigureAwait(false);

                    coreFilters.Add($"{vOutputFinal}subtitles=filename={FfmpegFilterPath.Quoted(assPath)}[v_subtitled]");
                    vOutputFinal = "[v_subtitled]";
                    CoreLogger.Info("Captions", $"AICAPTION_EXPORT_01: Burn-in captions track ({CaptionTrack.Lines.Count} line(s)) via ASS subtitle filter; {captionHud?.Count ?? 0} HUD area(s) avoided, {captionSplices.Count} meme splice(s) accounted for.");
                }

                if (IsMobileFormat && introDurationSec > 0.001)
                {
                    coreFilters.Add(ShareCover.ShrinkLeading(vOutputFinal, "[v_share_cover]", introDurationSec));
                    vOutputFinal = "[v_share_cover]";
                    CoreLogger.Info("EXPORT", $"{ShareCover.Tag}: the {introDurationSec:F3}s cover frame shows the whole thumbnail at {ShareCover.Fraction:P0} on a blurred border, so chat apps that crop tall previews keep all of it.");
                }

                string filterScript = string.Join(";", coreFilters.Where(p => !string.IsNullOrEmpty(p)));
                CoreLogger.Info("FFmpeg", $"Filter Script Content:\n{filterScript}");
                string filterScriptPath = Path.Combine(tempJobDir, "filter_complex.txt");
                await File.WriteAllTextAsync(filterScriptPath, filterScript, cancellationToken);

                string corePath = Path.Combine(tempJobDir, "core.mp4");

                {
                    if (!ExportTiming.TryParseFps(targetFps, out int tagFpsNum, out int tagFpsDen)) { tagFpsNum = 60; tagFpsDen = 1; }
                    double tagFps = (double)tagFpsNum / tagFpsDen;
                    bool memeAtHead = memes.Any(m => m.CutOutputSec <= introDurationSec + 1e-6);
                    bool memeAtTail = memes.Any(m => m.CutOutputSec >= renderDurationSec - 1e-6);
                    _exportTiming = new ExportTiming(
                        tagFpsNum, tagFpsDen,
                        introInputIndex.HasValue ? ExportTiming.SecToFrames(introDurationSec, tagFps) : 0,
                        memeAtHead ? null : ExportTiming.SecToFrames(padStartHumanSec, tagFps),
                        memeAtTail ? null : ExportTiming.SecToFrames(padEndHumanSec, tagFps));
                    CoreLogger.Info("FFmpeg", $"Timing tag: {ExportTimingTag.Format(_exportTiming)}");
                }

                if (!string.IsNullOrEmpty(AudioPreviewOutputPath))
                {
                    string audioGraph = AudioGraphPruner.Prune(filterScript, aOutputFinal);
                    string audioGraphPath = Path.Combine(tempJobDir, "audio_preview_graph.txt");
                    await File.WriteAllTextAsync(audioGraphPath, audioGraph, cancellationToken);
                    var ci = System.Globalization.CultureInfo.InvariantCulture;
                    var psi = new ProcessStartInfo
                    {
                        FileName = _ffmpegPath,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true,
                        RedirectStandardInput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    var a = new List<string> { "-y", "-hide_banner", "-nostdin",
                        "-ss", (actualExtractStartMs / 1000.0).ToString("F3", ci),
                        "-t", ((actualExtractEndMs - actualExtractStartMs) / 1000.0).ToString("F3", ci),
                        "-i", InputPath };
                    foreach (var track in musicTracks) a.AddRange(["-i", track.Path]);
                    if (introInputIndex.HasValue)
                    {
                        a.AddRange(["-t", "0.2", "-i", InputPath]);
                    }
                    if (textPngPath != null) a.AddRange(["-i", textPngPath]);
                    foreach (var m in memes)
                        a.AddRange(CornerMemeOverlayGraph.InputArgs(m.FilePath, m.IsImage, m.DurationSec, targetFps, m.ClipInSec));
                    foreach (var m in cornerMemes)
                        a.AddRange(CornerMemeOverlayGraph.InputArgs(m.FilePath, m.IsImage, m.DurationSec, targetFps, m.ClipInSec));
                    foreach (var voTake in GetEffectiveVoiceOverTakes()) a.AddRange(["-i", voTake.Path]);
                    a.AddRange(["-filter_complex_script", audioGraphPath, "-map", aOutputFinal,
                                "-c:a", "pcm_s16le", "-ar", "48000", "-ac", "2", AudioPreviewOutputPath!]);
                    foreach (var arg in a) psi.ArgumentList.Add(arg);

                    var (exit, _, err) = await AsyncProcessRunner.RunAsync(psi, TimeSpan.FromMinutes(5), cancellationToken,
                        priority: ProcessPriorityClass.BelowNormal).ConfigureAwait(false);
                    if (exit != 0 || !File.Exists(AudioPreviewOutputPath))
                    {
                        string tail = string.Join(" | ", err.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(4));
                        CoreLogger.Warn("PreviewMix", $"Audio preview render failed ({exit}): {tail}");
                        EmitFinished(false, "Audio preview render failed.");
                        return;
                    }
                    AudioPreviewMap = new AudioPreviewMap(
                        introDurationSec, padStartHumanSec,
                        memes.Select(m => (m.CutOutputSec, m.DurationSec)).ToList());
                    CoreLogger.Info("PreviewMix", $"Audio preview rendered: {Path.GetFileName(AudioPreviewOutputPath)} " +
                        $"(intro {introDurationSec:F3}s, pad {padStartHumanSec:F3}s, {memes.Count} meme(s)).");
                    EmitFinished(true, AudioPreviewOutputPath!);
                    return;
                }

                string twoPassMasterPath = Path.Combine(tempJobDir, "twopass_master.mp4");
                string twoPassLogPrefix = Path.Combine(tempJobDir, "twopass_stats");

                bool twoPassDisabled = false;

                bool twoPassProducedResult = false;

                bool twoPassFastRoute = DiskSpaceGuard.HasRoomFor(
                    tempJobDir, DiskSpaceGuard.EstimateTwoPassMasterBytes(renderDurationSec + memeTotalDuration));

                bool success = false;
                string lastError = "Render failed.";

                string? lastSuccessfulEncoder = null;
                string? lastAttemptedEncoder = null;
                bool gpuFiltersDisabled = false;
                async Task<bool> RunFfmpegOnce(bool useCuda, int? requestedBitrate, int attemptNum)
                {
                    string currentEncoder = lastSuccessfulEncoder ?? lastAttemptedEncoder ?? encoderMgr.GetInitialEncoder(useCuda);

                    int slowStage = 1;

                    while (true)
                    {
                        lastAttemptedEncoder = currentEncoder;

                        bool twoPass = requestedBitrate.HasValue
                                       && currentEncoder == "libx264"
                                       && !twoPassDisabled;

                        var (codecArgs, rcLabel) = encoderMgr.GetCodecFlags(
                            currentEncoder, requestedBitrate, gDur, targetFps, qualityLevel,
                            targetMb.HasValue);

                        var videoPipeline = ExportVideoPipeline.Create(currentEncoder, filterScript, !gpuFiltersDisabled, codecArgs);
                        videoPipeline.ApplyCodecFlags(codecArgs);
                        bool useInlineFilter = videoPipeline.FilterGraph.Length < 8000;
                        if (!useInlineFilter)
                            await File.WriteAllTextAsync(filterScriptPath, videoPipeline.FilterGraph, cancellationToken);
                        LastVideoPipeline = videoPipeline.Description;
                        CoreLogger.Info("FFmpeg", LastVideoPipeline);

                        var ffmpegArgs = new List<string>
                        {
                            "-y", "-hide_banner", "-progress", "pipe:1"
                        };

                        ffmpegArgs.AddRange(videoPipeline.DeviceFlags);
                        var decodeFlags = videoPipeline.DecodeFlags;

                        ffmpegArgs.AddRange(decodeFlags);
                        ffmpegArgs.AddRange([
                            "-ss", (actualExtractStartMs / 1000.0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture),
                            "-t", ((actualExtractEndMs - actualExtractStartMs) / 1000.0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture),
                            "-i", InputPath,
                        ]);

                        foreach (var track in musicTracks)
                            ffmpegArgs.AddRange(["-i", track.Path]);

                        if (introInputIndex.HasValue)
                        {
                            double introAbsSec = IntroAbsTimeMs.HasValue
                                ? IntroAbsTimeMs.Value / 1000.0
                                : StartTimeMs / 1000.0;
                            if (sourceDuration > 0.25)
                                introAbsSec = Math.Min(Math.Max(0, introAbsSec), Math.Max(0, sourceDuration - 0.2));
                            ffmpegArgs.AddRange(decodeFlags);
                            ffmpegArgs.AddRange(["-ss", introAbsSec.ToString("F3", System.Globalization.CultureInfo.InvariantCulture), "-t", Math.Max(0.2, introDurationSec + 0.1).ToString("F3", System.Globalization.CultureInfo.InvariantCulture), "-i", InputPath]);
                        }

                        if (textPngPath != null)
                            ffmpegArgs.AddRange(["-loop", "1", "-i", textPngPath]);

                        foreach (var m in memes)
                        {
                            if (!m.IsImage) ffmpegArgs.AddRange(decodeFlags);
                            ffmpegArgs.AddRange(CornerMemeOverlayGraph.InputArgs(m.FilePath, m.IsImage, m.DurationSec, targetFps, m.ClipInSec));
                        }

                        foreach (var m in cornerMemes)
                            ffmpegArgs.AddRange(CornerMemeOverlayGraph.InputArgs(m.FilePath, m.IsImage, m.DurationSec, targetFps, m.ClipInSec));

                        var voTakes = GetEffectiveVoiceOverTakes();
                        foreach (var voTake in voTakes)
                            ffmpegArgs.AddRange(["-i", voTake.Path]);

                        ffmpegArgs.AddRange(useInlineFilter
                            ? ["-filter_complex", videoPipeline.FilterGraph]
                            : ["-filter_complex_script", filterScriptPath]);
                        double totalOutputDurationSec = renderDurationSec + memeTotalDuration;

                        bool graphIsMaster = twoPass && twoPassFastRoute;
                        bool graphIsSlowPass1 = twoPass && !twoPassFastRoute && slowStage == 1;
                        bool graphIsSlowPass2 = twoPass && !twoPassFastRoute && slowStage == 2;

                        ffmpegArgs.AddRange(["-map", vOutputFinal, "-map", aOutputFinal]);

                        if (graphIsMaster)
                        {
                            ffmpegArgs.AddRange(TwoPassEncoding.MasterCodecArgs());
                            ffmpegArgs.AddRange(["-c:a", "aac", "-b:a", $"{audioKbps}k",
                                "-t", totalOutputDurationSec.ToString("F3", System.Globalization.CultureInfo.InvariantCulture),
                                twoPassMasterPath]);
                        }
                        else if (graphIsSlowPass1)
                        {
                            ffmpegArgs.AddRange(TwoPassEncoding.PassArgs(requestedBitrate!.Value, 1, twoPassLogPrefix));
                            ffmpegArgs.AddRange(["-c:a", "aac", "-b:a", $"{audioKbps}k", "-sn", "-dn",
                                "-t", totalOutputDurationSec.ToString("F3", System.Globalization.CultureInfo.InvariantCulture),
                                "-f", "null", "NUL"]);
                        }
                        else if (graphIsSlowPass2)
                        {
                            ffmpegArgs.AddRange(TwoPassEncoding.PassArgs(requestedBitrate!.Value, 2, twoPassLogPrefix));
                            ffmpegArgs.AddRange(["-c:a", "aac", "-b:a", $"{audioKbps}k",
                                "-t", totalOutputDurationSec.ToString("F3", System.Globalization.CultureInfo.InvariantCulture),
                                ..IntroTag.OutputArgs(_exportTiming), corePath]);
                        }
                        else
                        {
                            ffmpegArgs.AddRange(codecArgs);
                            ffmpegArgs.AddRange(["-c:a", "aac", "-b:a", $"{audioKbps}k",
                                "-t", totalOutputDurationSec.ToString("F3", System.Globalization.CultureInfo.InvariantCulture),
                                ..IntroTag.OutputArgs(_exportTiming), corePath]);
                        }

                        double encodeBand = EncodeBandMax - encodeFloor;
                        double graphFloor = graphIsSlowPass2
                            ? encodeFloor + encodeBand * TwoPassSlowPass1Fraction
                            : encodeFloor;
                        double graphCeiling =
                            graphIsMaster ? encodeFloor + encodeBand * TwoPassGraphFraction :
                            graphIsSlowPass1 ? encodeFloor + encodeBand * TwoPassSlowPass1Fraction :
                            EncodeBandMax;
                        double pass1Ceiling = encodeFloor + encodeBand * TwoPassAnalysisFraction;

                        string cmdLine = FormatForLog(ffmpegArgs);
                        string routeLabel = graphIsMaster
                            ? "two-pass FAST (rendering master, 2 passes follow)"
                            : graphIsSlowPass1
                                ? "two-pass SLOW (pass 1 over the filter graph — not enough temp disk for a master)"
                                : "single-pass";
                        CoreLogger.Info("FFmpeg", $"Starting encode: decode={videoPipeline.DecoderDescription}, encode={EncoderManager.DescribeEncoder(currentEncoder)}, mode={rcLabel}, route={routeLabel}, attempt={attemptNum}.");
                        CoreLogger.Info("FFmpeg", $"Executing Final Pipeline Command:\n{_ffmpegPath} {cmdLine}");

                        try
                        {
                            string scriptToken = filterScriptPath.Length == 0
                                                 || filterScriptPath.Contains(' ')
                                                 || filterScriptPath.Contains('"')
                                ? "\"" + filterScriptPath.Replace("\"", "\\\"") + "\""
                                : filterScriptPath;

                            string needle = $"-filter_complex_script {scriptToken}";
                            if (cmdLine.Contains(needle))
                            {
                                string inlineCmd = cmdLine.Replace(needle, $"-filter_complex \"{videoPipeline.FilterGraph}\"");
                                CoreLogger.Info("FFmpeg",
                                    "FINAL COMMAND (filter graph inlined — copy/paste runnable, this is exactly what happened):\n" +
                                    $"\"{_ffmpegPath}\" {inlineCmd}");
                            }
                            else
                            {
                                CoreLogger.Info("FFmpeg",
                                    "FINAL COMMAND: this attempt used no filter script, so the command logged above is already complete.");
                            }
                        }
                        catch (Exception ex)
                        {
                            CoreLogger.Warn("FFmpeg", $"Could not build the inlined command for the log: {ex.Message}");
                        }

                        var psi = new ProcessStartInfo
                        {
                            FileName = _ffmpegPath,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            RedirectStandardInput = true,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                        };

                        foreach (string arg in ffmpegArgs)
                        {
                            psi.ArgumentList.Add(arg);
                        }

                        attemptCounter++;
                        var attemptId = new ExportAttemptIdentity
                        {
                            AttemptIndex = attemptCounter,
                            Operation = graphIsMaster ? "MasterPass" : (twoPass ? "TwoPassEncode" : "SinglePassEncode"),
                            Encoder = currentEncoder,
                            Description = $"Attempt #{attemptCounter}: {currentEncoder} ({(videoPipeline.UsesGpuFrames ? "GPU resident" : "Software filters")})"
                        };

                        var collector = new FfmpegDiagnosticCollector();
                        Process proc;
                        try
                        {
                            proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start process: {_ffmpegPath}");
                        }
                        catch (Exception startEx)
                        {
                            var startFailure = FfmpegErrorClassifier.Classify(
                            ExportStage.Encoding,
                            attemptId,
                            processExitCode: null,
                            processStartException: startEx,
                            isTimeout: false,
                            isCancellation: _isCanceled || cancellationToken.IsCancellationRequested,
                            collector: null,
                            earlierAttempts: earlierAttempts);

                            earlierAttempts.Add(startFailure);
                            LastFailure = startFailure;
                            FailureDetail = startFailure.FormatDiagnosticReport();
                            lastError = startFailure.Summary;
                            global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Swallowed(startEx);
                            return false;
                        }

                        SetCurrentProcess(proc);

                        bool disposedByGuard = false;
                        try
                        {
                        try { ChildProcessTracker.AddProcess(proc); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }

                        using var reg = cancellationToken.Register(
                            () => BeginCooperativeShutdown(proc, "FFmpeg", attemptQuitCommand: true));

                        var progressTask = Task.Run(async () =>
                        {
                            using var reader = proc.StandardOutput;
                            string? line;
                            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                            {
                                if (line.StartsWith("out_time_us="))
                                {
                                    if (long.TryParse(line.AsSpan(12), out long outTimeUs))
                                    {
                                        double currentSec = outTimeUs / 1_000_000.0;
                                        if (totalOutputDurationSec > 0)
                                        {
                                            double frac = EncodeFraction(currentSec);
                                            int scaledPercent = (int)Math.Round(graphFloor + frac * (graphCeiling - graphFloor));
                                            EmitProgress(2,
                                                graphIsMaster ? "Preparing Video (1 of 3)" :
                                                graphIsSlowPass1 ? "Analyzing Video (1 of 2)" :
                                                graphIsSlowPass2 ? "Encoding Video (2 of 2)" :
                                                "Encoding Video",
                                                scaledPercent);
                                        }
                                    }
                                }
                                else if (line.StartsWith("speed="))
                                {
                                    string v = line[6..].Trim();
                                    if (v.Length > 0 && v != "N/A") LastReportedSpeed = v;
                                }
                            }
                        });

                        var stderrTask = Task.Run(async () =>
                        {
                            using var reader = proc.StandardError;
                            string? line;
                            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                            {
                                collector.AddStderrLine(line);
                            }
                        });

                        try { await proc.WaitForExitAsync(cancellationToken); }
                        catch (OperationCanceledException swallowed5)
                        {
                            global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Swallowed(swallowed5);
                        }

                        try { await Task.WhenAll(progressTask, stderrTask); }
                        catch (OperationCanceledException swallowed3)
                        {
                            global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Swallowed(swallowed3);
                        }
                        catch (Exception ex) { CoreLogger.Fail("FFmpeg", $"Reader task error: {ex.Message}"); }

                        await AwaitActiveShutdownAsync();

                        int exitCode = ReadExitCodeSafely(proc, "FFmpeg");
                        TakeCurrentProcess();
                        proc.Dispose();
                        disposedByGuard = true;

                        if (_isCanceled || cancellationToken.IsCancellationRequested)
                        {
                            CoreLogger.Info("FFmpeg", "Encode stopped because the user cancelled.");
                            lastError = CancelledMessage;
                            FailureDetail = null;
                            LastFailure = null;
                            return false;
                        }

                        string producedPath = graphIsMaster ? twoPassMasterPath : corePath;
                        bool producedOk = graphIsSlowPass1
                            ? exitCode == 0
                            : exitCode == 0 && File.Exists(producedPath) && new FileInfo(producedPath).Length > 0;

                        if (producedOk)
                        {
                            if (graphIsSlowPass1)
                            {
                                slowStage = 2;
                                CoreLogger.Info("FFmpeg", "Two-pass SLOW: analysis complete, starting the real pass.");
                                continue;
                            }

                            if (graphIsMaster)
                            {
                                bool tailOk = await RunTwoPassTailAsync(
                                    twoPassMasterPath, corePath, twoPassLogPrefix,
                                    requestedBitrate!.Value, totalOutputDurationSec,
                                    graphCeiling, pass1Ceiling, EncodeBandMax, cancellationToken);

                                CleanupTwoPassArtifacts(twoPassMasterPath, twoPassLogPrefix);

                                if (_isCanceled || cancellationToken.IsCancellationRequested)
                                {
                                    lastError = CancelledMessage;
                                    FailureDetail = null;
                                    LastFailure = null;
                                    return false;
                                }

                                if (!tailOk)
                                {
                                    twoPassDisabled = true;
                                    CoreLogger.Fail("FFmpeg",
                                        "Two-pass tail failed — falling back to a single-pass encode for this export.");
                                    if (File.Exists(corePath)) { try { File.Delete(corePath); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); } }
                                    continue;
                                }
                            }

                            lastSuccessfulEncoder = currentEncoder;
                            UsedGpuVideoProcessing = videoPipeline.UsesGpuFrames;
                            FailureDetail = null;
                            LastFailure = null;
                            earlierAttempts.Clear();
                            twoPassProducedResult = twoPass;

                            bool cpuFallback = currentEncoder == "libx264" && useCuda && !encoderMgr.ForcedCpu;
                            string passLabel = twoPass ? (twoPassFastRoute ? " route=two-pass(fast)" : " route=two-pass(slow)") : "";
                            CoreLogger.Info("FFmpeg",
                                $"PIPELINE RESULT: decode={videoPipeline.DecoderDescription} " +
                                $"encode={EncoderManager.DescribeEncoder(currentEncoder)} speed={LastReportedSpeed}{passLabel}" +
                                (cpuFallback
                                    ? " — WARNING: this is the CPU fallback, the requested hardware encoder FAILED."
                                    : string.Empty));

                            var diagLines = collector.GetDiagnosticLines();
                            if (diagLines.Count > 0)
                                CoreLogger.Debug("FFmpeg", $"FFmpeg diagnostics ({diagLines.Count} lines):\n{string.Join("\n", diagLines)}");
                            return true;
                        }

                        var attemptFailure = FfmpegErrorClassifier.Classify(
                            ExportStage.Encoding,
                            attemptId,
                            processExitCode: exitCode,
                            processStartException: null,
                            isTimeout: false,
                            isCancellation: false,
                            collector: collector,
                            earlierAttempts: earlierAttempts);

                        earlierAttempts.Add(attemptFailure);
                        LastFailure = attemptFailure;
                        FailureDetail = attemptFailure.FormatDiagnosticReport();
                        lastError = attemptFailure.Summary;
                        CoreLogger.Fail("FFmpeg", $"Attempt #{attemptCounter} failed (exit {exitCode}): {attemptFailure.Summary}");
                        var failureDiags = collector.GetDiagnosticLines();
                        if (failureDiags.Count > 0)
                            CoreLogger.Fail("FFmpeg", $"FFmpeg diagnostic lines:\n{string.Join("\n", failureDiags)}");

                        if (videoPipeline.UsesGpuFrames && !_isCanceled && !cancellationToken.IsCancellationRequested)
                        {
                            gpuFiltersDisabled = true;
                            CoreLogger.Info("FFmpeg", "GPU video processing failed. Retrying the original effects with the same hardware encoder.");
                            continue;
                        }

                        if (useCuda && !_isCanceled)
                        {
                            var fallbacks = encoderMgr.GetFallbackList(currentEncoder, true);
                            if (fallbacks.Count > 0)
                            {
                                currentEncoder = fallbacks[0];
                                CoreLogger.Info("FFmpeg", $"Retrying with fallback encoder: {currentEncoder}.");
                                continue;
                            }
                        }
                        return false;
                        }
                        finally
                        {
                            if (!disposedByGuard)
                            {
                                TakeCurrentProcess();
                                try { proc.Dispose(); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }
                            }
                        }
                    }
                }

                string bestPath = corePath + ".best";
                long bestSize = 0;
                bool haveBest = false;

                int? currentBitrate = videoBitrateKbps;
                bool sizeTargetMet = !targetMb.HasValue;
                long finalActualSize = 0;
                long finalTargetSize = targetMb.HasValue ? (long)(targetMb.Value * 1024 * 1024) : 0;

                try
                {
                    for (int attempt = 1; attempt <= 2; attempt++)
                    {
                        if (File.Exists(corePath)) File.Delete(corePath);
                        CleanupTwoPassArtifacts(twoPassMasterPath, twoPassLogPrefix);

                        success = await RunFfmpegOnce(HardwareStrategy != "CPU", currentBitrate, attempt);

                        if (_isCanceled || cancellationToken.IsCancellationRequested)
                        {
                            success = false;
                            break;
                        }

                        if (!success)
                        {
                            if (haveBest)
                            {
                                CoreLogger.Fail("FFmpeg",
                                    "Size-target retry failed — delivering the earlier successful render instead of failing the export.");
                                if (File.Exists(corePath)) { try { File.Delete(corePath); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); } }

                                try
                                {
                                    File.Move(bestPath, corePath, overwrite: true);
                                    haveBest = false;
                                    finalActualSize = bestSize;
                                    success = true;
                                    sizeTargetMet = false;
                                }
                                catch (Exception ex)
                                {
                                    CoreLogger.Fail("FFmpeg",
                                        $"Could not restore the preserved render ({ex.Message}) — reporting the export as failed.");
                                    FailureDetail ??= $"The retry failed and the preserved render could not be restored: {ex.Message}";
                                }
                            }
                            break;
                        }

                        if (!targetMb.HasValue) break;

                        finalActualSize = File.Exists(corePath) ? new FileInfo(corePath).Length : 0;
                        double variance = finalTargetSize * 0.05;

                        if (Math.Abs(finalActualSize - finalTargetSize) <= variance)
                        {
                            sizeTargetMet = true;
                            break;
                        }

                        if (twoPassProducedResult)
                        {
                            CoreLogger.Info("FFmpeg",
                                $"Two-pass landed at {finalActualSize / 1048576.0:F2} MB against a {finalTargetSize / 1048576.0:F2} MB target " +
                                "(outside the 5% band). Accepting it — a blind bitrate-scaling retry cannot beat a real complexity map.");
                            break;
                        }

                        if (attempt >= 2)
                        {
                            if (haveBest &&
                                Math.Abs(bestSize - finalTargetSize) < Math.Abs(finalActualSize - finalTargetSize))
                            {
                                CoreLogger.Info("FFmpeg",
                                    $"Retry landed further from the target ({finalActualSize / 1048576.0:F2} MB vs {bestSize / 1048576.0:F2} MB) — keeping the first render.");

                                try
                                {
                                    try { File.Delete(corePath); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }
                                    File.Move(bestPath, corePath, overwrite: true);
                                    haveBest = false;
                                    finalActualSize = bestSize;
                                }
                                catch (Exception ex)
                                {
                                    CoreLogger.Fail("FFmpeg",
                                        $"Could not swap in the closer render ({ex.Message}) — delivering the retry instead.");

                                    if (!File.Exists(corePath) && File.Exists(bestPath))
                                    {
                                        try
                                        {
                                            File.Move(bestPath, corePath, overwrite: true);
                                            haveBest = false;
                                            finalActualSize = bestSize;
                                        }
                                        catch (Exception ex2)
                                        {
                                            CoreLogger.Fail("FFmpeg", $"Recovery move also failed: {ex2.Message}");
                                            success = false;
                                            FailureDetail ??= $"Both renders became unavailable while selecting the closest size match: {ex2.Message}";
                                        }
                                    }
                                }
                            }
                            break;
                        }

                        if (finalActualSize <= 0 || !currentBitrate.HasValue)
                        {
                            break;
                        }

                        try
                        {
                            if (File.Exists(bestPath)) File.Delete(bestPath);
                            File.Move(corePath, bestPath);
                            bestSize = finalActualSize;
                            haveBest = true;
                        }
                        catch (Exception ex)
                        {
                            CoreLogger.Fail("FFmpeg",
                                $"Could not preserve the first render before retrying ({ex.Message}) — delivering it as-is.");
                            break;
                        }

                        currentBitrate = (int)(currentBitrate.Value * ((double)finalTargetSize / finalActualSize));
                    }
                }
                finally
                {
                    if (File.Exists(bestPath)) { try { File.Delete(bestPath); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); } }
                }

                if (!success)
                {
                    if (_isCanceled || cancellationToken.IsCancellationRequested)
                    {
                        FailureDetail = null;
                        LastFailure = null;
                        CoreLogger.Info("Process", StoppedLogLine(AudioPreviewOutputPath));
                        EmitFinished(false, CancelledMessage);
                        return;
                    }

                    if (LastFailure == null)
                    {
                        LastFailure = FfmpegErrorClassifier.Classify(
                            ExportStage.Encoding,
                            new ExportAttemptIdentity { AttemptIndex = attemptCounter > 0 ? attemptCounter : 1, Operation = "SinglePassEncode", Encoder = lastAttemptedEncoder },
                            processExitCode: null,
                            processStartException: null,
                            isTimeout: false,
                            isCancellation: false,
                            explicitLines: [lastError],
                            earlierAttempts: earlierAttempts);
                        FailureDetail = LastFailure.FormatDiagnosticReport();
                    }

                    EmitFinished(false, LastFailure.Summary);
                    return;
                }

                if (targetMb.HasValue && !sizeTargetMet)
                {
                    double actualMb = finalActualSize / 1024.0 / 1024.0;
                    CoreLogger.Fail("FFmpeg", $"Export size target not met after retries. Target={targetMb.Value:F2} MB, actual={actualMb:F2} MB. Delivering closest render.");
                }

                EmitProgress(2, "Finalizing", 97);
                string outputDir = ResolveOutputDirectory();
                string finalOutput = string.Empty;

                try
                {
                    finalOutput = ResolveOutputPath(outputDir, OutputBaseName);
                    await FinalOutputCommit.MoveAsync(corePath, finalOutput, overwrite: true).ConfigureAwait(false);
                }
                catch (Exception copyEx)
                {
                    try
                    {
                        if (finalOutput.Length > 0 && File.Exists(finalOutput) && new FileInfo(finalOutput).Length == 0)
                        {
                            File.Delete(finalOutput);
                        }
                    }
                    catch (System.Exception ex) { CoreLogger.Swallowed(ex); }

                    string? rescued = TryRescueFinishedRender(corePath);

                    CoreLogger.Fail("Output",
                        $"The finished render could not be saved to the destination: {copyEx.Message}");
                    CoreLogger.Debug("Output", $"Destination was: {(finalOutput.Length > 0 ? finalOutput : outputDir)}");

                    LastFailure = new ExportFailure
                    {
                        Category = ExportFailureCategory.DestinationError,
                        Stage = ExportStage.Finalizing,
                        Attempt = new ExportAttemptIdentity { AttemptIndex = 1, Operation = "SaveOutput", Description = "Copy render to destination" },
                        Summary = "Your video finished encoding, but it could not be saved to the destination folder.",
                        SpecificCause = copyEx.Message,
                        DiagnosticLines = [copyEx.ToString()]
                    };

                    if (rescued != null)
                    {
                        CoreLogger.Info("Output", $"Finished render preserved at: {Path.GetFileName(rescued)}");
                        CoreLogger.Debug("Output", $"Preserved render full path: {rescued}");
                        FailureDetail =
                            $"The video finished encoding but could not be written to the destination folder.{Environment.NewLine}" +
                            $"Reason: {copyEx.Message}{Environment.NewLine}" +
                            $"Your finished video has NOT been lost — it is here:{Environment.NewLine}{rescued}";
                        EmitFinished(false,
                            "Your video finished, but it could not be saved to the destination folder. " +
                            "It has been kept safe — see the details for where to find it.");
                    }
                    else
                    {
                        FailureDetail =
                            $"The video finished encoding but could not be written to the destination folder, " +
                            $"and the temporary copy could not be preserved either.{Environment.NewLine}Reason: {copyEx.Message}";
                        EmitFinished(false, "Your video finished, but it could not be saved to the destination folder.");
                    }
                    return;
                }

                if (ThumbnailPosMs > 0)
                {
                    EmitProgress(2, "Generating Thumbnail", 98);
                    string thumbnailOutput = Path.Combine(tempJobDir, Path.GetFileNameWithoutExtension(finalOutput) + "_thumbnail.jpg");
                    double extractTargetSec = granularTimeMapper != null
                        ? Math.Max(0.0, granularTimeMapper(ThumbnailPosMs / 1000.0))
                        : Math.Max(0.0, (ThumbnailPosMs - actualExtractStartMs) / 1000.0 / Math.Max(0.001, SpeedFactor));
                    if (introDurationSec > 0.0)
                    {
                        extractTargetSec += introDurationSec;
                    }

                    extractTargetSec += MemeTimeInsertedBefore(extractTargetSec, landsAfter: true);
                    string targetStr = extractTargetSec.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);

                    var thumbArgs = new List<string>
                    {
                        "-y", "-hide_banner",
                        "-ss", targetStr,
                        "-i", finalOutput,
                        "-vframes", "1",
                        "-q:v", "2",
                        thumbnailOutput
                    };
                    CoreLogger.Debug("Thumbnail", $"Executing: {_ffmpegPath} {FormatForLog(thumbArgs)}");

                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = _ffmpegPath,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    foreach (string arg in thumbArgs) psi.ArgumentList.Add(arg);

                    try
                    {
                        using var p = System.Diagnostics.Process.Start(psi);
                        if (p == null)
                        {
                            CompletionWarning = "The preview thumbnail could not be created (FFmpeg would not start).";
                            CoreLogger.Fail("Thumbnail", "Process.Start returned null for the thumbnail grab.");
                        }
                        else
                        {
                            SetCurrentProcess(p);
                            try { ChildProcessTracker.AddProcess(p); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }
                            using var thumbReg = cancellationToken.Register(() =>
                                GracefulProcessTerminator.Terminate(
                                    p, "Thumbnail", attemptQuitCommand: false, cooperativeGraceMs: 0));

                            var thumbErrTask = Task.Run(async () =>
                            {
                                var q = new System.Collections.Generic.Queue<string>(400);
                                using var reader = p.StandardError;
                                string? line;
                                while (!cancellationToken.IsCancellationRequested && (line = await reader.ReadLineAsync(cancellationToken)) != null)
                                {
                                    if (line != null)
                                    {
                                        q.Enqueue(line);
                                        if (q.Count > 400) q.Dequeue();
                                    }
                                }
                                return string.Join("\n", q);
                            }, cancellationToken);

                            try { await p.WaitForExitAsync(cancellationToken); }
                            catch (OperationCanceledException swallowed8)
                            {
                                global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Swallowed(swallowed8);
                            }

                            string thumbErr = string.Empty;
                            try { thumbErr = await thumbErrTask; } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }

                            int thumbExit = ReadExitCodeSafely(p, "Thumbnail", graceMs: 2000);
                            TakeCurrentProcess();
                            bool thumbWritten = File.Exists(thumbnailOutput) && new FileInfo(thumbnailOutput).Length > 0;

                            if (thumbExit == 0 && thumbWritten)
                            {
                                CoreLogger.Info("Thumbnail", $"Thumbnail written: {Path.GetFileName(thumbnailOutput)}");
                            }
                            else if (!_isCanceled && !cancellationToken.IsCancellationRequested)
                            {
                                CompletionWarning =
                                    "Your video was exported, but the preview thumbnail could not be created.";
                                CoreLogger.Fail("Thumbnail",
                                    $"Thumbnail grab failed (exit {thumbExit}, file written: {thumbWritten}).");
                                if (!string.IsNullOrWhiteSpace(thumbErr))
                                    CoreLogger.Fail("Thumbnail", $"FFmpeg stderr:\n{thumbErr.Trim()}");

                                if (File.Exists(thumbnailOutput) && new FileInfo(thumbnailOutput).Length == 0)
                                {
                                    try { File.Delete(thumbnailOutput); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        CompletionWarning =
                            "Your video was exported, but the preview thumbnail could not be created.";
                        CoreLogger.Fail("Thumbnail", $"Thumbnail grab threw: {ex.Message}");
                    }
                }
                pipelineStopwatch.Stop();
                CoreLogger.Info("Process", $"Pipeline completed in {pipelineStopwatch.Elapsed.TotalSeconds:F1}s. Output: {finalOutput}");
                EmitProgress(2, "Complete", 100);
                EmitFinished(true, finalOutput);
            }
            finally
            {
                await AwaitActiveShutdownAsync();
                try { if (Directory.Exists(tempJobDir)) Directory.Delete(tempJobDir, true); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }
            }
        }
        catch (OperationCanceledException)
        {
            _isCanceled = true;
            FailureDetail = null;
            LastFailure = null;
            CoreLogger.Info("Process", StoppedLogLine(AudioPreviewOutputPath));
            EmitFinished(false, CancelledMessage);
        }
        catch (Exception ex)
        {
            if (_isCanceled || cancellationToken.IsCancellationRequested)
            {
                FailureDetail = null;
                LastFailure = null;
                CoreLogger.Info("Process", $"{StoppedLogLine(AudioPreviewOutputPath)} (during: {ex.Message})");
                EmitFinished(false, CancelledMessage);
                return;
            }

            CoreLogger.Fail("Process", $"Pipeline failed with exception: {ex.Message}");
            CoreLogger.Debug("Process", $"Pipeline failed with exception detail: {ex}");
            LastFailure = FfmpegErrorClassifier.ClassifyException(ex, ExportStage.Encoding,
                new ExportAttemptIdentity { AttemptIndex = attemptCounter > 0 ? attemptCounter : 1, Operation = "Pipeline", Description = "Export pipeline execution" },
                earlierAttempts);
            FailureDetail = LastFailure.FormatDiagnosticReport();
            EmitFinished(false, LastFailure.Summary);
        }
        finally
        {
            try { cancelMirror.Dispose(); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }

            if (!_finishEmitted)
            {
                CoreLogger.Fail("Process", "Export pipeline ended without reporting a result — reporting failure so the UI cannot hang.");
                EmitFinished(false, _isCanceled ? CancelledMessage : "The export stopped unexpectedly.");
            }
        }
    }

    private string ResolveOutputDirectory()
    {
        if (!string.IsNullOrWhiteSpace(OutputDirectory))
        {
            return OutputDirectory!;
        }

        string? downloads = KnownFolders.GetDownloads();
        if (!string.IsNullOrWhiteSpace(downloads))
        {
            return downloads!;
        }

        CoreLogger.Fail("Output",
            "No output folder was supplied and Downloads could not be resolved — falling back to the user profile.");
        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private string? TryRescueFinishedRender(string corePath)
        => RescuedOutputPath.TryRescue(
            corePath,
            _paths.TempDirectory,
            OutputFileNaming.MainRecoveredPrefix,
            "Output",
            "Could not preserve the finished render");

    private static string ResolveOutputPath(string outputDir, string? baseName)
    {
        Directory.CreateDirectory(outputDir);
        string safeBase = OutputFileNaming.Sanitize(baseName, OutputFileNaming.MainDefaultBaseName);

        const int MaxIndex = 10000;
        for (int idx = 1; idx <= MaxIndex; idx++)
        {
            string path = Path.Combine(outputDir, OutputFileNaming.NumberedFileName(safeBase, idx));
            try
            {
                using var reserve = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                return path;
            }
            catch (IOException swallowed4)
            {
                global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Swallowed(swallowed4);
            }
        }

        throw new IOException(
            $"Could not reserve an output filename in '{outputDir}' after {MaxIndex} attempts. " +
            "The folder may be full, read-only, or unavailable.");
    }

    private static string FormatForLog(IEnumerable<string> args) => ProcessArgs.FormatForLog(args);

    private void EmitFinished(bool success, string message)
        => _lifetime.EmitFinished(Finished, success, message);

    private async Task<bool> RunTwoPassTailAsync(
        string masterPath,
        string finalPath,
        string passLogPrefix,
        int videoBitrateKbps,
        double totalOutputDurationSec,
        double pass1Floor,
        double pass1Ceiling,
        double pass2Ceiling,
        CancellationToken cancellationToken)
    {
        var pass1 = new List<string> { "-y", "-hide_banner", "-progress", "pipe:1", "-i", masterPath };
        pass1.AddRange(TwoPassEncoding.PassArgs(videoBitrateKbps, 1, passLogPrefix));
        pass1.AddRange(["-an", "-sn", "-dn", "-f", "null", "NUL"]);

        if (!await RunPassAsync(pass1, "Analyzing Video (2 of 3)", totalOutputDurationSec,
                                pass1Floor, pass1Ceiling, cancellationToken))
        {
            return false;
        }

        var pass2 = new List<string> { "-y", "-hide_banner", "-progress", "pipe:1", "-i", masterPath };
        pass2.AddRange(TwoPassEncoding.PassArgs(videoBitrateKbps, 2, passLogPrefix));
        pass2.AddRange(["-c:a", "copy", ..IntroTag.OutputArgs(_exportTiming), finalPath]);

        if (!await RunPassAsync(pass2, "Encoding Video (3 of 3)", totalOutputDurationSec,
                                pass1Ceiling, pass2Ceiling, cancellationToken))
        {
            return false;
        }

        return File.Exists(finalPath) && new FileInfo(finalPath).Length > 0;
    }

    private async Task<bool> RunPassAsync(
        List<string> args, string phaseTitle, double totalOutputDurationSec,
        double floor, double ceiling, CancellationToken cancellationToken)
    {
        CoreLogger.Info("FFmpeg", $"Two-pass: {phaseTitle}.");
        CoreLogger.Debug("FFmpeg", $"Two-pass command:\n{_ffmpegPath} {FormatForLog(args)}");

        var psi = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);

        var proc = Process.Start(psi);
        if (proc == null)
        {
            CoreLogger.Fail("FFmpeg", $"Two-pass: could not start FFmpeg for {phaseTitle}.");
            return false;
        }

        SetCurrentProcess(proc);

        try
        {
            try { ChildProcessTracker.AddProcess(proc); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }

            using var reg = cancellationToken.Register(
                () => BeginCooperativeShutdown(proc, "FFmpeg", attemptQuitCommand: true));

            var progressTask = Task.Run(async () =>
            {
                using var reader = proc.StandardOutput;
                string? line;
                while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    if (line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12), out long outTimeUs))
                    {
                        if (totalOutputDurationSec > 0)
                        {
                            double frac = Math.Clamp(outTimeUs / 1_000_000.0 / totalOutputDurationSec, 0.0, 1.0);
                            EmitProgress(2, phaseTitle, (int)Math.Round(floor + frac * (ceiling - floor)));
                        }
                    }
                    else if (line.StartsWith("speed="))
                    {
                        string v = line[6..].Trim();
                        if (v.Length > 0 && v != "N/A") LastReportedSpeed = v;
                    }
                }
            });

            var collector = new FfmpegDiagnosticCollector();
            var stderrTask = Task.Run(async () =>
            {
                using var reader = proc.StandardError;
                string? line;
                while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    collector.AddStderrLine(line);
                }
            });

            bool tailCanceled = false;
            try { await proc.WaitForExitAsync(cancellationToken); }
            catch (OperationCanceledException swallowed6)
            {
                tailCanceled = true;
                global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Swallowed(swallowed6);
            }

            try { await Task.WhenAll(progressTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException swallowed9)
            {
                global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Swallowed(swallowed9);
            }
            catch (TimeoutException) { CoreLogger.Warn("FFmpeg", "Two-pass reader drain timed out after 5s; continuing teardown."); }
            catch (System.Exception ex) { CoreLogger.Swallowed(ex); }

            await AwaitActiveShutdownAsync();

            if (tailCanceled) return false;

            int exitCode = ReadExitCodeSafely(proc, "FFmpeg");
            if (exitCode == 0) return true;

            var passFailure = FfmpegErrorClassifier.Classify(
                ExportStage.TwoPassTail,
                new ExportAttemptIdentity { AttemptIndex = 1, Operation = phaseTitle, Description = $"Two-pass tail ({phaseTitle})" },
                processExitCode: exitCode,
                processStartException: null,
                isTimeout: false,
                isCancellation: _isCanceled || cancellationToken.IsCancellationRequested,
                collector: collector);

            LastFailure = passFailure;
            FailureDetail = passFailure.FormatDiagnosticReport();
            CoreLogger.Fail("FFmpeg", $"Two-pass {phaseTitle} failed (exit {exitCode}): {passFailure.Summary}");
            var passDiags = collector.GetDiagnosticLines();
            if (passDiags.Count > 0)
                CoreLogger.Fail("FFmpeg", $"FFmpeg diagnostic lines:\n{string.Join("\n", passDiags)}");
            return false;
        }
        finally
        {
            TakeCurrentProcess();
            proc.Dispose();
        }
    }

    private static void CleanupTwoPassArtifacts(string masterPath, string passLogPrefix)
        => TwoPassEncoding.Cleanup(masterPath, passLogPrefix);

    private async Task<double?> RunNvencComplexityProbeAsync(
        double extractStartMs, double extractEndMs, string outputResolution, string targetFps,
        CancellationToken cancellationToken)
    {
        double extractSec = (extractEndMs - extractStartMs) / 1000.0;
        if (extractSec < 2.0 || string.IsNullOrEmpty(InputPath) || !File.Exists(InputPath)) return null;

        double probeSec = Math.Min(5.0, extractSec);
        double probeStartSec = extractStartMs / 1000.0 + (extractSec - probeSec) / 2.0;

        int width = 1920, height = 1080;
        string[] dims = (outputResolution ?? "").Split('x');
        if (dims.Length == 2 &&
            int.TryParse(dims[0], out int w) && int.TryParse(dims[1], out int h) &&
            w > 0 && h > 0)
        {
            width = w;
            height = h;
        }

        double fps = 60.0;
        string fpsExpr = string.IsNullOrWhiteSpace(targetFps) ? "60" : targetFps.Trim();
        int slash = fpsExpr.IndexOf('/');
        string fpsNum = slash > 0 ? fpsExpr[..slash] : fpsExpr;
        string fpsDen = slash > 0 ? fpsExpr[(slash + 1)..] : "1";
        if (double.TryParse(fpsNum, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double num) &&
            double.TryParse(fpsDen, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double den) &&
            den > 0 && num / den > 1.0 && num / den <= 240.0)
        {
            fps = num / den;
        }

        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var args = new List<string>
        {
            "-y", "-hide_banner",
            "-ss", Math.Max(0, probeStartSec).ToString("F3", ci),
            "-t", probeSec.ToString("F3", ci),
            "-i", InputPath,
            "-vf", $"fps={targetFps},scale={width}:{height},setsar=1,format=yuv420p",
            "-c:v", "h264_nvenc",
            "-preset", "p7", "-tune", "hq",
            "-rc", "vbr", "-cq", "20", "-multipass", "disabled",
            "-spatial-aq", "1", "-temporal-aq", "1",
            "-an", "-sn", "-dn",
            "-f", "null", "-"
        };

        LastComplexityProbeCommandLine = $"{_ffmpegPath} {FormatForLog(args)}";
        CoreLogger.Info("FFmpeg",
            $"PROBE_01: sampling the middle {probeSec:F1}s at {width}x{height}@{fps:F0} through h264_nvenc CQ 20 " +
            "(software decode, null muxer, no hwaccel flags).");
        CoreLogger.Debug("FFmpeg", $"PROBE_01 command: {LastComplexityProbeCommandLine}");
        EmitProgress(1, "Probing Clip Complexity (NVENC)", 0);

        var psi = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi);
        if (process == null) return null;

        try { ChildProcessTracker.AddProcess(process); } catch (System.Exception ex) { CoreLogger.Swallowed(ex); }

        using var probeKill = cancellationToken.Register(() =>
            GracefulProcessTerminator.Terminate(
                process, "FFmpeg", attemptQuitCommand: false, cooperativeGraceMs: 0));

        var lastLines = new Queue<string>(100);
        using var reader = process.StandardError;
        string? line;
        while (!cancellationToken.IsCancellationRequested && (line = await reader.ReadLineAsync(cancellationToken)) != null)
        {
            if (line == null) continue;

            lastLines.Enqueue(line);
            if (lastLines.Count > 100) lastLines.Dequeue();

            int timeIdx = line.IndexOf("time=");
            if (timeIdx != -1)
            {
                int endIdx = line.IndexOf(" ", timeIdx);
                if (endIdx == -1) endIdx = line.Length;
                string timeStr = line.Substring(timeIdx + 5, endIdx - (timeIdx + 5));
                if (TimeSpan.TryParse(timeStr, out TimeSpan ts))
                {
                    int percent = probeSec > 0 ? (int)Math.Clamp(ts.TotalSeconds / probeSec * 100, 0, 100) : 0;
                    EmitProgress(1, "Probing Clip Complexity (NVENC)",
                        (int)Math.Round(percent / 100.0 * AnalysisBandMax));
                }
            }
        }

        try { await process.WaitForExitAsync(cancellationToken); }
        catch (OperationCanceledException swallowed2)
        {
            global::FreeVideoStudio.Core.Infrastructure.CoreLogger.Swallowed(swallowed2);
            return null;
        }

        if (_isCanceled || cancellationToken.IsCancellationRequested) return null;

        if (process.ExitCode != 0)
        {
            CoreLogger.Info("FFmpeg",
                $"PROBE_01 complexity probe failed (exit {process.ExitCode}) — keeping the budget-derived bitrate. " +
                "The size-retry loop remains the safety net.");
            return null;
        }

        string stdErr = string.Join("\n", lastLines);

        double kib = 0;
        var videoMatches = System.Text.RegularExpressions.Regex.Matches(stdErr, @"video:\s*([\d.]+)\s*[kK]i?B");
        if (videoMatches.Count == 0 ||
            !double.TryParse(videoMatches[^1].Groups[1].Value, System.Globalization.NumberStyles.Float, ci, out kib))
        {
            CoreLogger.Info("FFmpeg", "PROBE_01 could not parse the probe's video size from ffmpeg output.");
            return null;
        }

        long frames = 0;
        var frameMatches = System.Text.RegularExpressions.Regex.Matches(stdErr, @"frame=\s*(\d+)");
        if (frameMatches.Count > 0)
        {
            long.TryParse(frameMatches[^1].Groups[1].Value, out frames);
        }

        double measuredSec = frames / fps;
        if (kib <= 0 || frames <= 0 || measuredSec < 0.5)
        {
            CoreLogger.Info("FFmpeg",
                $"PROBE_01 measurement was degenerate ({kib:F0} KiB, {frames} frames) — keeping the budget-derived bitrate.");
            return null;
        }

        double appetiteBps = kib * 1024.0 * 8.0 / measuredSec;
        return appetiteBps > 0 ? appetiteBps : null;
    }

    private List<VoiceOverTake> GetEffectiveVoiceOverTakes()
    {
        if (VoiceOverTakes != null && VoiceOverTakes.Count > 0)
            return VoiceOverTakes;
        if (!string.IsNullOrEmpty(VoiceOverWavPath))
            return [new VoiceOverTake(VoiceOverWavPath, VoiceOverStartSec)];
        return [];
    }

    public void Dispose() => _lifetime.DisposeJob();
}

public readonly record struct SpeechSpan(double StartSec, double EndSec);

public record VoiceOverTake(string Path, double StartSec, double OutputOffsetSec = 0,
    double? DurationSec = null, double? RecordedEndSec = null, string? TimingSignature = null,
    bool NeedsTimingReview = false, double Gain = 1.0, double? GameDip = null, IReadOnlyList<SpeechSpan>? Spans = null,
    bool Carve = false)
{
    public bool IsNarration => GameDip.HasValue;
    public bool Ducks => GameDip is > 0;
    public bool Protects => IsNarration && (Ducks || Carve);
}
