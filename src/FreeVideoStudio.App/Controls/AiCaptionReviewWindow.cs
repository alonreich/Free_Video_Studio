using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Controls;

internal interface ICaptionReviewHost
{
    (double Min, double Max) ReviewBounds { get; }
    double ReviewPlayheadSec { get; }
    bool ReviewVoiceReady { get; }
    void ReviewPlayFrom(double sec);
    void ReviewPause();
    void ReviewTogglePlay();
    void ReviewPreview(CaptionTrack track);
    Task<bool> ReviewConfirmThrowAwayAsync(Window owner, string message);
    Task<(CaptionTrack Track, string Message)> ReviewAskHowToSayAsync(CaptionTrack track, IReadOnlyList<int> lineIds, CancellationToken ct);
    void ReviewFinish(bool accept, CaptionTrack track);
    void ReviewRewriteLine(int lineId);
    double ToShownSec(double sourceSec);
    double FromShownSec(double shownSec);
}

internal sealed class AiCaptionReviewWindow : Window
{
    public const string ReviewTag = CaptionReviewEdits.Tag;
    public const string PronTag = VoicePronunciationHints.Tag;
    public const string EaseTag = "AIAUDIT16_01";
    public const double NudgeSec = 0.5;
    public const double FineStepSec = 0.1;
    public const double PlayLineTailSec = 0.3;
    public const string WindowTitle = "Check captions";
    public const string HelpLine = "Nothing changes until you press KEEP. ▶ plays a line.";
    public const string AddLabel = "＋ Add line here";
    public const string UndoLabel = "↶ Undo";
    public const string PlayAllLabel = "▶ Play from the start";
    public const string AskVoiceLabel = "Check pronunciation";
    public const string StopAskLabel = "■ Stop";
    public const string KeepLabel = "✔ KEEP";
    public const string DiscardLabel = "✖ Throw away";
    public const string CancelEditLabel = "✖ Cancel my changes";
    public const string WriteNewLabel = "Write new captions with AI…";
    public const string StyleLabel = "Voice and look";
    public const string SoundTag = "AIREVIEWSOUND_01";
    public const string TimesTag = "AIREVIEWTIMES_01";
    public const string DuckLabel = "Lower game sound while the voice talks";
    public const string CarveLabel = "Make the voice clearer";
    public const string VolumeTip = "How loud the AI voice is in the preview and in the finished video. Default is 150%.";
    public const string ThrowAwayTitle = "Throw away captions?";
    public const string NewThrowAwayText = "Throw away these AI captions? The AI's lines and your changes are lost.";
    public const string EditedThrowAwayText = "Throw away your changes? Your captions go back to how they were.";
    public const string FixTag = "AIAUDIT17_01";
    public const string EarlierLabel = "⏪";
    public const string LaterLabel = "⏩";
    public const string RewriteLabel = "Rewrite";
    public const string FitLabel = "Make it fit";
    public const string NoRoomToFit = "Not enough room before the next line. Remove a few words.";
    public const string VoiceReadyText = "Voice ready. ▶ plays it.";
    public const string VoiceFailedText = "The voice could not be made for this change. The words are kept.";
    public const string EasyTag = "AIAUDIT18_01";
    public const string StartHereLabel = "Start here";
    public const string StartsAtLabel = "Starts at";
    public const string WordsHint = "Type the words";
    public const string TimeHint = "Type seconds like 65, or minutes and seconds like 1:05.";
    public const string PlayAfterLabel = "Play a line after I change it";
    public const double AutoMinShownSec = 1.2;
    public const int TypingPauseMs = 900;

    private readonly ICaptionReviewHost _host;
    private readonly bool _editingKept;
    private readonly Stack<CaptionTrack> _undo = new();
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly Dictionary<int, Border> _rowById = new();
    private readonly Dictionary<int, (TextBox Box, TextBlock Warn, Button Fit)> _editById = new();
    private readonly Dictionary<(int Id, bool Start), TextBox> _timeBoxes = new();
    private readonly Dictionary<int, Control> _toolsById = new();
    private readonly DispatcherTimer _typingTimer = new() { Interval = TimeSpan.FromMilliseconds(TypingPauseMs) };
    private int? _typingId;
    private int? _draftId;
    private int? _selectedId;
    private int? _lastEditedId;
    private bool _playAfterEdit;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _count = new() { FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _undoBtn = new() { Content = UndoLabel };
    private readonly Button _askBtn = new() { Content = AskVoiceLabel };
    private readonly Button _keepBtn = new() { Content = KeepLabel, MinWidth = 120 };
    private readonly Button _discardBtn = new() { Content = DiscardLabel };
    private readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly List<Action> _styleRefresh = new();
    private bool _syncingStyle;
    private Control? _soundPanel;
    private Slider? _volumeSlider;
    private TextBlock? _volumeText;
    private CaptionTrack _track;
    private readonly CaptionTrack _original;
    private readonly CaptionTrack _baseline;
    private CaptionTrack _checkedForVoice;
    private CancellationTokenSource? _askCts;
    private int? _playingId;
    private int? _shownId;
    private bool _finished;
    private bool _rebuilding;
    private double? _stopAtSec;
    private double _stopFromSec;
    private bool _stopSeen;

    public CaptionTrack Track => _track;

    internal string? LastFocusKey { get; private set; }

    private bool Speaks => _track.Speaks;

    public AiCaptionReviewWindow(ICaptionReviewHost host, CaptionTrack track, Action? writeNew = null, CaptionTrack? baseline = null)
    {
        _host = host;
        _editingKept = writeNew != null;
        _track = track with { Lines = CaptionReviewEdits.Lines(track) };
        var settings = SettingsManager.Instance;
        _playAfterEdit = settings.AiCaptionPlayAfterEdit;
        if (writeNew == null) _track = WithRememberedSound(_track, settings.AiVoiceDuckLast, settings.AiVoiceCarveLast);
        _checkedForVoice = _track;
        _original = _track;
        _baseline = baseline == null ? _track : baseline with { Lines = CaptionReviewEdits.Lines(baseline) };
        Avalonia.Automation.AutomationProperties.SetLiveSetting(_status, Avalonia.Automation.AutomationLiveSetting.Polite);
        Title = WindowTitle;
        Width = 600;
        Height = 640;
        MinWidth = 460;
        MinHeight = 360;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Background = ThemeResources.Brush(this, "AppSurfaceBrush", Brushes.Black);
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = DialogChrome.TitleBarHeight;

        var help = Muted(HelpLine);
        help.Margin = new Thickness(0, 0, 0, 6);

        var add = new Button { Content = AddLabel };
        add.Classes.Add("Primary");
        ToolTip.SetTip(add, "Adds a new caption where the video is now. Then type its words.");
        add.Click += (_, _) => AddAtPlayhead();
        var playAll = new Button { Content = PlayAllLabel };
        playAll.Classes.Add("Secondary");
        ToolTip.SetTip(playAll, "Plays the whole part. Space plays or pauses.");
        playAll.Click += (_, _) => { _stopAtSec = null; _host.ReviewPlayFrom(_host.ReviewBounds.Min); };
        _undoBtn.Classes.Add("Secondary");
        ToolTip.SetTip(_undoBtn, "Takes back your last change in this list (Ctrl+Z).");
        _undoBtn.Click += (_, _) => Undo();
        var tools = new WrapPanel { Orientation = Orientation.Horizontal };
        var controls = new List<Control> { add, playAll, _undoBtn };
        if (writeNew != null)
        {
            var again = new Button { Content = WriteNewLabel };
            again.Classes.Add("Secondary");
            again.Classes.Add(AiIcon.ButtonClass);
            ToolTip.SetTip(again, "Closes this list and opens AI Captions to write new lines. Your captions stay until you keep new ones.");
            again.Click += async (_, _) => { if (await ThrowAwayAsync()) writeNew(); };
            controls.Add(again);
        }
        foreach (var b in controls)
        {
            b.Margin = new Thickness(0, 0, 8, 6);
            tools.Children.Add(b);
        }

        var scroll = new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        _askBtn.Classes.Add("Secondary");
        _askBtn.Classes.Add(AiIcon.ButtonClass);
        ToolTip.SetTip(_askBtn, "Sends only your changed lines (text, no pictures) to your AI so the voice says names and game words right. KEEP does this by itself.");
        _askBtn.Click += async (_, _) =>
        {
            if (_askCts != null) { _askCts.Cancel(); return; }
            await AskHowToSayAsync(applyAfter: false);
        };
        _discardBtn.Classes.Add("Danger");
        _discardBtn.Click += async (_, _) => await ThrowAwayAsync();
        if (writeNew != null) _discardBtn.Content = CancelEditLabel;
        ToolTip.SetTip(_discardBtn, writeNew != null ? "Closes this list. Your captions stay as they were." : "Removes all the new AI captions. Your video stays as it was.");
        _keepBtn.Classes.Add("Success");
        ToolTip.SetTip(_keepBtn, "Puts these captions on your video. Ctrl+Z in the editor takes them off again.");
        _keepBtn.Click += async (_, _) => await AskHowToSayAsync(applyAfter: true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_discardBtn);
        buttons.Children.Add(_keepBtn);

        var footer = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        _soundPanel = BuildSoundPanel();
        footer.Children.Add(_soundPanel);
        footer.Children.Add(BuildStylePanel());
        var playAfter = new CheckBox { Content = PlayAfterLabel, IsChecked = _playAfterEdit };
        ToolTip.SetTip(playAfter, "When the new voice for a changed line is ready, that line plays once by itself.");
        playAfter.IsCheckedChanged += (_, _) =>
        {
            bool on = playAfter.IsChecked == true;
            if (_playAfterEdit == on) return;
            _playAfterEdit = on;
            SettingsManager.UpdateOrReport(x => x.AiCaptionPlayAfterEdit = on, "the Play a line after I change it choice");
        };
        footer.Children.Add(playAfter);
        footer.Children.Add(_status);
        footer.Children.Add(_askBtn);
        footer.Children.Add(buttons);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"), Margin = new Thickness(14) };
        var header = new StackPanel();
        header.Children.Add(_count);
        Grid.SetRow(header, 0);
        Grid.SetRow(help, 1);
        Grid.SetRow(tools, 2);
        Grid.SetRow(scroll, 3);
        Grid.SetRow(footer, 4);
        root.Children.Add(header);
        root.Children.Add(help);
        root.Children.Add(tools);
        root.Children.Add(scroll);
        root.Children.Add(footer);
        Content = DialogChrome.Wrap(this, WindowTitle, root);

        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z && FocusManager?.GetFocusedElement() is not TextBox) { Undo(); e.Handled = true; }
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Space || e.KeyModifiers != KeyModifiers.None) return;
            if (FocusManager?.GetFocusedElement() is TextBox or ToggleButton) return;
            _stopAtSec = null;
            _host.ReviewTogglePlay();
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _follow.Tick += (_, _) => FollowPlayhead();
        _typingTimer.Tick += (_, _) => TypingPaused();
        Opened += (_, _) => { PlaceBesideOwner(); _follow.Start(); };
        Closed += (_, _) => { _follow.Stop(); _typingTimer.Stop(); _askCts?.Cancel(); };
        Rebuild();
    }

    internal static CaptionTrack WithRememberedSound(CaptionTrack track, bool duck, bool carve)
        => track with { DuckUnderVoice = duck, CarveUnderVoice = carve };

    internal static int VolumePercent(double volume) => (int)Math.Round(VoiceOverLevel.Clamp(volume) * 100.0);

    internal static string? ThrowAwayQuestion(bool editingKept, bool changed)
        => editingKept ? (changed ? EditedThrowAwayText : null) : NewThrowAwayText;

    internal static (bool Pause, bool Clear, bool Seen) StopCheck(double now, double from, double stop, bool seen)
    {
        if (!seen && now >= from - 0.05 && now < stop) seen = true;
        if (!seen) return (false, false, false);
        if (now >= stop && now < stop + 2) return (true, true, true);
        if (now < from - 0.25 || now >= stop + 2) return (false, true, true);
        return (false, false, true);
    }

    private Control BuildSoundPanel()
    {
        var label = new TextBlock { Text = "AI voice volume", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var value = new TextBlock { Text = $"{VolumePercent(_track.VoiceVolume)}%", MinWidth = 44, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = VoiceOverLevel.MaxGain * 100,
            Value = VolumePercent(_track.VoiceVolume),
            TickFrequency = 10,
            IsSnapToTickEnabled = false,
            MinWidth = 180,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _volumeSlider = slider;
        _volumeText = value;
        AutomationPropertiesName(slider, "AI voice volume");
        ToolTip.SetTip(slider, VolumeTip);
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty) return;
            int p = (int)Math.Round(slider.Value);
            value.Text = $"{p}%";
            double volume = VoiceOverLevel.Clamp(p / 100.0);
            if (Math.Abs(volume - _track.VoiceVolume) < 0.001) return;
            _track = _track with { VoiceVolume = volume };
            _checkedForVoice = _checkedForVoice with { VoiceVolume = volume };
            _host.ReviewPreview(_track);
        };
        var volumeRow = new DockPanel();
        DockPanel.SetDock(label, Dock.Left);
        DockPanel.SetDock(value, Dock.Right);
        volumeRow.Children.Add(label);
        volumeRow.Children.Add(value);
        volumeRow.Children.Add(slider);

        var duck = new CheckBox { Content = DuckLabel, IsChecked = _track.DuckUnderVoice };
        ToolTip.SetTip(duck, $"In the finished video the game sound and the music get {VoiceDuck.NarrationGameDip:P0} quieter only while the AI voice speaks. Remembered for next time.");
        var carve = new CheckBox { Content = CarveLabel, IsChecked = _track.CarveUnderVoice };
        ToolTip.SetTip(carve, "In the finished video the voice's frequencies are turned down a little in the game sound and the music while the AI voice speaks, so the voice is clear without making everything quieter. Remembered for next time.");
        duck.IsCheckedChanged += (_, _) => SetSound(duck.IsChecked == true, carve.IsChecked == true);
        carve.IsCheckedChanged += (_, _) => SetSound(duck.IsChecked == true, carve.IsChecked == true);

        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(volumeRow);
        panel.Children.Add(duck);
        panel.Children.Add(carve);
        return new Border
        {
            Child = panel,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = ThemeResources.Brush(this, "AppBorderBrush", Brushes.Gray),
            IsVisible = Speaks,
        };
    }

    internal void SetVolumeFromHost(double volume)
    {
        if (_finished || Math.Abs(volume - _track.VoiceVolume) < 0.001) return;
        _track = _track with { VoiceVolume = volume };
        _checkedForVoice = _checkedForVoice with { VoiceVolume = volume };
        if (_volumeSlider != null) _volumeSlider.Value = VolumePercent(volume);
        if (_volumeText != null) _volumeText.Text = $"{VolumePercent(volume)}%";
    }

    private Control BuildStylePanel()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        int row = 0;
        void AddRow<T>(string name, (string Text, T Value)[] options, Func<CaptionTrack, T> read, Func<CaptionTrack, T, CaptionTrack> apply) where T : struct, Enum
        {
            var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 4) };
            var choices = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            foreach (var (text, v) in options)
            {
                var radio = new RadioButton { Content = text, GroupName = $"review-{name}", IsChecked = v.Equals(read(_track)), Margin = new Thickness(0, 0, 12, 0) };
                AutomationPropertiesName(radio, $"{name} {text}");
                radio.IsCheckedChanged += (_, _) =>
                {
                    if (!_syncingStyle && radio.IsChecked == true) SetStyle(t => apply(t, v), $"{name}: {text}.");
                };
                _styleRefresh.Add(() => radio.IsChecked = v.Equals(read(_track)));
                choices.Children.Add(radio);
            }
            Grid.SetRow(label, row);
            Grid.SetRow(choices, row);
            Grid.SetColumn(choices, 1);
            grid.Children.Add(label);
            grid.Children.Add(choices);
            row++;
        }
        if (_host.ReviewVoiceReady)
            AddRow("Voice", new[] { ("Off", CaptionVoice.Off), ("Female", CaptionVoice.Female), ("Male", CaptionVoice.Male) }, t => t.Voice, (t, v) => t with { Voice = v });
        AddRow("Place", new[] { ("Upper", CaptionPosition.Top), ("Middle", CaptionPosition.Middle), ("Lower", CaptionPosition.BottomContent) }, t => t.Position, (t, v) => t with { Position = v });
        AddRow("Size", new[] { ("Small", CaptionSize.Small), ("Medium", CaptionSize.Medium), ("Large", CaptionSize.Large) }, t => t.Size, (t, v) => t with { Size = v });
        AddRow("Look", new[] { ("Outline", CaptionLook.Outline), ("Dark box", CaptionLook.Box) }, t => t.Look, (t, v) => t with { Look = v });
        var expander = new Expander { Header = StyleLabel, Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch };
        ToolTip.SetTip(expander, "Change the voice, place, size or look of all captions. Nothing is sent to the AI.");
        return expander;
    }

    private void SetStyle(Func<CaptionTrack, CaptionTrack> edit, string message)
    {
        var next = edit(_track);
        if (next.Equals(_track)) return;
        _undo.Push(_track);
        _track = next;
        _checkedForVoice = edit(_checkedForVoice);
        if (_soundPanel != null) _soundPanel.IsVisible = Speaks;
        Rebuild();
        Say(message);
        _host.ReviewPreview(_track);
        RuntimeLog.Info("AiCommentary", $"{EaseTag}: {message}");
    }

    private void SetSound(bool duck, bool carve)
    {
        _track = _track with { DuckUnderVoice = duck, CarveUnderVoice = carve };
        _checkedForVoice = _checkedForVoice with { DuckUnderVoice = duck, CarveUnderVoice = carve };
        _host.ReviewPreview(_track);
        var s = SettingsManager.Instance;
        if (s.AiVoiceDuckLast == duck && s.AiVoiceCarveLast == carve) return;
        bool saved = SettingsManager.Update(x => { x.AiVoiceDuckLast = duck; x.AiVoiceCarveLast = carve; });
        RuntimeLog.Info("AiCommentary", $"{SoundTag}: under the AI voice: ducking {(duck ? "on" : "off")}, EQ carving {(carve ? "on" : "off")}{(saved ? " (remembered)" : " (could not save)")}.");
    }

    internal static string ClockText(double sec)
    {
        sec = Math.Round(Math.Max(0, sec), 1);
        int minutes = (int)(sec / 60);
        return FormattableString.Invariant($"{minutes}:{sec - minutes * 60:00.0}");
    }

    internal static bool TryParseTime(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = System.Text.RegularExpressions.Regex.Replace(text.Trim().Replace(',', '.'), @"\s+", " ");
        if (t.IndexOf(':') < 0 && t.Contains(' ')) t = t.Replace(' ', ':');
        t = t.Replace(" ", string.Empty);
        double minutes = 0;
        int colon = t.LastIndexOf(':');
        if (colon >= 0)
        {
            if (!double.TryParse(t[..colon], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out minutes) || minutes < 0)
                return false;
            t = t[(colon + 1)..];
        }
        if (!double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double secs) ||
            !double.IsFinite(secs) || secs < 0 || (colon >= 0 && secs >= 60))
            return false;
        seconds = minutes * 60 + secs;
        return double.IsFinite(seconds);
    }

    private double Shown(double sourceSec) => _host.ToShownSec(sourceSec);

    private double Source(double shownSec) => _host.FromShownSec(shownSec);

    private double ShownLength(CaptionLine l) => Math.Max(0, Shown(l.SourceEndSec) - Shown(l.SourceStartSec));

    private CaptionTrack MoveShown(CaptionTrack t, int id, double shownDelta)
    {
        var line = CaptionReviewEdits.Lines(t).FirstOrDefault(l => l.Id == id);
        if (line == null) return t;
        double len = ShownLength(line);
        double minShown = Shown(Min), maxShown = Shown(Max);
        double s = Math.Clamp(Shown(line.SourceStartSec) + shownDelta, minShown, Math.Max(minShown, maxShown - len));
        return CaptionReviewEdits.SetTimes(t, id, Source(s), Source(s + len), Min, Max);
    }

    private CaptionTrack StartAtShown(CaptionTrack t, int id, double shownStart)
    {
        var line = CaptionReviewEdits.Lines(t).FirstOrDefault(l => l.Id == id);
        return line == null ? t : MoveShown(t, id, shownStart - Shown(line.SourceStartSec));
    }

    private CaptionTrack ResizeShown(CaptionTrack t, int id, double shownDelta)
    {
        var line = CaptionReviewEdits.Lines(t).FirstOrDefault(l => l.Id == id);
        if (line == null) return t;
        double e = Math.Min(Shown(Max), Shown(line.SourceEndSec) + shownDelta);
        return CaptionReviewEdits.SetTimes(t, id, line.SourceStartSec, Source(e), Min, Max);
    }

    private TextBox TimeBox(int id, int number, double sourceSec)
    {
        var box = new TextBox { Text = ClockText(Shown(sourceSec)), Width = 70, Padding = new Thickness(4, 2), HorizontalContentAlignment = HorizontalAlignment.Center, Watermark = "0:00.0" };
        AutomationPropertiesName(box, $"Start time of line {number}");
        ToolTip.SetTip(box, $"When this line starts on the timeline. {TimeHint} Enter sets it. Up/Down: {FineStepSec} s, with Shift {NudgeSec} s.");
        void Commit()
        {
            if (_rebuilding) return;
            var line = CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id);
            if (line == null) return;
            double current = Shown(line.SourceStartSec);
            if (!TryParseTime(box.Text, out double typed))
            {
                Say(TimeHint);
                return;
            }
            if (Math.Abs(typed - current) < 0.05) { box.Text = ClockText(current); return; }
            RuntimeLog.Info("AiCommentary", $"{TimesTag}: line #{id} start typed as {typed:0.0} s on the timeline.");
            Change(t => StartAtShown(t, id, typed), "Start time set.", id);
        }
        box.GotFocus += (_, _) => { SelectRow(id); Dispatcher.UIThread.Post(() => box.SelectAll()); };
        box.LostFocus += (_, _) => Commit();
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; return; }
            if (e.Key is not (Key.Up or Key.Down) || (e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.None) return;
            double step = (e.KeyModifiers == KeyModifiers.Shift ? NudgeSec : FineStepSec) * (e.Key == Key.Up ? 1 : -1);
            Change(t => MoveShown(t, id, step), "Start time set.", id);
            if (_timeBoxes.TryGetValue((id, true), out var fresh))
                Dispatcher.UIThread.Post(() => { fresh.Focus(); fresh.CaretIndex = fresh.Text?.Length ?? 0; });
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _timeBoxes[(id, true)] = box;
        return box;
    }

    internal const string ProvenanceTag = "AICAPTIONSOURCE_01";

    internal static IReadOnlyList<string> Provenance(CaptionTrack before, CaptionTrack after)
    {
        var old = CaptionReviewEdits.Lines(before).ToDictionary(l => l.Id);
        var now = CaptionReviewEdits.Lines(after);
        var result = new List<string>();
        foreach (var l in now)
        {
            string at = TimeText(l);
            if (!old.TryGetValue(l.Id, out var was)) { result.Add($"#{l.Id} {at} ADDED BY USER: \"{l.Text}\""); continue; }
            bool text = !string.Equals(was.Text, l.Text, StringComparison.Ordinal);
            bool time = Math.Abs(was.SourceStartSec - l.SourceStartSec) > 0.001 || Math.Abs(was.SourceEndSec - l.SourceEndSec) > 0.001;
            if (!text && !time) result.Add($"#{l.Id} {at} AI: \"{l.Text}\"");
            else result.Add($"#{l.Id} {at} {(text ? "TEXT EDITED BY USER" : "AI TEXT")}{(time ? $", TIME MOVED BY USER (was {TimeText(was)})" : "")}: \"{l.Text}\"{(text ? $" (AI wrote: \"{was.Text}\")" : "")}");
        }
        foreach (var gone in old.Values.Where(o => now.All(n => n.Id != o.Id)))
            result.Add($"#{gone.Id} {TimeText(gone)} DELETED BY USER (AI wrote: \"{gone.Text}\")");
        return result;
    }

    internal static string TimeText(CaptionLine l)
        => $"{TimelineLanesControl.FormatClock(l.SourceStartSec)} – {TimelineLanesControl.FormatClock(l.SourceEndSec)}";

    internal static string? Warning(CaptionLine l, bool speaks, IReadOnlyCollection<int> overlapping)
    {
        if (overlapping.Contains(l.Id)) return "⚠ Overlaps another line. Move one of them so both can be read.";
        return VoiceWarning(l.Text, l.SourceStartSec, l.SourceEndSec, speaks);
    }

    internal static string? VoiceWarning(string text, double startSec, double endSec, bool speaks)
    {
        double sec = Math.Max(0, endSec - startSec);
        if (speaks && VoiceLineShortener.TooLongToSay(text, sec))
            return $"⚠ Too many words to say in {sec:0.#} s. Remove a few words or make the line longer.";
        return null;
    }

    private string? LineWarning(CaptionLine l, IReadOnlyCollection<int> overlapping)
    {
        if (overlapping.Contains(l.Id)) return "⚠ Overlaps another line. Move one of them so both can be read.";
        return VoiceWarning(l.Text, Shown(l.SourceStartSec), Shown(l.SourceEndSec), Speaks);
    }

    internal static double NeededShownSec(string text)
    {
        for (double d = AutoMinShownSec; d < 30; d = Math.Round(d + FineStepSec, 1))
            if (!VoiceLineShortener.TooLongToSay(text, d)) return d;
        return 30;
    }

    internal static double AutoEnd(CaptionTrack track, int id, double maxSec, Func<double, double>? toShown = null, Func<double, double>? fromShown = null)
    {
        toShown ??= x => x;
        fromShown ??= x => x;
        var lines = CaptionReviewEdits.Lines(track);
        var line = lines.First(l => l.Id == id);
        var next = lines.FirstOrDefault(l => l.Id != id && l.SourceStartSec > line.SourceStartSec);
        double startShown = toShown(line.SourceStartSec);
        double limitShown = Math.Min(toShown(maxSec), next == null ? toShown(maxSec) : toShown(next.SourceStartSec) - CaptionReviewEdits.Gap);
        double endShown = Math.Min(startShown + NeededShownSec(line.Text), limitShown);
        return Math.Min(maxSec, Math.Max(fromShown(endShown), line.SourceStartSec + CaptionReviewEdits.MinLineSec));
    }

    private CaptionTrack WithAutoEnd(CaptionTrack t, int id)
        => CaptionReviewEdits.Lines(t).Any(l => l.Id == id)
            ? CaptionReviewEdits.SetTimes(t, id, CaptionReviewEdits.Lines(t).First(l => l.Id == id).SourceStartSec, AutoEnd(t, id, Max, Shown, Source), Min, Max)
            : t;

    internal static string CountText(int lines, int changed)
        => lines == 0 ? $"No caption lines. Press \"{AddLabel}\" or throw them away."
            : $"{lines} caption line{(lines == 1 ? "" : "s")}{(changed > 0 ? $" · {changed} changed by you" : "")}";

    private void Rebuild()
    {
        _rebuilding = true;
        try
        {
            _rows.Children.Clear();
            _rowById.Clear();
            _editById.Clear();
            _timeBoxes.Clear();
            _toolsById.Clear();
            var lines = CaptionReviewEdits.Lines(_track);
            var overlapping = CaptionReviewEdits.Overlapping(_track);
            int n = 0;
            foreach (var line in lines)
            {
                var row = BuildRow(++n, line, overlapping);
                _rowById[line.Id] = row;
                _rows.Children.Add(row);
            }
            _count.Text = CountText(lines.Count, CaptionReviewEdits.ChangedText(_checkedForVoice, _track).Count);
            _undoBtn.IsEnabled = _undo.Count > 0;
            _keepBtn.IsEnabled = lines.Count > 0 && _askCts == null;
            RefreshAsk();
            _playingId = null;
            _shownId = null;
        }
        finally { _rebuilding = false; }
        if (_selectedId is { } keep) SelectRow(keep);
        FollowPlayhead(scroll: false);
    }

    private Border BuildRow(int number, CaptionLine line, IReadOnlyCollection<int> overlapping)
    {
        int id = line.Id;
        var play = new Button { Content = $"▶ {number}", MinWidth = 64 };
        play.Classes.Add("Primary");
        ToolTip.SetTip(play, "Play this line, then pause.");
        play.Click += (_, _) => PlayLine(id, line);
        var startLabel = Muted(StartsAtLabel);
        var startRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        startRow.Children.Add(TimeBox(id, number, line.SourceStartSec));
        var left = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 8, 0) };
        left.Children.Add(play);
        left.Children.Add(startLabel);
        left.Children.Add(startRow);

        bool draft = _draftId == id;
        var box = new TextBox { Text = draft ? string.Empty : line.Text, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, MinHeight = 34, Watermark = WordsHint };
        AutomationPropertiesName(box, $"Words of line {number}");
        var warn = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeResources.Brush(this, "AppWarningBrush", Brushes.Orange) };
        Avalonia.Automation.AutomationProperties.SetLiveSetting(warn, Avalonia.Automation.AutomationLiveSetting.Polite);
        var fit = Small(FitLabel, "Makes this line just long enough for the voice to say it.", $"Make line {number} fit the voice", () => MakeItFit(id), $"{id}:fit");
        SetWarning(warn, fit, line, overlapping);
        _editById[id] = (box, warn, fit);
        box.GotFocus += (_, _) => SelectRow(id);
        box.LostFocus += (_, _) => { if (!_rebuilding) CommitText(id, box.Text ?? string.Empty, warn, final: true); };
        box.TextChanged += (_, _) =>
        {
            if (_rebuilding) return;
            _typingId = id;
            _typingTimer.Stop();
            _typingTimer.Start();
        };
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) { _typingTimer.Stop(); CommitText(id, box.Text ?? string.Empty, warn, final: true); e.Handled = true; }
            else if (e.Key == Key.Escape)
            {
                _typingTimer.Stop();
                box.Text = _draftId == id ? string.Empty : CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id)?.Text ?? box.Text;
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        var tools = new WrapPanel { Orientation = Orientation.Horizontal, IsVisible = false };
        void Tool(Control c) { c.Margin = new Thickness(0, 0, 4, 2); tools.Children.Add(c); }
        Tool(Small(EarlierLabel, $"Move this line {NudgeSec} s earlier.", $"Move line {number} earlier", () => Change(t => MoveShown(t, id, -NudgeSec), "Moved earlier.", id, "earlier"), $"{id}:earlier"));
        Tool(Small(LaterLabel, $"Move this line {NudgeSec} s later.", $"Move line {number} later", () => Change(t => MoveShown(t, id, NudgeSec), "Moved later.", id, "later"), $"{id}:later"));
        Tool(Small(StartHereLabel, "This line starts where the video is now.", $"Start line {number} here", () => Change(t => StartAtShown(t, id, Shown(_host.ReviewPlayheadSec)), "The line now starts here.", id, "here"), $"{id}:here"));
        Tool(Small("−", $"Show this line {NudgeSec} s less.", $"Make line {number} shorter", () => Change(t => ResizeShown(t, id, -NudgeSec), "Made shorter.", id, "shorter", CannotShorter), $"{id}:shorter"));
        var length = new TextBlock { Text = $"{ShownLength(line):0.0} s", VerticalAlignment = VerticalAlignment.Center, MinWidth = 40, TextAlignment = TextAlignment.Center };
        AutomationPropertiesName(length, $"Length of line {number}");
        ToolTip.SetTip(length, "How long this line shows. It follows the words by itself; − and + change it.");
        Tool(length);
        Tool(Small("+", $"Show this line {NudgeSec} s more.", $"Make line {number} longer", () => Change(t => ResizeShown(t, id, NudgeSec), "Made longer.", id, "longer", CannotLonger), $"{id}:longer"));
        Tool(fit);
        var rewrite = Small(RewriteLabel, "The AI writes new words for this line only. Undo brings the old words back.", $"Rewrite line {number} with AI", () => { CommitTyping(); _host.ReviewRewriteLine(id); });
        rewrite.Classes.Add(AiIcon.ButtonClass);
        Tool(rewrite);
        _toolsById[id] = tools;

        var lineActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 2, 0, 0) };
        var del = Small("🗑 Delete", "Remove this line. Undo brings it back.", $"Delete line {number}", () => Change(t => CaptionReviewEdits.Delete(t, id), $"Line {number} deleted. Press Undo to bring it back."));
        del.Classes.Add("Danger");
        lineActions.Children.Add(del);
        lineActions.Children.Add(tools);
        var middle = new StackPanel { Spacing = 2 };
        middle.Children.Add(box);
        middle.Children.Add(warn);
        middle.Children.Add(lineActions);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(middle, 1);
        grid.Children.Add(left);
        grid.Children.Add(middle);
        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(2),
            BorderBrush = ThemeResources.Brush(this, "AppBorderBrush", Brushes.Gray),
            Background = ThemeResources.Brush(this, "AppPanelBrush", Brushes.Transparent),
            Tag = id,
        };
        row.AddHandler(PointerPressedEvent, (_, _) => SelectRow(id), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        return row;
    }

    internal int? SelectedLine => _selectedId;

    private void SelectRow(int id)
    {
        if (_selectedId is { } old && old != id && _toolsById.TryGetValue(old, out var oldTools)) oldTools.IsVisible = false;
        _selectedId = id;
        if (_toolsById.TryGetValue(id, out var tools)) tools.IsVisible = true;
    }

    private void PlayLine(int id, CaptionLine fallback)
    {
        var line = CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id) ?? fallback;
        _stopFromSec = line.SourceStartSec;
        _stopAtSec = line.SourceEndSec + PlayLineTailSec;
        _stopSeen = false;
        _host.ReviewPlayFrom(line.SourceStartSec);
    }

    private double Min => _host.ReviewBounds.Min;
    private double Max => _host.ReviewBounds.Max;

    private const string CannotShorter = "That line cannot get any shorter.";
    private const string CannotLonger = "That line cannot get any longer.";

    private Button Small(string text, string tip, string name, Action click, string? key = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 0, 2), Padding = new Thickness(6, 2), MinWidth = 28, MinHeight = 26, HorizontalContentAlignment = HorizontalAlignment.Center, Tag = key };
        b.Classes.Add("Secondary");
        ToolTip.SetTip(b, tip);
        AutomationPropertiesName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    private TextBlock Muted(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = ThemeResources.Brush(this, "AppTextMutedBrush", Brushes.Gray),
    };

    private static void AutomationPropertiesName(Control c, string name) => Avalonia.Automation.AutomationProperties.SetName(c, name);

    private void SetWarning(TextBlock warn, Button fit, CaptionLine line, IReadOnlyCollection<int> overlapping)
    {
        string? w = LineWarning(line, overlapping);
        warn.Text = w ?? string.Empty;
        warn.IsVisible = w != null;
        fit.IsVisible = !overlapping.Contains(line.Id) && VoiceWarning(line.Text, Shown(line.SourceStartSec), Shown(line.SourceEndSec), Speaks) != null;
    }

    internal void TypingPaused()
    {
        _typingTimer.Stop();
        if (_typingId is not { } id || !_editById.TryGetValue(id, out var edit)) return;
        CommitText(id, edit.Box.Text ?? string.Empty, edit.Warn, final: false);
    }

    private void CommitText(int id, string text, TextBlock warn, bool final = true)
    {
        var before = CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id);
        if (before == null) return;
        string clean = text.Trim();
        bool draft = _draftId == id;
        if (clean.Length == 0)
        {
            if (!final) return;
            if (draft)
            {
                _draftId = null;
                if (_undo.Count > 0) _track = _undo.Pop();
                _selectedId = null;
                Rebuild();
                _host.ReviewPreview(_track);
                Say("Empty line removed.");
                RuntimeLog.Info("AiCommentary", $"{EasyTag}: an added line was left empty and removed.");
                return;
            }
            Change(t => CaptionReviewEdits.Delete(t, id), "Empty line deleted. Press Undo to bring it back.");
            return;
        }
        if (!draft && string.Equals(before.Text, clean, StringComparison.Ordinal)) return;
        if (draft) _draftId = null;
        else _undo.Push(_track);
        var next = CaptionReviewEdits.SetText(_track, id, clean);
        next = CaptionReviewEdits.MakeRoom(WithAutoEnd(next, id), Max);
        _track = next;
        _lastEditedId = id;
        var overlapping = CaptionReviewEdits.Overlapping(_track);
        if (CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id) is { } after && _editById.TryGetValue(id, out var edit))
        {
            SetWarning(warn, edit.Fit, after, overlapping);
            if (_toolsById.TryGetValue(id, out var tools))
                foreach (var t in tools.GetLogicalChildren().OfType<TextBlock>()) t.Text = $"{ShownLength(after):0.0} s";
        }
        _undoBtn.IsEnabled = _undo.Count > 0;
        _count.Text = CountText(CaptionReviewEdits.Lines(_track).Count, CaptionReviewEdits.ChangedText(_checkedForVoice, _track).Count);
        RefreshAsk();
        Say(Speaks ? "Words changed. Updating the voice…" : "Words changed.");
        _host.ReviewPreview(_track);
        RuntimeLog.Info("AiCommentary", $"{ReviewTag}: line #{id} text edited in the review list; its end follows the words.");
    }

    private List<(int Id, string Text)> PendingTyping()
    {
        var result = new List<(int, string)>();
        var lines = CaptionReviewEdits.Lines(_track);
        foreach (var (id, edit) in _editById)
        {
            string text = (edit.Box.Text ?? string.Empty).Trim();
            var line = lines.FirstOrDefault(l => l.Id == id);
            if (line != null && text.Length > 0 && (_draftId == id || !string.Equals(line.Text, text, StringComparison.Ordinal))) result.Add((id, text));
        }
        return result;
    }

    internal async Task KeepFromHostAsync()
    {
        if (_finished || _askCts != null) return;
        CommitTyping();
        if (CaptionReviewEdits.Lines(_track).Count == 0)
        {
            Activate();
            Say(CountText(0, 0));
            return;
        }
        RuntimeLog.Info("AiCommentary", $"{FixTag}: KEEP on the editor bar went through the caption list.");
        await AskHowToSayAsync(applyAfter: true);
    }

    internal void ShowLine(int id, bool focusWords)
    {
        if (_finished || !_rowById.TryGetValue(id, out var row)) return;
        if (_shownId is { } old && old != _playingId && _rowById.TryGetValue(old, out var oldRow))
            oldRow.BorderBrush = ThemeResources.Brush(this, "AppBorderBrush", Brushes.Gray);
        _shownId = id;
        SelectRow(id);
        row.BorderBrush = ThemeResources.Brush(this, "AppAccentBrush", Brushes.Gold);
        row.BringIntoView();
        if (!focusWords || !_editById.TryGetValue(id, out var edit)) return;
        Activate();
        Dispatcher.UIThread.Post(() => { edit.Box.Focus(); edit.Box.CaretIndex = edit.Box.Text?.Length ?? 0; });
    }

    internal void VoiceStatus(bool ready)
    {
        if (_finished || !Speaks) return;
        Say(ready ? VoiceReadyText : VoiceFailedText);
        if (!ready || _lastEditedId is not { } id || !_playAfterEdit) return;
        _lastEditedId = null;
        if (CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id) is { } line && FocusManager?.GetFocusedElement() is not TextBox)
        {
            RuntimeLog.Info("AiCommentary", $"{EasyTag}: line #{id} plays once after its change.");
            PlayLine(id, line);
        }
    }

    internal static double? FitEnd(CaptionTrack track, int id, double maxSec, Func<double, double>? toShown = null, Func<double, double>? fromShown = null)
    {
        toShown ??= x => x;
        fromShown ??= x => x;
        var lines = CaptionReviewEdits.Lines(track);
        var line = lines.FirstOrDefault(l => l.Id == id);
        if (line == null) return null;
        var next = lines.FirstOrDefault(l => l.Id != id && l.SourceStartSec > line.SourceStartSec);
        double startShown = toShown(line.SourceStartSec);
        double limit = Math.Min(toShown(maxSec), next == null ? toShown(maxSec) : toShown(next.SourceStartSec) - CaptionReviewEdits.Gap);
        for (double e = Math.Round(toShown(line.SourceEndSec), 1); e <= limit + 1e-6; e = Math.Round(e + FineStepSec, 1))
            if (!VoiceLineShortener.TooLongToSay(line.Text, e - startShown)) return Math.Max(fromShown(e), line.SourceEndSec);
        return null;
    }

    private void MakeItFit(int id)
    {
        if (FitEnd(_track, id, Max, Shown, Source) is not { } end) { Say(NoRoomToFit); return; }
        var line = CaptionReviewEdits.Lines(_track).First(l => l.Id == id);
        RuntimeLog.Info("AiCommentary", $"{FixTag}: line #{id} made longer to {end:0.0} s so the voice fits.");
        Change(t => CaptionReviewEdits.SetTimes(t, id, line.SourceStartSec, end, Min, Max), "Line made longer so the voice fits.", id, "fit");
    }

    private void CommitTyping()
    {
        _typingTimer.Stop();
        foreach (var (id, edit) in _editById.ToList())
            if (_editById.ContainsKey(id)) CommitText(id, edit.Box.Text ?? string.Empty, edit.Warn);
    }

    private void Change(Func<CaptionTrack, CaptionTrack> edit, string message, int? focusId = null, string? focusKey = null, string cannot = "That line cannot move any further.")
    {
        var next = edit(_track);
        if (next.Equals(_track)) { Say(cannot); return; }
        next = CaptionReviewEdits.MakeRoom(next, Max);
        _undo.Push(_track);
        _track = next;
        if (focusId is { } fid) { _selectedId = fid; _lastEditedId = fid; }
        Rebuild();
        Say(message);
        _host.ReviewPreview(_track);
        if (focusId is { } id) KeepInView(id, focusKey);
    }

    private void KeepInView(int id, string? key)
    {
        if (!_rowById.TryGetValue(id, out var row)) return;
        row.BringIntoView();
        if (key == null) return;
        string tag = $"{id}:{key}";
        var target = row.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => Equals(b.Tag, tag) && b.IsVisible);
        if (target == null) return;
        LastFocusKey = tag;
        Dispatcher.UIThread.Post(() => target.Focus());
    }

    internal void ApplyFromHost(CaptionTrack track, string message)
    {
        if (_finished) return;
        var next = track with { Lines = CaptionReviewEdits.Lines(track) };
        var typed = PendingTyping();
        foreach (var (id, text) in typed)
        {
            var was = CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id);
            var incoming = CaptionReviewEdits.Lines(next).FirstOrDefault(l => l.Id == id);
            if (was != null && incoming != null && string.Equals(was.Text, incoming.Text, StringComparison.Ordinal))
            {
                next = CaptionReviewEdits.SetText(next, id, text);
                if (_draftId == id) _draftId = null;
            }
        }
        if (next.Equals(_track)) return;
        _undo.Push(_track);
        _track = next;
        Rebuild();
        Say(message);
        if (typed.Count > 0) _host.ReviewPreview(_track);
        RuntimeLog.Info("AiCommentary", $"{EaseTag}: a timeline edit was copied into the open caption list.");
    }

    private void AddAtPlayhead() => AddAt(_host.ReviewPlayheadSec);

    internal void AddAt(double sourceSec)
    {
        if (_finished) return;
        CommitTyping();
        _undo.Push(_track);
        var (track, id) = CaptionReviewEdits.Add(_track, sourceSec, string.Empty, Min, Max);
        _track = track;
        _draftId = id;
        _selectedId = id;
        _host.ReviewPause();
        Rebuild();
        _host.ReviewPreview(_track);
        Say("New line added. Type its words, then press Enter.");
        RuntimeLog.Info("AiCommentary", $"{EasyTag}: empty line added at {sourceSec:0.0} s.");
        if (_rowById.TryGetValue(id, out var row)) row.BringIntoView();
        if (_editById.TryGetValue(id, out var edit))
        {
            Activate();
            Dispatcher.UIThread.Post(() => edit.Box.Focus());
        }
    }

    private void Undo()
    {
        if (_undo.Count == 0) return;
        _draftId = null;
        var now = _track;
        _track = _undo.Pop() with { VoiceVolume = now.VoiceVolume, DuckUnderVoice = now.DuckUnderVoice, CarveUnderVoice = now.CarveUnderVoice };
        if (_soundPanel != null) _soundPanel.IsVisible = Speaks;
        if (_volumeSlider != null) _volumeSlider.Value = VolumePercent(_track.VoiceVolume);
        _syncingStyle = true;
        try { foreach (var refresh in _styleRefresh) refresh(); }
        finally { _syncingStyle = false; }
        Rebuild();
        Say("Undone.");
        _host.ReviewPreview(_track);
    }

    internal void UndoFromHost()
    {
        if (_finished) return;
        CommitTyping();
        Activate();
        if (_undo.Count == 0) { Say("Nothing to undo in this list."); return; }
        Undo();
    }

    private void RefreshAsk()
    {
        _askBtn.IsVisible = Speaks;
        if (_askCts != null) return;
        int changed = CaptionReviewEdits.ChangedText(_checkedForVoice, _track).Count;
        _askBtn.IsEnabled = changed > 0;
        _askBtn.Content = changed > 0 ? $"{AskVoiceLabel} ({changed} line{(changed == 1 ? "" : "s")})" : AskVoiceLabel;
    }

    private async Task<bool> ThrowAwayAsync()
    {
        if (_finished || _askCts != null) return false;
        CommitTyping();
        string? ask = ThrowAwayQuestion(_editingKept, _undo.Count > 0 || !_track.Equals(_baseline));
        if (ask != null && !await _host.ReviewConfirmThrowAwayAsync(this, ask))
        {
            RuntimeLog.Info("AiCommentary", $"{EaseTag}: throw away cancelled; the list stays open.");
            return false;
        }
        Finish(false);
        return true;
    }

    private async Task AskHowToSayAsync(bool applyAfter)
    {
        if (_askCts != null) return;
        CommitTyping();
        var ids = CaptionReviewEdits.ChangedText(_checkedForVoice, _track);
        if (Speaks && ids.Count > 0)
        {
            var cts = _askCts = new CancellationTokenSource();
            _keepBtn.IsEnabled = _discardBtn.IsEnabled = false;
            _askBtn.IsEnabled = true;
            _askBtn.Content = StopAskLabel;
            Say($"Sending your {ids.Count} changed line(s) to the AI so the voice says them right… (text only, no pictures) Press Stop to skip.");
            try
            {
                var asked = _track;
                var (track, message) = await _host.ReviewAskHowToSayAsync(asked, ids, cts.Token);
                if (ReferenceEquals(asked, _track))
                {
                    _track = track;
                    _checkedForVoice = track;
                    _host.ReviewPreview(_track);
                }
                Say(message);
            }
            finally
            {
                _askCts = null;
                cts.Dispose();
                _discardBtn.IsEnabled = true;
                _keepBtn.IsEnabled = CaptionReviewEdits.Lines(_track).Count > 0;
                _count.Text = CountText(CaptionReviewEdits.Lines(_track).Count, CaptionReviewEdits.ChangedText(_checkedForVoice, _track).Count);
                RefreshAsk();
            }
        }
        if (applyAfter) Finish(true);
    }

    private void Finish(bool accept)
    {
        if (_finished) return;
        _finished = true;
        RuntimeLog.Info("AiCommentary", $"{ReviewTag}: review {(accept ? "kept" : "thrown away")} with {CaptionReviewEdits.Lines(_track).Count} line(s).");
        foreach (string line in Provenance(_original, _track)) RuntimeLog.Info("AiCommentary", $"{ProvenanceTag}: {line}");
        _host.ReviewFinish(accept, _track);
        Close();
    }

    internal void CloseFromHost()
    {
        if (!_finished) CommitTyping();
        _finished = true;
        Close();
    }

    private void Say(string text) => _status.Text = text;

    private void FollowPlayhead(bool scroll = true)
    {
        double sec = _host.ReviewPlayheadSec;
        if (_stopAtSec is { } stop)
        {
            var (pause, clear, seen) = StopCheck(sec, _stopFromSec, stop, _stopSeen);
            _stopSeen = seen;
            if (pause) _host.ReviewPause();
            if (clear) _stopAtSec = null;
        }
        int? now = CaptionReviewEdits.LineAt(_track, sec);
        if (now == _playingId) return;
        if (_playingId is { } old && _rowById.TryGetValue(old, out var oldRow))
            oldRow.BorderBrush = ThemeResources.Brush(this, "AppBorderBrush", Brushes.Gray);
        _playingId = now;
        if (now is { } id && _rowById.TryGetValue(id, out var row))
        {
            row.BorderBrush = ThemeResources.Brush(this, "AppAccentBrush", Brushes.Gold);
            if (scroll && FocusManager?.GetFocusedElement() is not TextBox) row.BringIntoView();
        }
    }

    private void PlaceBesideOwner()
    {
        if (Owner is not Window owner) return;
        double scale = owner.RenderScaling;
        int x = owner.Position.X + (int)Math.Max(0, (owner.Bounds.Width - Width - 8) * scale);
        int y = owner.Position.Y + (int)(60 * scale);
        Height = Math.Min(Height, Math.Max(MinHeight, owner.Bounds.Height - 120));
        Position = new PixelPoint(x, y);
    }
}
