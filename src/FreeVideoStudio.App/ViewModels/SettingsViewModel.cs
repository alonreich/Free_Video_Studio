using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using Avalonia.Input;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.ViewModels;

public enum SettingsSection { General, Editing, Files, Sound, Shortcuts, Ai, About }

public sealed partial class SettingsViewModel : ViewModelBase
{
    public static readonly string[] ThemeChoices = { "Match Windows", "Dark", "Light" };
    public static readonly string[] FontScaleNames = { "80%", "90%", "95%", "Normal (100%)", "112%", "125%" };

    public static readonly (string Label, EncoderPreference Value)[] EncoderChoices =
    {
        ("Automatic (recommended)", EncoderPreference.Auto),
        ("NVIDIA graphics card", EncoderPreference.NVIDIA),
        ("AMD graphics card", EncoderPreference.AMD),
        ("Intel built-in graphics", EncoderPreference.INTEL),
        ("Processor only (slowest)", EncoderPreference.CPU),
    };

    public static readonly int[] ClearSoundStrengths = { 25, SidechainCompressNode.DefaultStrength, 75 };

    private AppSettings _p;
    private string _gemini = "", _claude = "", _openAi = "";
    private string _musicFolder = "";
    private AppSettings _open;
    private string _savedKeys = "";
    private string _openMusic = "";

    internal const string MergeTag = "SETMERGE_01";
    internal const string InstantSaveTag = "SETINSTANT_01";
    internal const string QualityDefaultTag = "SETQUALITYDEF_01";

    public SettingsViewModel(AppSettings source, string musicFolder, IReadOnlyList<string>? gameProfiles = null)
    {
        GameProfiles = gameProfiles?.ToList() ?? new List<string>();
        QualityNames = QualityLadder.Tiers.Select(t => t.Name).ToList();
        KeyBindRows = new ObservableCollection<KeyBindRowViewModel>(KeyBindRowViewModel.CreateAll());
        IncreaseFontCommand = new RelayCommand(() => FontScaleIndex++);
        DecreaseFontCommand = new RelayCommand(() => FontScaleIndex--);

        EncoderItems = EncoderChoices.Select(c => new EncoderChoiceItem(c.Label, c.Value.ToString())).ToList();
        _p = Clone(source);
        _p.EnsureAiDefault();
        foreach (var sec in SavedSections) CopySection(Clone(_p), _p, sec);
        _gemini = source.GeminiApiKey ?? "";
        _claude = source.ClaudeApiKey ?? "";
        _openAi = source.OpenAiApiKey ?? "";
        _musicFolder = musicFolder ?? "";
        _open = Clone(_p);
        _savedKeys = KeysMark();
        _openMusic = _musicFolder;
        SyncFromPending();
    }

    public bool SavedInstantly { get; private set; }

    internal void MarkSavedInstantly() => SavedInstantly = true;

    private string KeysMark() => _gemini.Trim() + "\u0001" + _claude.Trim() + "\u0001" + _openAi.Trim();

    internal AppSettings P => _p;

    public event Action? Reloaded;

    public int ThemeIndex
    {
        get => (int)_p.ThemeMode;
        set { if (value < 0 || value > 2 || (int)_p.ThemeMode == value) return; _p.ThemeMode = (ThemeMode)value; OnPropertyChanged(); }
    }

    public int FontScaleIndex
    {
        get => (int)_p.FontScale;
        set
        {
            value = Math.Clamp(value, 0, FontScaleNames.Length - 1);
            if ((int)_p.FontScale == value) return;
            _p.FontScale = (FontScale)value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FontScaleLabel));
            OnPropertyChanged(nameof(CanIncreaseFont));
            OnPropertyChanged(nameof(CanDecreaseFont));
        }
    }
    public string FontScaleLabel => FontScaleNames[Math.Clamp((int)_p.FontScale, 0, FontScaleNames.Length - 1)];
    public bool CanIncreaseFont => (int)_p.FontScale < FontScaleNames.Length - 1;
    public bool CanDecreaseFont => (int)_p.FontScale > 0;
    public ICommand IncreaseFontCommand { get; }
    public ICommand DecreaseFontCommand { get; }

    public int UpdateMode
    {
        get => !_p.AutoUpdateChecks ? 2 : _p.AutoDownloadUpdates ? 0 : 1;
        set
        {
            if (value < 0 || value > 2 || value == UpdateMode) return;
            _p.AutoUpdateChecks = value != 2;
            if (value != 2) _p.AutoDownloadUpdates = value == 0;
            OnPropertyChanged(nameof(UpdateAuto)); OnPropertyChanged(nameof(UpdateNotify)); OnPropertyChanged(nameof(UpdateNever));
            OnPropertyChanged(nameof(AutoUpdateChecks));
        }
    }
    public bool UpdateAuto { get => UpdateMode == 0; set { if (value) UpdateMode = 0; } }
    public bool UpdateNotify { get => UpdateMode == 1; set { if (value) UpdateMode = 1; } }
    public bool UpdateNever { get => UpdateMode == 2; set { if (value) UpdateMode = 2; } }

    public bool AutoUpdateChecks => _p.AutoUpdateChecks;

    public double UiSoundVolume
    {
        get => _p.UiSoundsEnabled ? _p.UiSoundVolume : 0;
        set
        {
            int v = (int)Math.Clamp(Math.Round(value), 0, 100);
            if (v == (int)UiSoundVolume) return;
            _p.UiSoundsEnabled = v > 0;
            if (v > 0) _p.UiSoundVolume = v;
            OnPropertyChanged(); OnPropertyChanged(nameof(UiSoundVolumeLabel));
        }
    }
    public IReadOnlyList<string> PreviewStartLabels { get; } = new[] { "One third in", "Halfway", "Two thirds in (recommended)" };

    public int PreviewStartIndex
    {
        get => (int)PreviewStartPoints.Normalize(_p.BrowserPreviewStart);
        set
        {
            if (value < 0 || value >= PreviewStartLabels.Count || value == PreviewStartIndex) return;
            _p.BrowserPreviewStart = (PreviewStartPoint)value;
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<string> UiSoundStyleLabels { get; } = new[] { "Current", "Soft", "Crisp" };

    public UiSoundStyle SelectedUiSoundStyle => UiSoundEffect.ParseStyle(_p.UiSoundStyle);

    public int UiSoundStyleIndex
    {
        get => (int)SelectedUiSoundStyle;
        set
        {
            if (value < 0 || value >= UiSoundStyleLabels.Count || value == UiSoundStyleIndex) return;
            _p.UiSoundStyle = ((UiSoundStyle)value).ToString();
            OnPropertyChanged();
            UiSoundEffect.PlayCuePreview(UiCue.Click, SelectedUiSoundStyle, (int)UiSoundVolume);
        }
    }

    private IReadOnlyList<UiSoundCueRow>? _uiSoundCues;

    public IReadOnlyList<UiSoundCueRow> UiSoundCues => _uiSoundCues ??= UiSoundEffect.Catalog
        .Select(c => new UiSoundCueRow(c.Cue, c.Label, c.When, () => UiSoundEffect.PlayCuePreview(c.Cue, SelectedUiSoundStyle, (int)UiSoundVolume)))
        .ToList();

    public string UiSoundVolumeLabel => _p.UiSoundsEnabled && _p.UiSoundVolume > 0 ? $"{_p.UiSoundVolume}%" : "Off";

    public int EncoderIndex
    {
        get { int i = Array.FindIndex(EncoderChoices, c => c.Value == _p.VideoEncoderOverride); return i < 0 ? 0 : i; }
        set { if (value < 0 || value >= EncoderChoices.Length || value == EncoderIndex) return; _p.VideoEncoderOverride = EncoderChoices[value].Value; OnPropertyChanged(); OnPropertyChanged(nameof(EncoderSummary)); }
    }

    public List<EncoderChoiceItem> EncoderItems { get; }

    private IReadOnlyCollection<string>? _detectedChips;

    public void SetDetectedEncoders(IEnumerable<string> ffmpegEncoders)
    {
        var found = ffmpegEncoders.Select(e => e.ToLowerInvariant()).ToList();
        if (found.Count == 0) { MarkEncoderDetectionFailed(); return; }
        var chips = new List<string>();
        if (found.Any(e => e.Contains("nvenc"))) chips.Add("NVIDIA");
        if (found.Any(e => e.Contains("amf"))) chips.Add("AMD");
        if (found.Any(e => e.Contains("qsv"))) chips.Add("INTEL");
        _detectedChips = chips;
        int saved = EncoderIndex;
        for (int i = 0; i < EncoderItems.Count; i++)
        {
            var item = EncoderItems[i];
            bool always = item.Value is "Auto" or "CPU";
            bool present = always || chips.Contains(item.Value, StringComparer.OrdinalIgnoreCase);
            item.IsFound = present;
            item.IsAvailable = present || i == saved;
        }
        OnPropertyChanged(nameof(EncoderSummary));
        OnPropertyChanged(nameof(DetectedChipsLine));
    }

    private bool _chipCheckFailed;

    public void MarkEncoderDetectionFailed()
    {
        _chipCheckFailed = true;
        OnPropertyChanged(nameof(EncoderSummary));
        OnPropertyChanged(nameof(DetectedChipsLine));
    }

    private string FoundChipsText => _chipCheckFailed ? "could not check this computer's video chips"
        : _detectedChips == null ? "checking this computer…"
        : _detectedChips.Count == 0 ? "no graphics-card encoder available"
        : "available: " + string.Join(", ", _detectedChips.Select(c => c == "INTEL" ? "Intel" : c));

    public string EncoderSummary => EncoderChoices[EncoderIndex].Label + " · " + FoundChipsText;

    public string DetectedChipsLine => _detectedChips is { Count: 0 } && !_chipCheckFailed
        ? "On this computer: no graphics-card encoder is available, so videos are made by the processor."
        : "On this computer: " + FoundChipsText + ".";

    public static bool AsksWhenOn(string confirmSetting) => confirmSetting is
        nameof(AppSettings.ConfirmMainAppCancel) or nameof(AppSettings.ConfirmCropToolReset)
        or nameof(AppSettings.ConfirmVoiceOverDeleteTake);

    private static bool AnyRiskyAsk(AppSettings s) =>
        s.ConfirmMainAppCancel || s.ConfirmCropToolReset || s.ConfirmVoiceOverDeleteTake;

    private static void WriteRiskyAsk(AppSettings to, bool on)
    {
        to.ConfirmMainAppCancel = on;
        to.ConfirmCropToolReset = on;
        to.ConfirmVoiceOverDeleteTake = on;
        to.ConfirmMainAppSwitchTool = false;
        to.ConfirmVideoMergerClearAll = false;
        to.ConfirmGranularDeleteSegment = false;
        to.ConfirmGranularClearAll = false;
        to.ConfirmMainAppCut = false;
        to.ConfirmVideoMergerRemove = false;
        to.ConfirmCropToolDelete = false;
        to.ConfirmFinishedDialogExit = false;
    }

    public bool AskBeforeRiskyActions
    {
        get => AnyRiskyAsk(_p);
        set { if (AnyRiskyAsk(_p) == value) return; WriteRiskyAsk(_p, value); OnPropertyChanged(); }
    }

    public List<string> GameProfiles { get; }
    public int GameIndex
    {
        get => GameProfiles.FindIndex(g => string.Equals(g, _p.ActiveMaskOverlay, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (value < 0 || value >= GameProfiles.Count || value == GameIndex) return;
            _p.ActiveMaskOverlay = GameProfiles[value];
            OnPropertyChanged();
            SyncCameraViewToGame();
            RefreshHudElementRows();
        }
    }

    public static AiGameProfile? CameraViewForGame(string? game) => HudElements.GameTypeFromName(game);

    public Func<string, IReadOnlyList<HudElementInfo>>? HudElementSource { get; init; }

    public Func<string, AiGameProfile?>? GameTypeSource { get; init; }

    public ObservableCollection<HudElementDefaultRow> HudElementRows { get; } = new();

    public bool HasHudElementRows => HudElementRows.Count > 0;

    public static IReadOnlyList<string> HudBehaviorNames { get; } = HudElementDefaultRow.BehaviorNames;

    public void RefreshHudElementRows()
    {
        HudElementRows.Clear();
        string profile = _p.ActiveMaskOverlay ?? "";
        IReadOnlyList<HudElementInfo> elements = Array.Empty<HudElementInfo>();
        try { elements = HudElementSource?.Invoke(profile) ?? Array.Empty<HudElementInfo>(); }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException) { RuntimeLog.Swallowed(ex); }
        foreach (HudElementInfo e in elements)
            HudElementRows.Add(new HudElementDefaultRow(_p.Defaults, profile, e.Key, e.Label));
        OnPropertyChanged(nameof(HasHudElementRows));
    }

    public List<string> QualityNames { get; }

    public bool StartLikeLast
    {
        get => IsAllRememberLast(_p.Defaults);
        set
        {
            if (value == StartLikeLast) return;
            var d = _p.Defaults;
            if (value)
            {
                d.SpeedBehavior = ValueDefaultBehavior.RememberLast;
                d.QualityBehavior = ValueDefaultBehavior.RememberLast;
                d.PortraitBehavior = d.ShowTeammatesBehavior = d.EnableFadeBehavior = CheckboxDefaultBehavior.RememberLast;
            }
            else FixStartDefaults(d, d);
            OnPropertyChanged(); OnPropertyChanged(nameof(StartWithDefaults));
            OnPropertyChanged(nameof(DefaultPortrait)); OnPropertyChanged(nameof(DefaultTeammates)); OnPropertyChanged(nameof(DefaultFade));
            OnPropertyChanged(nameof(DefaultSpeed)); OnPropertyChanged(nameof(DefaultSpeedLabel));
            OnPropertyChanged(nameof(QualitySameAsLast)); RaiseQuality();
            RefreshHudElementRows();
        }
    }
    public bool StartWithDefaults { get => !StartLikeLast; set { if (value) StartLikeLast = false; } }

    private static bool IsAllRememberLast(DefaultValues d) =>
        d.SpeedBehavior == ValueDefaultBehavior.RememberLast && d.QualityBehavior == ValueDefaultBehavior.RememberLast
        && d.PortraitBehavior == CheckboxDefaultBehavior.RememberLast && d.ShowTeammatesBehavior == CheckboxDefaultBehavior.RememberLast
        && d.EnableFadeBehavior == CheckboxDefaultBehavior.RememberLast;

    private static void FixStartDefaults(DefaultValues from, DefaultValues to)
    {
        double speed = from.StartSpeed;
        bool qualityLast = from.QualityBehavior == ValueDefaultBehavior.RememberLast;
        int quality = QualityLadder.ClampIndex(from.QualityIndex);
        bool portrait = from.StartPortrait, teammates = from.StartShowTeammates, fade = from.StartEnableFade;
        to.DefaultSpeed = speed;
        to.QualityIndex = quality;
        to.SpeedBehavior = ValueDefaultBehavior.FixedValue;
        to.QualityBehavior = qualityLast ? ValueDefaultBehavior.RememberLast : ValueDefaultBehavior.FixedValue;
        to.PortraitBehavior = portrait ? CheckboxDefaultBehavior.AlwaysOn : CheckboxDefaultBehavior.AlwaysOff;
        to.ShowTeammatesBehavior = teammates ? CheckboxDefaultBehavior.AlwaysOn : CheckboxDefaultBehavior.AlwaysOff;
        to.EnableFadeBehavior = fade ? CheckboxDefaultBehavior.AlwaysOn : CheckboxDefaultBehavior.AlwaysOff;
    }

    public double DefaultSpeed
    {
        get => _p.Defaults.DefaultSpeed;
        set { double v = Math.Round(PlaybackSpeed.Clamp(value), 1); if (Math.Abs(_p.Defaults.DefaultSpeed - v) < 1e-9) return; _p.Defaults.DefaultSpeed = v; OnPropertyChanged(); OnPropertyChanged(nameof(DefaultSpeedLabel)); }
    }
    public string DefaultSpeedLabel => $"{_p.Defaults.DefaultSpeed:0.0}x";

    public static readonly double QualityMaxIndex = QualityLadder.Tiers.Length - 1;

    public bool QualitySameAsLast
    {
        get => _p.Defaults.QualityBehavior == ValueDefaultBehavior.RememberLast;
        set
        {
            if (value == QualitySameAsLast) return;
            var d = _p.Defaults;
            if (!value) d.QualityIndex = QualityLadder.ClampIndex(d.LastQualityIndex);
            d.QualityBehavior = value ? ValueDefaultBehavior.RememberLast : ValueDefaultBehavior.FixedValue;
            OnPropertyChanged();
            RaiseQuality();
        }
    }

    public int QualityIndex
    {
        get => QualityLadder.ClampIndex(QualitySameAsLast ? _p.Defaults.LastQualityIndex : _p.Defaults.QualityIndex);
        set
        {
            if (value < 0) return;
            int v = QualityLadder.ClampIndex(value);
            if (!QualitySameAsLast && _p.Defaults.QualityIndex == v) return;
            bool wasLast = QualitySameAsLast;
            _p.Defaults.QualityIndex = v;
            _p.Defaults.QualityBehavior = ValueDefaultBehavior.FixedValue;
            if (wasLast) OnPropertyChanged(nameof(QualitySameAsLast));
            RaiseQuality();
        }
    }

    public double QualitySliderValue { get => QualityIndex; set => QualityIndex = (int)Math.Round(value); }

    public string QualityLabel => QualitySameAsLast
        ? QualityLadder.Tiers[QualityIndex].Name + " (your last video)"
        : QualityLadder.Tiers[QualityIndex].Name;

    private void RaiseQuality()
    {
        OnPropertyChanged(nameof(QualityIndex));
        OnPropertyChanged(nameof(QualitySliderValue));
        OnPropertyChanged(nameof(QualityLabel));
    }

    public bool DefaultPortrait { get => _p.Defaults.StartPortrait; set => SetFixedCheck(value, d => d.StartPortrait, (d, b) => d.PortraitBehavior = b); }
    public bool DefaultTeammates { get => _p.Defaults.StartShowTeammates; set => SetFixedCheck(value, d => d.StartShowTeammates, (d, b) => d.ShowTeammatesBehavior = b); }
    public bool DefaultFade { get => _p.Defaults.StartEnableFade; set => SetFixedCheck(value, d => d.StartEnableFade, (d, b) => d.EnableFadeBehavior = b); }

    private void SetFixedCheck(bool value, Func<DefaultValues, bool> current, Action<DefaultValues, CheckboxDefaultBehavior> write, [CallerMemberName] string? name = null)
    {
        if (current(_p.Defaults) == value) return;
        write(_p.Defaults, value ? CheckboxDefaultBehavior.AlwaysOn : CheckboxDefaultBehavior.AlwaysOff);
        OnPropertyChanged(name);
    }

    public bool ShowHudSnapshots
    {
        get => _p.ShowHudSnapshots ?? Infrastructure.HudPreviewController.DefaultEnabled;
        set { if (ShowHudSnapshots == value && _p.ShowHudSnapshots != null) return; _p.ShowHudSnapshots = value; OnPropertyChanged(); }
    }

    public bool KeepOverlayTextBetweenVideos { get => _p.KeepOverlayTextBetweenVideos; set { if (_p.KeepOverlayTextBetweenVideos == value) return; _p.KeepOverlayTextBetweenVideos = value; OnPropertyChanged(); } }

    public string SaveFolder
    {
        get => _p.MainOutputDirectory ?? "";
        set
        {
            string v = value ?? "";
            if (string.Equals(_p.MainOutputDirectory ?? "", v, StringComparison.Ordinal) && string.Equals(_p.MergerOutputDirectory ?? "", v, StringComparison.Ordinal)) return;
            _p.MainOutputDirectory = v;
            _p.MergerOutputDirectory = v;
            OnPropertyChanged(); OnPropertyChanged(nameof(SaveFolderDisplay)); OnPropertyChanged(nameof(MergerOutputDirectory));
        }
    }

    public string MergerOutputDirectory => _p.MergerOutputDirectory ?? "";

    public string MainOutputBaseName { get => _p.MainOutputBaseName ?? ""; set { if (_p.MainOutputBaseName == value) return; _p.MainOutputBaseName = value ?? ""; OnPropertyChanged(); OnPropertyChanged(nameof(MainOutputNamePreview)); OnPropertyChanged(nameof(MergerOutputNamePreview)); OnPropertyChanged(nameof(MainOutputNameWarning)); } }

    public string MusicFolder { get => _musicFolder; set { if (_musicFolder == (value ?? "")) return; _musicFolder = value ?? ""; OnPropertyChanged(); OnPropertyChanged(nameof(MusicFolderDisplay)); } }

    public string MemeDirectoryPath { get => _p.MemeDirectoryPath ?? ""; set { if (_p.MemeDirectoryPath == (value ?? "")) return; _p.MemeDirectoryPath = value ?? ""; OnPropertyChanged(); OnPropertyChanged(nameof(MemeFolderDisplay)); } }

    public Func<string> MusicRootProvider { get; set; } = () => MemeDirectory.GetMusicRoot();
    public Func<string> MemeDefaultProvider { get; set; } = () => MemeDirectory.GetDefault();
    public Func<string?> DownloadsProvider { get; set; } = () => FreeVideoStudio.Core.Infrastructure.KnownFolders.GetDownloads();

    public string MusicFolderDisplay => string.IsNullOrWhiteSpace(_musicFolder) ? $"Windows Music folder ({MusicRootProvider()})" : _musicFolder;
    public string MemeFolderDisplay => string.IsNullOrWhiteSpace(_p.MemeDirectoryPath) ? $"Default ({MemeDefaultProvider()})" : _p.MemeDirectoryPath;
    public string SaveFolderDisplay => string.IsNullOrWhiteSpace(_p.MainOutputDirectory)
        ? "Downloads (" + (DownloadsProvider() ?? "not available on this PC") + ")"
        : _p.MainOutputDirectory!;
    public string MainOutputNamePreview => NamePreview(_p.MainOutputBaseName, OutputFileNaming.MainDefaultBaseName);
    public string MergerOutputNamePreview => "Video Merger: " + OutputFileNaming.NumberedFileName(OutputFileNaming.MergerBaseFor(_p.MainOutputBaseName), 1) + ", "
        + OutputFileNaming.NumberedFileName(OutputFileNaming.MergerBaseFor(_p.MainOutputBaseName), 2) + " …";
    public string MainOutputNameWarning => NameWarning(_p.MainOutputBaseName, OutputFileNaming.MainDefaultBaseName);

    internal static string NameWarning(string? typed, string fallback)
    {
        string raw = (typed ?? "").Trim();
        if (raw.Length == 0) return $"The name is empty, so the default name \"{fallback}\" will be used.";
        string safe = OutputFileNaming.Sanitize(typed, fallback);
        if (string.Equals(safe, raw, StringComparison.Ordinal)) return "";
        if (string.Equals(safe, fallback, StringComparison.Ordinal))
            return $"Windows can't use this name, so the default name \"{fallback}\" will be used.";
        return "Some characters Windows doesn't allow in file names will be replaced. The line below shows the real names.";
    }

    private string _outputFilesStatus = "";
    public string OutputFilesStatus { get => _outputFilesStatus; set => SetProperty(ref _outputFilesStatus, value ?? ""); }

    private static string NamePreview(string? baseName, string fallback)
    {
        string safe = OutputFileNaming.Sanitize(baseName, fallback);
        return "Main App: " + OutputFileNaming.NumberedFileName(safe, 1) + ", " +
               OutputFileNaming.NumberedFileName(safe, 2) + ", " +
               OutputFileNaming.NumberedFileName(safe, 3) + " …";
    }

    public IReadOnlyList<string> FreezeSoundLabels { get; } = FreezeSoundEffect.Choices.Select(c => c.Label).ToList();

    public FreezeSound SelectedFreezeSound => FreezeSoundEffect.Parse(_p.FreezeSound);

    public int FreezeSoundIndex
    {
        get
        {
            var sound = SelectedFreezeSound;
            for (int i = 0; i < FreezeSoundEffect.Choices.Count; i++)
                if (FreezeSoundEffect.Choices[i].Sound == sound) return i;
            return 0;
        }
        set
        {
            if (value < 0 || value >= FreezeSoundEffect.Choices.Count || value == FreezeSoundIndex) return;
            _p.FreezeSound = FreezeSoundEffect.Choices[value].Name;
            OnPropertyChanged();
        }
    }

    public int ClearSoundLevel
    {
        get => LevelOf(_p.Defaults);
        set
        {
            if (value < 0 || value > 3 || value == ClearSoundLevel) return;
            WriteLevel(_p.Defaults, value);
            OnPropertyChanged(nameof(ClearOff)); OnPropertyChanged(nameof(ClearGentle)); OnPropertyChanged(nameof(ClearNormal)); OnPropertyChanged(nameof(ClearStrong));
        }
    }
    public bool ClearOff { get => ClearSoundLevel == 0; set { if (value) ClearSoundLevel = 0; } }
    public bool ClearGentle { get => ClearSoundLevel == 1; set { if (value) ClearSoundLevel = 1; } }
    public bool ClearNormal { get => ClearSoundLevel == 2; set { if (value) ClearSoundLevel = 2; } }
    public bool ClearStrong { get => ClearSoundLevel == 3; set { if (value) ClearSoundLevel = 3; } }

    private static int LevelOf(DefaultValues d)
    {
        if (!d.DuckingEnabled && !d.CarvingEnabled) return 0;
        int s = d.DuckingEnabled ? d.DuckingStrength : d.CarvingStrength;
        int best = 0;
        for (int i = 1; i < ClearSoundStrengths.Length; i++)
            if (Math.Abs(ClearSoundStrengths[i] - s) < Math.Abs(ClearSoundStrengths[best] - s)) best = i;
        return best + 1;
    }

    private static void WriteLevel(DefaultValues d, int level)
    {
        bool on = level > 0;
        d.DuckingEnabled = on;
        d.CarvingEnabled = on;
        d.AudioProtection = on;
        if (on) d.DuckingStrength = d.CarvingStrength = ClearSoundStrengths[level - 1];
    }

    public bool LoudAsk { get => LoudMode == 0; set { if (value) LoudMode = 0; } }
    public bool LoudAlways { get => LoudMode == 1; set { if (value) LoudMode = 1; } }
    public bool LoudNever { get => LoudMode == 2; set { if (value) LoudMode = 2; } }
    private int LoudMode
    {
        get => !_p.Defaults.AutoSpikeFlattening || _p.PeakFlatteningPrompt == AudioFixPrompt.NeverApply ? 2
             : _p.PeakFlatteningPrompt == AudioFixPrompt.AlwaysApply ? 1 : 0;
        set
        {
            if (value == LoudMode) return;
            _p.PeakFlatteningPrompt = value switch { 1 => AudioFixPrompt.AlwaysApply, 2 => AudioFixPrompt.NeverApply, _ => AudioFixPrompt.Ask };
            _p.Defaults.AutoSpikeFlattening = value != 2;
            OnPropertyChanged(nameof(LoudAsk)); OnPropertyChanged(nameof(LoudAlways)); OnPropertyChanged(nameof(LoudNever));
        }
    }

    public ObservableCollection<KeyBindRowViewModel> KeyBindRows { get; }

    private string _keyBindStatus = "";
    public string KeyBindStatus { get => _keyBindStatus; set => SetProperty(ref _keyBindStatus, value ?? ""); }

    internal static string? KeyProblem(IEnumerable<KeyBindRowViewModel> rows, KeyBindRowViewModel row, Key key)
    {
        if (KeyBindRowViewModel.IsModifierOnly(key)) return "Press a normal key (letters, numbers, arrows…), not Ctrl, Shift or Alt on its own.";
        if (!row.IsCtrl && key == Key.OemQuestion) return "/ is already used to show the list of shortcuts.";
        if (row.IsCtrl ? KeyBindRowViewModel.ReservedWithCtrl.Contains(key) : KeyBindRowViewModel.ReservedPlain.Contains(key))
            return $"{KeyBindRowViewModel.Pretty(key, row.IsCtrl)} is already used by the app for something else.";
        var other = rows.FirstOrDefault(r => !ReferenceEquals(r, row) && r.IsCtrl == row.IsCtrl && r.Key == key);
        if (other != null) return $"{KeyBindRowViewModel.Pretty(key, row.IsCtrl)} is already used by \"{other.Label}\". Change that one first.";
        return null;
    }

    internal const string CaptureTag = "SETCAPTURE_01";

    public string? TryAssignKey(KeyBindRowViewModel row, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        if (!row.IsCtrl && (modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Alt)))
            return "This shortcut is one key on its own. Press it without Ctrl or Alt.";
        if (row.IsCtrl && modifiers.HasFlag(KeyModifiers.Alt))
            return "This shortcut is Ctrl + one key. Press the key without Alt.";
        if (KeyProblem(KeyBindRows, row, key) is { } problem) return problem;
        row.Key = key;
        _p.KeyBinds = KeyBindRowViewModel.ToKeyBinds(KeyBindRows);
        return null;
    }

    public string GeminiApiKey { get => _gemini; set { if (_gemini == (value ?? "")) return; _gemini = value ?? ""; OnPropertyChanged(); RaiseAiReady(); } }
    public string ClaudeApiKey { get => _claude; set { if (_claude == (value ?? "")) return; _claude = value ?? ""; OnPropertyChanged(); RaiseAiReady(); } }
    public string OpenAiApiKey { get => _openAi; set { if (_openAi == (value ?? "")) return; _openAi = value ?? ""; OnPropertyChanged(); RaiseAiReady(); } }

    public string PendingKey(AiVendor vendor) => vendor switch
    {
        AiVendor.Google => _gemini,
        AiVendor.Anthropic => _claude,
        AiVendor.OpenAI => _openAi,
        _ => "",
    };

    private void SetPendingKey(AiVendor vendor, string key)
    {
        switch (vendor)
        {
            case AiVendor.Google: GeminiApiKey = key; break;
            case AiVendor.Anthropic: ClaudeApiKey = key; break;
            default: OpenAiApiKey = key; break;
        }
    }

    public bool HasAnyKey => !string.IsNullOrWhiteSpace(_gemini) || !string.IsNullOrWhiteSpace(_claude) || !string.IsNullOrWhiteSpace(_openAi) || ChatGptAuth.IsSignedIn;

    public static AiVendor? DetectKeyVendor(string? key)
    {
        string k = (key ?? "").Trim();
        if (k.StartsWith("AIza", StringComparison.Ordinal)) return AiVendor.Google;
        if (k.StartsWith("sk-ant-", StringComparison.OrdinalIgnoreCase)) return AiVendor.Anthropic;
        if (k.StartsWith("sk-", StringComparison.OrdinalIgnoreCase)) return AiVendor.OpenAI;
        return null;
    }

    public string? AddKey(string? raw, out AiVendor vendor)
    {
        vendor = AiVendor.Google;
        string key = (raw ?? "").Trim();
        if (key.Length == 0) return "Paste a key first.";
        if (DetectKeyVendor(key) is not { } v)
            return "That doesn't look like an AI key. Google keys start with AIza, Anthropic keys with sk-ant-, OpenAI keys with sk-.";
        vendor = v;
        _beforeAdd = (v, PendingKey(v), DefaultAi.Vendor, DefaultAi.Model);
        SetPendingKey(v, key);
        if (string.IsNullOrWhiteSpace(PendingKey(DefaultAi.Vendor)) && DefaultAi.Vendor != v) SetDefaultAi(v, null);
        return null;
    }

    private (AiVendor Vendor, string Key, AiVendor DefaultVendor, string DefaultModel)? _beforeAdd;

    public void UndoAddKey()
    {
        if (_beforeAdd is not { } b) return;
        _beforeAdd = null;
        SetPendingKey(b.Vendor, b.Key);
        if (DefaultAi.Vendor != b.DefaultVendor || DefaultAi.Model != b.DefaultModel) SetDefaultAi(b.DefaultVendor, b.DefaultModel);
        RaiseAiReady();
    }

    public string TestModelFor(AiVendor vendor)
    {
        var def = _p.AiDefaultUsage;
        if (def != null && def.Vendor == vendor && !string.IsNullOrWhiteSpace(def.Model)) return def.Model;
        return vendor == AiVendor.Google ? GeminiTestModel : AiVisionProviders.GetDefaultModel(vendor);
    }

    private bool _onlineAiOff;
    public bool OnlineAiOff
    {
        get => _onlineAiOff;
        set { if (_onlineAiOff == value) return; _onlineAiOff = value; OnPropertyChanged(); RaiseAiReady(); }
    }

    public bool KeyReadyFor(AiUsage usage)
    {
        if (_onlineAiOff) return false;
        return HasCredential(_p.GetUsageConfig(usage).Vendor);
    }
    public bool AiViralReady => KeyReadyFor(AiUsage.ViralPost);
    public bool AiOnlineReady => KeyReadyFor(AiUsage.Commentary);
    public bool AiKillTrackerReady => KeyReadyFor(AiUsage.EliminationTracker);
    public bool AiNeedsKey => !_onlineAiOff && !KeyReadyFor(AiUsage.ViralPost);

    public void RaiseAiReady()
    {
        foreach (string n in new[] { nameof(AiViralReady), nameof(AiKillTrackerReady), nameof(AiOnlineReady), nameof(AiNeedsKey), nameof(HasAnyKey) })
            OnPropertyChanged(n);
    }

    public bool SaveKeysNow()
    {
        bool routed = false;
        bool ok = Services.Store.TryUpdate(s =>
        {
            routed = false;
            WriteKeys(s);
            AiVendor stored = s.AiDefaultUsage?.Vendor ?? AiVendor.Google;
            AiVendor pending = DefaultAi.Vendor;
            if (stored != pending && !s.HasAiCredential(stored) && s.HasAiCredential(pending))
            {
                CopyAiRouting(_p, s);
                routed = true;
            }
        });
        if (!ok) return false;
        _savedKeys = KeysMark();
        if (routed) CopyAiRouting(_p, _open);
        SavedInstantly = true;
        return true;
    }

    public void AdoptStoredAi(AppSettings stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        GeminiApiKey = stored.GeminiApiKey ?? string.Empty;
        ClaudeApiKey = stored.ClaudeApiKey ?? string.Empty;
        OpenAiApiKey = stored.OpenAiApiKey ?? string.Empty;
        _p.AiSubscriptionVendors = stored.AiSubscriptionVendors;
        _savedKeys = KeysMark();
        OnlineAiOff = stored.AiMode == AiMode.LocalOnly;
        if (stored.AiDefaultUsage is { } saved && HasCredential(saved.Vendor))
        {
            SetDefaultAi(saved.Vendor, saved.Model);
            CopyAiRouting(_p, _open);
        }
        SavedInstantly = true;
        RaiseAiReady();
    }

    private bool HasCredential(AiVendor vendor)
        => !string.IsNullOrWhiteSpace(PendingKey(vendor)) || _p.UsesSubscription(vendor) || (vendor == AiVendor.OpenAI && ChatGptAuth.IsSignedIn);

    internal const string PlanReadyTag = "SETPLANREADY_01";

    public AiVendor? KeepAKeyedCompany()
    {
        if (HasCredential(DefaultAi.Vendor)) return null;
        foreach (AiVendor v in new[] { AiVendor.Google, AiVendor.Anthropic, AiVendor.OpenAI })
        {
            if (!HasCredential(v)) continue;
            SetDefaultAi(v, null);
            return v;
        }
        return null;
    }

    public bool AiViralPostHelperEnabled { get => _p.AiViralPostHelperEnabled; set { if (_p.AiViralPostHelperEnabled == value) return; _p.AiViralPostHelperEnabled = value; OnPropertyChanged(); } }
    internal const string AskBeforeRunTag = "AIASKTOGGLE_01";

    public bool AiAskBeforeEveryRun
    {
        get => _p.AiAutoApproveUnderUsd <= 0;
        set
        {
            double next = value ? 0 : AiRunApproval.QuietThresholdUsd;
            if (_p.AiAutoApproveUnderUsd == next) return;
            _p.AiAutoApproveUnderUsd = next;
            OnPropertyChanged();
        }
    }

    public int AiZoomModelIndex
    {
        get => AiZoomModels.Normalize(_p.AiZoomModelChoice);
        set
        {
            int next = AiZoomModels.Normalize(value);
            if (_p.AiZoomModelChoice == next) return;
            _p.AiZoomModelChoice = next;
            OnPropertyChanged();
        }
    }

    public bool AiEliminationTrackerEnabled { get => _p.AiEliminationTrackerEnabled; set { if (_p.AiEliminationTrackerEnabled == value) return; _p.AiEliminationTrackerEnabled = value; OnPropertyChanged(); } }

    public string GeminiTestModel
    {
        get
        {
            var def = _p.AiDefaultUsage;
            if (def != null && def.Vendor == AiVendor.Google && !string.IsNullOrWhiteSpace(def.Model)) return def.Model;
            return GeminiClient.ResolveModel(_p.GeminiModelName);
        }
    }

    internal static Dictionary<string, string>? MergeHudDefaults(IReadOnlyDictionary<string, string>? from, IReadOnlyDictionary<string, string>? to)
    {
        if (from == null) return null;
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (to != null) foreach (var pair in to) merged[pair.Key] = pair.Value;
        foreach (var pair in from)
        {
            string behavior = pair.Value.Split(':')[0];
            string last = to != null && to.TryGetValue(pair.Key, out string? current) && current.Split(':') is { Length: > 1 } cp
                ? cp[1]
                : pair.Value.Split(':') is { Length: > 1 } fp ? fp[1] : "1";
            merged[pair.Key] = behavior + ":" + last;
        }
        return merged;
    }

    public static void CopySection(AppSettings from, AppSettings to, SettingsSection section)
    {
        switch (section)
        {
            case SettingsSection.General:
                to.ThemeMode = from.ThemeMode;
                to.FontScale = from.FontScale;
                to.AutoUpdateChecks = from.AutoUpdateChecks;
                to.AutoDownloadUpdates = from.AutoDownloadUpdates;
                to.VideoEncoderOverride = Enum.IsDefined(from.VideoEncoderOverride) ? from.VideoEncoderOverride : EncoderPreference.Auto;
                break;
            case SettingsSection.Editing:
                to.ActiveMaskOverlay = from.ActiveMaskOverlay;
                var fd = from.Defaults;
                var td = to.Defaults;
                if (IsAllRememberLast(fd))
                {
                    td.SpeedBehavior = ValueDefaultBehavior.RememberLast;
                    td.QualityBehavior = ValueDefaultBehavior.RememberLast;
                    td.PortraitBehavior = td.ShowTeammatesBehavior = td.EnableFadeBehavior = CheckboxDefaultBehavior.RememberLast;
                    td.DefaultSpeed = fd.DefaultSpeed;
                    td.QualityIndex = fd.QualityIndex;
                }
                else FixStartDefaults(fd, td);
                td.HudElementDefaults = MergeHudDefaults(fd.HudElementDefaults, td.HudElementDefaults);
                td.TeammatesAuto = fd.TeammatesAuto;
                to.KeepOverlayTextBetweenVideos = from.KeepOverlayTextBetweenVideos;
                to.ShowHudSnapshots = from.ShowHudSnapshots;
                WriteRiskyAsk(to, AnyRiskyAsk(from));
                break;
            case SettingsSection.Files:
                to.MainOutputDirectory = from.MainOutputDirectory ?? "";
                to.MergerOutputDirectory = from.MainOutputDirectory ?? "";
                to.MainOutputBaseName = OutputFileNaming.Sanitize(from.MainOutputBaseName, OutputFileNaming.MainDefaultBaseName);
                to.MemeDirectoryPath = from.MemeDirectoryPath ?? "";
                to.BrowserPreviewStart = PreviewStartPoints.Normalize(from.BrowserPreviewStart);
                break;
            case SettingsSection.Sound:
                to.UiSoundsEnabled = from.UiSoundsEnabled;
                to.UiSoundVolume = Math.Clamp(from.UiSoundVolume, 0, 100);
                to.UiSoundStyle = UiSoundEffect.ParseStyle(from.UiSoundStyle).ToString();
                to.FreezeSound = FreezeSoundEffect.NameOf(FreezeSoundEffect.Parse(from.FreezeSound));
                to.PeakFlatteningPrompt = from.PeakFlatteningPrompt;
                to.Defaults.AutoSpikeFlattening = from.Defaults.AutoSpikeFlattening;
                WriteLevel(to.Defaults, LevelOf(from.Defaults));
                if (LevelOf(from.Defaults) == 0)
                {
                    to.Defaults.DuckingStrength = from.Defaults.DuckingStrength;
                    to.Defaults.CarvingStrength = from.Defaults.CarvingStrength;
                }
                break;
            case SettingsSection.Shortcuts:
                var k = from.KeyBinds ?? new KeyBinds();
                to.KeyBinds = new KeyBinds
                {
                    PlayPause = k.PlayPause, MarkStart = k.MarkStart, MarkEnd = k.MarkEnd,
                    SeekForward = k.SeekForward, SeekBackward = k.SeekBackward,
                    VolumeUp = k.VolumeUp, VolumeDown = k.VolumeDown,
                    FineSeekForward = k.FineSeekForward, FineSeekBackward = k.FineSeekBackward,
                    AggressiveVolumeUp = k.AggressiveVolumeUp, AggressiveVolumeDown = k.AggressiveVolumeDown,
                };
                break;
            case SettingsSection.Ai:
                CopyAiRouting(from, to);
                to.AiEliminationTrackerEnabled = from.AiEliminationTrackerEnabled;
                to.AiViralPostHelperEnabled = from.AiViralPostHelperEnabled;
                to.AiAutoApproveUnderUsd = from.AiAutoApproveUnderUsd;
                to.AiZoomModelChoice = AiZoomModels.Normalize(from.AiZoomModelChoice);
                to.AiTrackingGameProfile = Enum.IsDefined(from.AiTrackingGameProfile) ? from.AiTrackingGameProfile : AiGameProfiles.Default;
                break;
        }
    }

    private static void CopyAiRouting(AppSettings from, AppSettings to)
    {
        from.EnsureAiDefault();
        var def = (from.AiDefaultUsage ?? new AiUsageConfig(AiVendor.Google, GeminiClient.DefaultModel)).Clone();
        to.AiDefaultUsage = def;
        to.AiUsageOverrides = Array.Empty<AiUsage>();
        to.AiUsageSubjectDiscovery = def.Clone();
        to.AiUsageTracking = def.Clone();
        to.AiUsageMagicWand = def.Clone();
        to.AiUsageCommentary = def.Clone();
        to.AiUsageMusicAutoFit = def.Clone();
        to.AiUsageViralPost = def.Clone();
        to.AiUsageEliminationTracker = def.Clone();
        to.GeminiModelName = def.Vendor == AiVendor.Google && !string.IsNullOrWhiteSpace(def.Model)
            ? GeminiClient.ResolveModel(def.Model)
            : GeminiClient.ResolveModel(from.GeminiModelName);
    }

    private static readonly SettingsSection[] SavedSections =
        { SettingsSection.General, SettingsSection.Editing, SettingsSection.Files, SettingsSection.Sound, SettingsSection.Shortcuts, SettingsSection.Ai };

    public void WriteTo(AppSettings s)
    {
        ArgumentNullException.ThrowIfNull(s);
        JsonNode? merged = MergeNode(SectionNode(s), SectionNode(_open), SectionNode(_p));
        AppSettings m = (merged as JsonObject)?.Deserialize(SettingsJsonContext.Default.AppSettings) ?? Clone(_p);
        foreach (var sec in SavedSections) CopySection(m, s, sec);
        if (!string.Equals(KeysMark(), _savedKeys, StringComparison.Ordinal)) WriteKeys(s);
        StampConsent(s);
    }

    public bool ChangedUpdateMode => _open.AutoUpdateChecks != _p.AutoUpdateChecks;

    private static JsonObject SectionNode(AppSettings a)
    {
        var t = new AppSettings();
        foreach (var sec in SavedSections) CopySection(a, t, sec);
        return JsonSerializer.SerializeToNode(t, SettingsJsonContext.Default.AppSettings)!.AsObject();
    }

    internal static JsonNode? MergeNode(JsonNode? stored, JsonNode? open, JsonNode? pending)
    {
        if (pending is JsonObject p && open is JsonObject o)
        {
            var st = stored as JsonObject;
            var keys = p.Select(k => k.Key).Concat(o.Select(k => k.Key))
                .Concat(st?.Select(k => k.Key) ?? Enumerable.Empty<string>())
                .Distinct(StringComparer.Ordinal).ToList();
            var result = new JsonObject();
            foreach (string k in keys)
            {
                JsonNode? v = MergeNode(st?[k], o[k], p[k]);
                if (v != null) result[k] = v;
            }
            return result;
        }
        return JsonNode.DeepEquals(open, pending) ? stored?.DeepClone() : pending?.DeepClone();
    }

    private void WriteKeys(AppSettings s)
    {
        string g = _gemini.Trim(), c = _claude.Trim(), o = _openAi.Trim();
        if (!string.Equals(g, s.GeminiApiKey, StringComparison.Ordinal)) s.GeminiApiKey = g;
        if (!string.Equals(c, s.ClaudeApiKey, StringComparison.Ordinal)) s.ClaudeApiKey = c;
        if (!string.Equals(o, s.OpenAiApiKey, StringComparison.Ordinal)) s.OpenAiApiKey = o;
        StampConsent(s);
    }

    private static void StampConsent(AppSettings s)
    {
        AiVendor active = s.AiDefaultUsage?.Vendor ?? AiVendor.Google;
        if (!string.IsNullOrWhiteSpace(s.GetApiKey(active)))
        {
            s.AiZoomCloudConsent = true;
            s.AiZoomCloudConsentVendor = active;
            s.AiMagicWandCloudConsent = true;
            s.AiMagicWandCloudConsentVendor = active;
            s.AiCommentaryCloudConsent = true;
            s.AiCommentaryCloudConsentVendor = active;
        }
    }

    public void RestoreSection(SettingsSection section)
    {
        LastRestoreKeptCompany = null;
        var d = new AppSettings();
        d.EnsureAiDefault();
        if (section == SettingsSection.Files) MusicFolder = "";
        if (section == SettingsSection.Editing && !GameProfiles.Contains(d.ActiveMaskOverlay, StringComparer.OrdinalIgnoreCase) && GameProfiles.Count > 0)
            d.ActiveMaskOverlay = _p.ActiveMaskOverlay;
        CopySection(d, _p, section);
        if (section is SettingsSection.Editing or SettingsSection.Ai) SyncCameraViewToGame();
        if (section == SettingsSection.Ai) LastRestoreKeptCompany = KeepAKeyedCompany();
        SyncFromPending();
    }

    public AiVendor? LastRestoreKeptCompany { get; private set; }

    private void SyncCameraViewToGame()
    {
        if ((GameTypeSource?.Invoke(_p.ActiveMaskOverlay ?? "") ?? CameraViewForGame(_p.ActiveMaskOverlay)) is { } view) _p.AiTrackingGameProfile = view;
    }

    public void RestoreAll()
    {
        foreach (var sec in SavedSections) RestoreSection(sec);
    }

    public string ExportBackupJson()
    {
        var t = new AppSettings();
        foreach (var sec in SavedSections) CopySection(_p, t, sec);
        var node = JsonSerializer.SerializeToNode(t, SettingsJsonContext.Default.AppSettings)!.AsObject();
        foreach (string secret in new[] { "GeminiApiKey", "ClaudeApiKey", "OpenAiApiKey" }) node.Remove(secret);
        node["FreeVideoStudioSettingsBackup"] = 1;
        node["CustomMusicDirectory"] = _musicFolder;
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public string? ImportBackupJson(string json, Func<string, bool>? folderExists = null)
    {
        JsonObject? node;
        try { node = JsonNode.Parse(json) as JsonObject; }
        catch (JsonException ex) { RuntimeLog.Swallowed(ex); return "That file is not a settings backup (it could not be read)."; }
        if (node == null || !node.ContainsKey("FreeVideoStudioSettingsBackup"))
            return "That file is not a Free Video Studio settings backup.";
        foreach (string secret in new[] { "GeminiApiKey", "ClaudeApiKey", "OpenAiApiKey" }) node.Remove(secret);
        string? music = node["CustomMusicDirectory"] is JsonValue mv && mv.TryGetValue(out string? m) ? m : null;
        node.Remove("CustomMusicDirectory");
        node.Remove("FreeVideoStudioSettingsBackup");
        AppSettings? loaded;
        try { loaded = node.Deserialize(SettingsJsonContext.Default.AppSettings); }
        catch (Exception ex) { RuntimeLog.Swallowed(ex); return "That backup is damaged and could not be loaded."; }
        if (loaded == null) return "That backup is empty.";
        loaded.EnsureAiDefault();
        if (!GameProfiles.Contains(loaded.ActiveMaskOverlay ?? "", StringComparer.OrdinalIgnoreCase)) loaded.ActiveMaskOverlay = _p.ActiveMaskOverlay;
        folderExists ??= System.IO.Directory.Exists;
        if (!string.IsNullOrWhiteSpace(loaded.MainOutputDirectory) && !folderExists(loaded.MainOutputDirectory)) loaded.MainOutputDirectory = "";
        if (!string.IsNullOrWhiteSpace(loaded.MemeDirectoryPath) && !folderExists(loaded.MemeDirectoryPath)) loaded.MemeDirectoryPath = "";
        foreach (var sec in SavedSections) CopySection(loaded, _p, sec);
        string note = RepairKeyBinds(_p);
        if (KeepAKeyedCompany() is { } kept)
            note = (note + " The AI company is set to " + AiVisionProviders.DisplayName(kept) + ", the one you have a key for.").Trim();
        LastImportNote = note;
        if (music != null) MusicFolder = music.Length == 0 || folderExists(music) ? music : _musicFolder;
        SyncFromPending();
        return null;
    }

    public string LastImportNote { get; private set; } = "";

    internal const string ImportKeysTag = "SETIMPORTKEYS_01";

    internal static string RepairKeyBinds(AppSettings s)
    {
        var rows = KeyBindRowViewModel.CreateAll().ToList();
        KeyBindRowViewModel.Load(rows, s.KeyBinds ?? new KeyBinds());
        var defaults = KeyBindRowViewModel.CreateAll().ToList();
        KeyBindRowViewModel.Load(defaults, new KeyBinds());
        var repaired = new List<string>();
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var row in rows)
            {
                if (KeyProblem(rows, row, row.Key) == null) continue;
                row.Key = defaults.Single(r => r.Id == row.Id).Key;
                if (!repaired.Contains(row.Label)) repaired.Add(row.Label);
            }
        }
        s.KeyBinds = KeyBindRowViewModel.ToKeyBinds(rows);
        return repaired.Count == 0 ? "" : "Some shortcuts clashed or used a key the app keeps for itself, so they are back to normal: " + string.Join(", ", repaired) + ".";
    }

    public bool HasUnsavedChanges =>
        !string.Equals(SectionNode(_p).ToJsonString(), SectionNode(_open).ToJsonString(), StringComparison.Ordinal)
        || !string.Equals(KeysMark(), _savedKeys, StringComparison.Ordinal)
        || !string.Equals(_musicFolder, _openMusic, StringComparison.Ordinal);

    private void SyncFromPending()
    {
        KeyBindRowViewModel.Load(KeyBindRows, _p.KeyBinds ?? new KeyBinds());
        KeyBindStatus = "";
        RefreshHudElementRows();
        OnPropertyChanged(string.Empty);
        Reloaded?.Invoke();
    }

    public static AppSettings Clone(AppSettings s)
        => JsonSerializer.Deserialize(JsonSerializer.Serialize(s, SettingsJsonContext.Default.AppSettings), SettingsJsonContext.Default.AppSettings)
           ?? new AppSettings();
}

public static class AiZoomTuning
{
    public const double MinStrength = 1.5;
    public const double MaxStrength = FreeVideoStudio.Core.Media.AiTrajectorySmoother.MaxZoomLevel / FreeVideoStudio.Core.Media.AiTrajectorySmoother.StrengthToZoom;
    public const double DefaultStrength = 2.2;

    public const double PickerMinStrength = FreeVideoStudio.Core.Media.AiTrajectorySmoother.MinBaseScale;

    public const double DeadbandPercent = 2.0;

    public const bool AvoidHud = true;

    public static double MinScaleFor(double strength)
    {
        double s = strength > 0 ? strength : DefaultStrength;
        double v = 1.0 + (s - 1.0) * 0.25;
        double upper = Math.Max(1.0, Math.Min(2.0, s));
        return Math.Round(Math.Clamp(v, Math.Min(1.1, upper), upper), 1);
    }
}

public sealed class EncoderChoiceItem : ViewModelBase
{
    private bool _isAvailable = true;
    private bool _isFound = true;

    public EncoderChoiceItem(string label, string value) { Label = label; Value = value; }

    public string Label { get; }
    public string Value { get; }
    public bool IsAvailable { get => _isAvailable; set => SetProperty(ref _isAvailable, value); }
    public bool IsFound { get => _isFound; set { if (SetProperty(ref _isFound, value)) OnPropertyChanged(nameof(Display)); } }
    public string Display => _isFound ? Label : Label + " (not available on this PC)";
    public override string ToString() => Display;
}

public sealed class UiSoundCueRow
{
    public UiSoundCueRow(UiCue cue, string label, string when, Action play)
    {
        Cue = cue; Label = label; When = when; Play = new RelayCommand(play);
    }

    public UiCue Cue { get; }
    public string Label { get; }
    public string When { get; }
    public System.Windows.Input.ICommand Play { get; }
    public string PlayName => $"Play the {Label} sound";
    public string PlayTip => $"Hear the {Label} sound in the chosen style.";
}

public sealed class KeyBindRowViewModel : ViewModelBase
{
    private Key _key;
    private bool _isWaiting;

    public KeyBindRowViewModel(string id, string label, string tip, bool isCtrl)
    {
        Id = id; Label = label; Tip = tip; IsCtrl = isCtrl;
    }

    public string Id { get; }
    public string Label { get; }
    public string Tip { get; }
    public bool IsCtrl { get; }

    public Key Key { get => _key; set { if (SetProperty(ref _key, value)) OnPropertyChanged(nameof(Display)); } }
    public bool IsWaiting { get => _isWaiting; set { if (SetProperty(ref _isWaiting, value)) OnPropertyChanged(nameof(Display)); } }
    public string Display => _isWaiting ? "Press a key…" : Pretty(_key, IsCtrl);

    public static string Pretty(Key key, bool ctrl)
    {
        string k = key switch
        {
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.Space => "Space",
            Key.Right => "→",
            Key.Left => "←",
            Key.Up => "↑",
            Key.Down => "↓",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemMinus => "-",
            Key.OemPlus => "+",
            Key.OemQuestion => "/",
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            _ => key.ToString(),
        };
        return ctrl ? "Ctrl + " + k : k;
    }

    public static bool IsModifierOnly(Key k) => k is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
        or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.None;

    public static readonly HashSet<Key> ReservedPlain = new() { Key.Escape, Key.Enter, Key.Tab, Key.Delete, Key.Back, Key.OemQuestion };

    public static readonly HashSet<Key> ReservedWithCtrl = new() { Key.Z, Key.Y, Key.S, Key.O, Key.N, Key.Escape, Key.Enter, Key.Tab };

    public static IEnumerable<KeyBindRowViewModel> CreateAll() => new[]
    {
        new KeyBindRowViewModel("PlayPause", "Play / pause", "Start or stop the video.", false),
        new KeyBindRowViewModel("MarkStart", "Mark start", "Put the START marker where the video is now.", false),
        new KeyBindRowViewModel("MarkEnd", "Mark end", "Put the END marker where the video is now.", false),
        new KeyBindRowViewModel("SeekForward", "Jump forward", "Skip a little bit ahead.", false),
        new KeyBindRowViewModel("SeekBackward", "Jump back", "Skip a little bit back.", false),
        new KeyBindRowViewModel("FineSeekForward", "Step forward", "Hold Ctrl and press this key to move one frame forward. Shift works too.", true),
        new KeyBindRowViewModel("FineSeekBackward", "Step back", "Hold Ctrl and press this key to move one frame back. Shift works too.", true),
        new KeyBindRowViewModel("VolumeUp", "Louder", "Turn the preview volume up a little.", false),
        new KeyBindRowViewModel("VolumeDown", "Quieter", "Turn the preview volume down a little.", false),
        new KeyBindRowViewModel("AggressiveVolumeUp", "Much louder", "Hold Ctrl and press this key to turn the volume up in big steps.", true),
        new KeyBindRowViewModel("AggressiveVolumeDown", "Much quieter", "Hold Ctrl and press this key to turn the volume down in big steps.", true),
    };

    public static void Load(IEnumerable<KeyBindRowViewModel> rows, KeyBinds kb)
    {
        foreach (var r in rows)
        {
            r.IsWaiting = false;
            r.Key = r.Id switch
            {
                "PlayPause" => kb.PlayPause,
                "MarkStart" => kb.MarkStart,
                "MarkEnd" => kb.MarkEnd,
                "SeekForward" => kb.SeekForward,
                "SeekBackward" => kb.SeekBackward,
                "FineSeekForward" => kb.FineSeekForward,
                "FineSeekBackward" => kb.FineSeekBackward,
                "VolumeUp" => kb.VolumeUp,
                "VolumeDown" => kb.VolumeDown,
                "AggressiveVolumeUp" => kb.AggressiveVolumeUp,
                _ => kb.AggressiveVolumeDown,
            };
        }
    }

    public static KeyBinds ToKeyBinds(IEnumerable<KeyBindRowViewModel> rows)
    {
        var d = rows.ToDictionary(r => r.Id, r => r.Key);
        return new KeyBinds
        {
            PlayPause = d["PlayPause"], MarkStart = d["MarkStart"], MarkEnd = d["MarkEnd"],
            SeekForward = d["SeekForward"], SeekBackward = d["SeekBackward"],
            FineSeekForward = d["FineSeekForward"], FineSeekBackward = d["FineSeekBackward"],
            VolumeUp = d["VolumeUp"], VolumeDown = d["VolumeDown"],
            AggressiveVolumeUp = d["AggressiveVolumeUp"], AggressiveVolumeDown = d["AggressiveVolumeDown"],
        };
    }
}
