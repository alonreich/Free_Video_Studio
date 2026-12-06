using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Controls;

public sealed class AudioTrackRow
{
    public AudioTrackRow(AudioStreamInfo track, bool isCurrent, System.Action choose)
    {
        Ordinal = track.Ordinal;
        Label = track.Label;
        IsCurrent = isCurrent;
        Choose = new ViewModels.RelayCommand(choose);
    }

    public int Ordinal { get; }
    public string Label { get; }
    public bool IsCurrent { get; }
    public System.Windows.Input.ICommand Choose { get; }
    public string Tip => IsCurrent ? "Keep this sound track (the one playing now)." : "Use this sound track for the preview and the export.";
    public string AutomationName => $"Use sound track {Ordinal + 1}";
}

public partial class AudioTrackDialogWindow : Window
{
    public ObservableCollection<AudioTrackRow> Rows { get; } = new();

    public int ChosenTrack { get; private set; } = -1;

    public AudioTrackDialogWindow()
    {
        AvaloniaXamlLoader.Load(this);
        DialogFit.Apply(this, drag: true);
        DataContext = this;
    }

    public void SetTracks(IReadOnlyList<AudioStreamInfo> tracks, int current)
    {
        Rows.Clear();
        foreach (var track in tracks)
        {
            int ordinal = track.Ordinal;
            Rows.Add(new AudioTrackRow(track, ordinal == current, () => { ChosenTrack = ordinal; Close(); }));
        }
    }

    public static async Task<int> ChooseAsync(Window owner, IReadOnlyList<AudioStreamInfo> tracks, int current)
    {
        try
        {
            var dlg = new AudioTrackDialogWindow();
            dlg.SetTracks(tracks, current);
            await dlg.ShowDialog(owner);
            return dlg.ChosenTrack >= 0 ? dlg.ChosenTrack : current;
        }
        catch (System.Exception ex)
        {
            RuntimeLog.Fail("DIALOG", $"Sound track picker failed, keeping track {current + 1}: {ex.Message}");
            return current;
        }
    }
}
