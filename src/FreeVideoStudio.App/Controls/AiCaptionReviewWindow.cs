using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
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
    void ReviewPlayFrom(double sec);
    void ReviewPause();
    void ReviewPreview(CaptionTrack track);
    Task<(CaptionTrack Track, string Message)> ReviewAskHowToSayAsync(CaptionTrack track, IReadOnlyList<int> lineIds, CancellationToken ct);
    void ReviewFinish(bool accept, CaptionTrack track);
}

internal sealed class AiCaptionReviewWindow : Window
{
    public const string ReviewTag = CaptionReviewEdits.Tag;
    public const string PronTag = VoicePronunciationHints.Tag;
    public const double NudgeSec = 0.5;
    public const string WindowTitle = "Check Your AI Captions";
    public const string HelpLine = "Nothing changes in your video until you press KEEP. Click ▶ to see and hear a line. Type to change its words. Use the buttons to move it, make it longer or shorter, or delete it.";
    public const string AddLabel = "＋ Add a line at the play position";
    public const string UndoLabel = "↶ Undo";
    public const string PlayAllLabel = "▶ Play from the start";
    public const string AskVoiceLabel = "Ask the AI how to say new words";
    public const string KeepLabel = "✔ KEEP these captions";
    public const string DiscardLabel = "✖ Throw them away";
    public const string CancelEditLabel = "✖ Cancel my changes";
    public const string WriteNewLabel = "Write new captions with AI…";
    public const string SoundTag = "AIREVIEWSOUND_01";
    public const string TimesTag = "AIREVIEWTIMES_01";
    public const string DuckLabel = "Lower the game and music while the AI voice talks (ducking)";
    public const string CarveLabel = "Cut a space in the game and music sound for the voice (EQ carving)";

    private readonly ICaptionReviewHost _host;
    private readonly bool _speaks;
    private readonly Stack<CaptionTrack> _undo = new();
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly Dictionary<int, Border> _rowById = new();
    private readonly Dictionary<int, (TextBox Box, TextBlock Warn)> _editById = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _count = new() { FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _undoBtn = new() { Content = UndoLabel };
    private readonly Button _askBtn = new() { Content = AskVoiceLabel };
    private readonly Button _keepBtn = new() { Content = KeepLabel, MinWidth = 170 };
    private readonly Button _discardBtn = new() { Content = DiscardLabel };
    private readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private CaptionTrack _track;
    private readonly CaptionTrack _original;
    private CaptionTrack _checkedForVoice;
    private CancellationTokenSource? _askCts;
    private int? _playingId;
    private bool _finished;

    public CaptionTrack Track => _track;

    public AiCaptionReviewWindow(ICaptionReviewHost host, CaptionTrack track, Action? writeNew = null)
    {
        _host = host;
        _track = track with { Lines = CaptionReviewEdits.Lines(track) };
        if (writeNew == null) _track = WithRememberedSound(_track, SettingsManager.Instance.AiVoiceDuckLast, SettingsManager.Instance.AiVoiceCarveLast);
        _checkedForVoice = _track;
        _original = _track;
        _speaks = track.Speaks;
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
        playAll.Click += (_, _) => _host.ReviewPlayFrom(_host.ReviewBounds.Min);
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
            ToolTip.SetTip(again, "Closes this list without changes and opens AI Captions to write new lines. Your captions stay until you keep new ones.");
            again.Click += (_, _) => { Finish(false); writeNew(); };
            controls.Add(again);
        }
        foreach (var b in controls)
        {
            b.Margin = new Thickness(0, 0, 8, 6);
            tools.Children.Add(b);
        }

        var scroll = new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        _askBtn.Classes.Add("Secondary");
        _askBtn.Classes.Add(AiIcon.ButtonClass);
        _askBtn.IsVisible = _speaks;
        ToolTip.SetTip(_askBtn, "Sends only your changed lines (text, no pictures) to your AI so the voice says names and game words right. Happens by itself when you press KEEP.");
        _askBtn.Click += async (_, _) => await AskHowToSayAsync(applyAfter: false);
        _discardBtn.Classes.Add("Danger");
        _discardBtn.Click += (_, _) => Finish(false);
        if (writeNew != null) _discardBtn.Content = CancelEditLabel;
        ToolTip.SetTip(_discardBtn, writeNew != null ? "Closes this list. Your captions stay as they were." : "Removes all the new AI captions. Your video stays as it was.");
        _keepBtn.Classes.Add("Success");
        ToolTip.SetTip(_keepBtn, "Puts these captions on your video. Ctrl+Z in the editor takes them off again.");
        _keepBtn.Click += async (_, _) => await AskHowToSayAsync(applyAfter: true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_discardBtn);
        buttons.Children.Add(_keepBtn);

        var footer = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        if (_speaks) footer.Children.Add(BuildSoundPanel());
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
        _follow.Tick += (_, _) => FollowPlayhead();
        Opened += (_, _) => { PlaceBesideOwner(); _follow.Start(); };
        Closed += (_, _) => { _follow.Stop(); _askCts?.Cancel(); };
        Rebuild();
    }

    internal static CaptionTrack WithRememberedSound(CaptionTrack track, bool duck, bool carve)
        => track with { DuckUnderVoice = duck, CarveUnderVoice = carve };

    internal static int VolumePercent(double volume) => (int)Math.Round(VoiceOverLevel.Clamp(volume) * 100.0);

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
        AutomationPropertiesName(slider, "AI voice volume");
        ToolTip.SetTip(slider, "How loud the AI voice is in the preview and in the finished video. 150% is the normal level.");
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Avalonia.Controls.Primitives.RangeBase.ValueProperty) return;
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
        };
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

    private TextBox TimeBox(int id, int number, bool start, double sec)
    {
        var box = new TextBox { Text = ClockText(sec), Width = 66, Padding = new Thickness(4, 2), HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationPropertiesName(box, $"{(start ? "Start" : "End")} time of line {number}");
        ToolTip.SetTip(box, $"When this line {(start ? "starts" : "ends")}, as minutes:seconds (for example 1:05.5). Press Enter to set it.");
        void Commit()
        {
            var line = CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id);
            if (line == null) return;
            double current = start ? line.SourceStartSec : line.SourceEndSec;
            if (!EditCaptionDialogWindow.TryParseTime(box.Text, out double typed))
            {
                box.Text = ClockText(current);
                Say("Type a time like 1:05.5 (minutes:seconds).");
                return;
            }
            if (Math.Abs(typed - current) < 0.05) { box.Text = ClockText(current); return; }
            double s = start ? typed : line.SourceStartSec;
            double e = start ? typed + (line.SourceEndSec - line.SourceStartSec) : typed;
            if (e <= s) { box.Text = ClockText(current); Say("The end must be after the start."); return; }
            RuntimeLog.Info("AiCommentary", $"{TimesTag}: line #{id} {(start ? "start" : "end")} typed as {typed:0.0} s.");
            Change(t => CaptionReviewEdits.SetTimes(t, id, s, e, Min, Max), start ? "Start time set." : "End time set.");
        }
        box.LostFocus += (_, _) => Commit();
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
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
        double sec = Math.Max(0, l.SourceEndSec - l.SourceStartSec);
        if (speaks && VoiceLineShortener.TooLongToSay(l.Text, sec))
            return $"⚠ Too many words to say in {sec:0.#} s. Remove a few words or press \"Longer\".";
        return null;
    }

    internal static string CountText(int lines, int changed)
        => lines == 0 ? "No caption lines. Press \"Add a line\" or throw them away."
            : $"{lines} caption line{(lines == 1 ? "" : "s")}{(changed > 0 ? $" · {changed} changed by you" : "")}";

    private void Rebuild()
    {
        _rows.Children.Clear();
        _rowById.Clear();
        _editById.Clear();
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
        _keepBtn.IsEnabled = lines.Count > 0;
        RefreshAsk();
        _playingId = null;
        FollowPlayhead();
    }

    private Border BuildRow(int number, CaptionLine line, IReadOnlyCollection<int> overlapping)
    {
        int id = line.Id;
        var play = new Button { Content = $"▶ {number}", MinWidth = 64 };
        play.Classes.Add("Primary");
        ToolTip.SetTip(play, "Play the video from this line.");
        play.Click += (_, _) => _host.ReviewPlayFrom(CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id)?.SourceStartSec ?? line.SourceStartSec);
        var left = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 8, 0) };
        left.Children.Add(play);
        left.Children.Add(TimeBox(id, number, true, line.SourceStartSec));
        left.Children.Add(TimeBox(id, number, false, line.SourceEndSec));

        var box = new TextBox { Text = line.Text, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, MinHeight = 34 };
        AutomationPropertiesName(box, $"Words of line {number}");
        var warn = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeResources.Brush(this, "AppWarningBrush", Brushes.Orange) };
        SetWarning(warn, line, overlapping);
        _editById[id] = (box, warn);
        box.LostFocus += (_, _) => CommitText(id, box.Text ?? string.Empty, warn);
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) { CommitText(id, box.Text ?? string.Empty, warn); e.Handled = true; }
            else if (e.Key == Key.Escape) { box.Text = CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id)?.Text ?? box.Text; e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var middle = new StackPanel { Spacing = 2 };
        middle.Children.Add(box);
        middle.Children.Add(warn);

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, MaxWidth = 210, Margin = new Thickness(8, 0, 0, 0) };
        actions.Children.Add(Small("◀ Earlier", $"Move this line {NudgeSec} s earlier.", () => Change(t => CaptionReviewEdits.Move(t, id, -NudgeSec, Min, Max), "Moved earlier.")));
        actions.Children.Add(Small("Later ▶", $"Move this line {NudgeSec} s later.", () => Change(t => CaptionReviewEdits.Move(t, id, NudgeSec, Min, Max), "Moved later.")));
        actions.Children.Add(Small("⤓ Move here", "Move this line to where the video is now.", () => Change(t => CaptionReviewEdits.MoveTo(t, id, _host.ReviewPlayheadSec, Min, Max), "Moved to the play position.")));
        actions.Children.Add(Small("− Shorter", $"Show this line {NudgeSec} s less.", () => Change(t => CaptionReviewEdits.Resize(t, id, -NudgeSec, Min, Max), "Made shorter.")));
        actions.Children.Add(Small("+ Longer", $"Show this line {NudgeSec} s more.", () => Change(t => CaptionReviewEdits.Resize(t, id, NudgeSec, Min, Max), "Made longer.")));
        var del = Small("🗑 Delete", "Remove this line. Undo brings it back.", () => Change(t => CaptionReviewEdits.Delete(t, id), $"Line {number} deleted. Press Undo to bring it back."));
        del.Classes.Add("Danger");
        actions.Children.Add(del);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(left);
        grid.Children.Add(middle);
        grid.Children.Add(actions);
        return new Border
        {
            Child = grid,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(2),
            BorderBrush = ThemeResources.Brush(this, "AppBorderBrush", Brushes.Gray),
            Background = ThemeResources.Brush(this, "AppPanelBrush", Brushes.Transparent),
            Tag = id,
        };
    }

    private double Min => _host.ReviewBounds.Min;
    private double Max => _host.ReviewBounds.Max;

    private Button Small(string text, string tip, Action click)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(6, 2) };
        b.Classes.Add("Secondary");
        ToolTip.SetTip(b, tip);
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

    private void SetWarning(TextBlock warn, CaptionLine line, IReadOnlyCollection<int> overlapping)
    {
        string? w = Warning(line, _speaks, overlapping);
        warn.Text = w ?? string.Empty;
        warn.IsVisible = w != null;
    }

    private void CommitText(int id, string text, TextBlock warn)
    {
        var before = CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id);
        if (before == null || string.Equals(before.Text, text.Trim(), StringComparison.Ordinal)) return;
        if (text.Trim().Length == 0) { Change(t => CaptionReviewEdits.Delete(t, id), "Empty line deleted. Press Undo to bring it back."); return; }
        _undo.Push(_track);
        _track = CaptionReviewEdits.SetText(_track, id, text);
        if (CaptionReviewEdits.Lines(_track).FirstOrDefault(l => l.Id == id) is { } after) SetWarning(warn, after, CaptionReviewEdits.Overlapping(_track));
        _undoBtn.IsEnabled = true;
        _count.Text = CountText(CaptionReviewEdits.Lines(_track).Count, CaptionReviewEdits.ChangedText(_checkedForVoice, _track).Count);
        RefreshAsk();
        Say(_speaks ? "Words changed. The voice is updating; press ▶ to hear it." : "Words changed.");
        _host.ReviewPreview(_track);
        RuntimeLog.Info("AiCommentary", $"{ReviewTag}: line #{id} text edited in the review list.");
    }

    private void CommitTyping()
    {
        foreach (var (id, edit) in _editById.ToList())
            CommitText(id, edit.Box.Text ?? string.Empty, edit.Warn);
    }

    private void Change(Func<CaptionTrack, CaptionTrack> edit, string message)
    {
        var next = edit(_track);
        if (next.Equals(_track)) { Say("That line cannot move any further."); return; }
        _undo.Push(_track);
        _track = next;
        Rebuild();
        Say(message);
        _host.ReviewPreview(_track);
    }

    private void AddAtPlayhead()
    {
        _undo.Push(_track);
        var (track, id) = CaptionReviewEdits.Add(_track, _host.ReviewPlayheadSec, string.Empty, Min, Max);
        _track = track;
        _host.ReviewPause();
        Rebuild();
        _host.ReviewPreview(_track);
        Say("New line added. Type its words, then press Enter.");
        if (_rowById.TryGetValue(id, out var row)) row.BringIntoView();
        if (_editById.TryGetValue(id, out var edit))
            Dispatcher.UIThread.Post(() => { edit.Box.Focus(); edit.Box.SelectAll(); });
    }

    private void Undo()
    {
        if (_undo.Count == 0) return;
        _track = _undo.Pop();
        Rebuild();
        Say("Undone.");
        _host.ReviewPreview(_track);
    }

    private void RefreshAsk()
    {
        int changed = CaptionReviewEdits.ChangedText(_checkedForVoice, _track).Count;
        _askBtn.IsEnabled = changed > 0 && _askCts == null;
        _askBtn.Content = changed > 0 ? $"{AskVoiceLabel} ({changed} line{(changed == 1 ? "" : "s")})" : AskVoiceLabel;
    }

    private async Task AskHowToSayAsync(bool applyAfter)
    {
        if (_askCts != null) return;
        CommitTyping();
        var ids = CaptionReviewEdits.ChangedText(_checkedForVoice, _track);
        if (_speaks && ids.Count > 0)
        {
            var cts = _askCts = new CancellationTokenSource();
            _keepBtn.IsEnabled = _askBtn.IsEnabled = _discardBtn.IsEnabled = false;
            Say($"Sending your {ids.Count} changed line(s) to the AI so the voice says them right… (text only, no pictures)");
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
        _finished = true;
        Close();
    }

    private void Say(string text) => _status.Text = text;

    private void FollowPlayhead()
    {
        int? now = CaptionReviewEdits.LineAt(_track, _host.ReviewPlayheadSec);
        if (now == _playingId) return;
        if (_playingId is { } old && _rowById.TryGetValue(old, out var oldRow))
            oldRow.BorderBrush = ThemeResources.Brush(this, "AppBorderBrush", Brushes.Gray);
        _playingId = now;
        if (now is { } id && _rowById.TryGetValue(id, out var row))
        {
            row.BorderBrush = ThemeResources.Brush(this, "AppAccentBrush", Brushes.Gold);
            if (FocusManager?.GetFocusedElement() is not TextBox) row.BringIntoView();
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
