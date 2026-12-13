using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Media;
namespace FreeVideoStudio.App.Controls;
internal sealed partial class VideoBrowserWindow
{
    private bool _muted = true;
    private readonly FluidVolumeSlider _level = new()
    {
        Minimum = 0, Maximum = 100, Value = 60, Orientation = Orientation.Vertical, Width = 57,
        Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand), Opacity = 0, IsVisible = false
    };
    private readonly DispatcherTimer _fade = new();
    private async Task<bool> ApplyBrowserAudioAsync(MpvIpcClient player)
    {
        if (!(await player.SetPropertyDoubleAsync("volume", _level.Value)).Succeeded) return false;
        return (await player.SetPropertyAsync("mute", _muted ? "yes" : "no")).Succeeded;
    }
    internal static double PreviewVolumeStep(double level, bool up) => Math.Clamp(level + (up ? 5 : -5), 0, 100);
    private Grid BuildAudio()
    {
        var rail = new Grid { Width = 57, RowDefinitions = new("*,Auto"), Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,4,2,5) };
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Fill = Brushes.Transparent, StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Width = 20, Height = 20, Stretch = Stretch.Uniform, IsHitTestVisible = false
        };
        icon.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, icon.GetResourceObservable("AppOnRailInfoBrush"));
        var speaker = new Button { Content = icon, Name = "BrowserSpeaker", HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, MinWidth = 44, MinHeight = 44, Width = 44, Height = 44, Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0,0,0,4) };
        speaker.Classes.Add("Secondary");
        _level.Bind(ForegroundProperty, _level.GetResourceObservable("AppInfoBrush"));
        Avalonia.Automation.AutomationProperties.SetName(_level, "Preview volume");
        void Paint()
        {
            icon.Data = _muted || _level.Value == 0 ? MasterVolumeUi.SpeakerMuted : MasterVolumeUi.SpeakerOn;
            string action = _muted ? "Unmute preview" : "Mute preview";
            Avalonia.Automation.AutomationProperties.SetName(speaker, action);
            ToolTip.SetTip(speaker, (_muted ? "Preview sound is off. Click to turn it on." : "Click to turn the preview sound off.") + " Up and Down arrows change the volume.");
        }
        var idle = new System.Diagnostics.Stopwatch();
        void Reveal()
        {
            if (_closing || _closed) return;
            _level.IsVisible = true;
            _level.Opacity = 1;
            idle.Restart();
            _fade.Stop();
            if (rail.IsPointerOver || _level.IsInteracting || rail.IsKeyboardFocusWithin) return;
            _fade.Interval = TimeSpan.FromSeconds(3);
            _fade.Start();
        }
        _fade.Tick += (_, _) =>
        {
            if (rail.IsPointerOver || _level.IsInteracting || rail.IsKeyboardFocusWithin) { Reveal(); return; }
            _fade.Interval = TimeSpan.FromMilliseconds(40);
            _level.Opacity = Math.Clamp((5 - idle.Elapsed.TotalSeconds) / 2, 0, 1);
            if (_level.Opacity <= 0)
            {
                _level.IsVisible = false;
                _fade.Stop();
            }
        };
        rail.PointerEntered += (_, _) => Reveal();
        rail.GotFocus += (_, _) => Reveal();
        rail.LostFocus += (_, _) => Reveal();
        speaker.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Up or Key.Down)) return;
            e.Handled = true;
            _level.Value = PreviewVolumeStep(_level.Value, e.Key == Key.Up);
        };
        rail.PointerExited += (_, _) => Reveal();
        _level.PointerCaptureLost += (_, _) => Reveal();
        _level.ValueChanged += (_, _) =>
        {
            Paint();
            Reveal();
            if (_video.IpcClient is { } player && !_closing && !_closed)
                player.SetPropertyDoubleAsync("volume", _level.Value).Forget();
        };
        speaker.Click += async (_, _) =>
        {
            _muted = !_muted;
            if (!_muted && _level.Value == 0) _level.Value = 60;
            Paint();
            Reveal();
            if (_video.IpcClient is { } player && !(await player.SetPropertyAsync("mute", _muted ? "yes" : "no")).Succeeded)
                _previewMessage.Text = "Could not change the preview sound.";
        };
        Paint();
        Place(rail, _level, 0);
        Place(rail, speaker, 0, 1);
        return rail;
    }
}
