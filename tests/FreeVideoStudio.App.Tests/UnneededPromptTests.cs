using System.IO;
using System.Text.RegularExpressions;
using FreeVideoStudio.App;
using FreeVideoStudio.App.Controls;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class UnneededPromptTests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(Path.Combine(RepoRoot.Path, Path.Combine(new[] { "src", "FreeVideoStudio.App" }), Path.Combine(parts)));

    private static string Body(string source, string signature)
    {
        int start = source.IndexOf(signature, System.StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing {signature}");
        int open = source.IndexOf('{', start);
        int depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[start..(i + 1)];
        }
        return source[start..];
    }

    [Fact]
    public void Volume_slider_is_not_an_edit_so_it_never_re_arms_the_save_question()
    {
        string wireup = Src("MainWindow.Wireup.cs");
        Assert.DoesNotContain("volSliderForRecovery", wireup);
        Assert.DoesNotMatch(new Regex(@"VolumeSliderCtl[\s\S]{0,200}ScheduleRecoveryStateSave"), wireup);
    }

    [Fact]
    public void Tool_buttons_open_straight_away_and_remove_lives_in_the_right_click_menu()
    {
        Assert.Equal("EDITDIRECT_01", MainWindow.EditDirectTag);
        Assert.DoesNotContain("AskEditOrRemoveAsync", Src("MainWindow.Wireup.cs"));
        Assert.DoesNotContain("AskEditOrRemoveAsync", Src("VideoMergerWindow.MusicButton.cs"));
        string quick = Src("MainWindow.QuickRemove.cs");
        Assert.Contains("Remove speed changes", quick);
        Assert.Contains("Remove voice over", quick);
        Assert.Contains("Remove music", quick);
        Assert.Contains("RemoveBackgroundMusic(", quick);
        Assert.Contains("SaveRecoveryState(label: \"remove speed segments\")", quick);
        Assert.Contains("InstallMusicRemoveMenu", Src("VideoMergerWindow.axaml.cs"));
    }

    [Fact]
    public void Undo_back_to_the_exported_video_counts_as_clean_again()
    {
        string session = Src("Services", "ProjectSession.cs");
        Assert.Contains("ExportMatchTag = \"EXPORTMATCH_01\"", session);
        Assert.Contains("RefreshExportedClean();", Body(session, "public void Undo()"));
        Assert.Contains("RefreshExportedClean();", Body(session, "public void Redo()"));
        Assert.Contains("_projectSession?.MarkExported();", Src("MainWindow.Export.cs"));
    }

    [Fact]
    public void Music_wizard_closes_quietly_when_nothing_changed_and_names_the_kept_music()
    {
        string close = Body(Src("MusicWizardWindow.axaml.cs"), "protected override async void OnClosing");
        Assert.Contains("!HasChangesSinceOpening", close);
        Assert.Contains("stays on the video", MusicWizardWindow.DiscardMessage(editingExistingMusic: true));
        Assert.Contains("will not be added", MusicWizardWindow.DiscardMessage(editingExistingMusic: false));
    }

    [Fact]
    public void Music_reset_needs_no_question_because_undo_brings_the_cut_back()
    {
        string reset = Body(Src("MusicWizardWindow.Steps.cs"), "private async Task ResetPartAsync()");
        Assert.DoesNotContain("AskAsync", reset);
        Assert.Contains("Ctrl+Z", reset);
    }

    [Fact]
    public void Crop_finish_and_save_does_not_ask_again()
    {
        Assert.Equal("CROPFINISH_01", CropToolWindow.FinishSaveTag);
        string save = Body(Src("CropToolWindow.axaml.cs"), "private async Task SaveAndReturnAsync(object? sender)");
        Assert.DoesNotContain("AskAsync", save);
        Assert.Contains("if (!_edit.Dirty)", save);
    }

    [Fact]
    public void Voice_timing_change_is_kept_with_a_notice_instead_of_a_dialog()
    {
        string timing = Body(Src("MainWindow.VoiceTiming.cs"), "private async Task ResolveVoiceTimingChangeAsync()");
        Assert.DoesNotContain("ConfirmDialogWindow.AskAsync", timing);
        Assert.Contains("Ctrl+Z", MainWindow.VoiceTimingNotice);
        Assert.Contains("review", MainWindow.VoiceTimingNotice);
    }

    [Fact]
    public void Settings_reset_buttons_and_cancel_do_not_ask()
    {
        string tools = Src("Controls", "SettingsWindow.Tools.cs");
        Assert.DoesNotContain("AskAsync", Body(tools, "private void RestoreTab()"));
        Assert.DoesNotContain("AskAsync", Body(tools, "private void ResetAllSettings()"));
        string cancel = Body(Src("Controls", "SettingsWindow.axaml.cs"), "private void OnCancelClicked");
        Assert.Contains("DiscardAndClose();", cancel);
        Assert.DoesNotContain("RequestCloseAsync", cancel);
        Assert.Equal("SETCANCEL_01", SettingsWindow.CancelDiscardsTag);
    }

    [Fact]
    public void Finished_screen_buttons_act_at_once_even_with_an_old_settings_file()
    {
        string finished = Src("Controls", "FinishedDialogWindow.axaml.cs");
        Assert.DoesNotContain("ConfirmFinishedDialogExit", finished);
        Assert.Contains("DialogResult = 2;", Body(finished, "private void OnUploadNewClicked"));
        Assert.Contains("DialogResult = 1;", Body(finished, "private void OnExitClicked"));
        Assert.Equal("FINISHNOASK_01", FinishedDialogWindow.NoAskTag);
    }
}
