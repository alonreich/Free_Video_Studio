using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using FreeVideoStudio.App.Infrastructure;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class UiSoundCueTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    public static TheoryData<UiCue, UiSoundStyle> EveryCueInEveryStyle()
    {
        var data = new TheoryData<UiCue, UiSoundStyle>();
        foreach (UiCue cue in Enum.GetValues<UiCue>())
            foreach (UiSoundStyle style in Enum.GetValues<UiSoundStyle>())
                data.Add(cue, style);
        return data;
    }

    [Theory]
    [MemberData(nameof(EveryCueInEveryStyle))]
    public void EveryCue_IsEmbeddedInEveryStyle_AndLeveledLikeTheOthers(UiCue cue, UiSoundStyle style)
    {
        using var stream = typeof(UiSoundEffect).Assembly.GetManifestResourceStream(UiSoundEffect.ResourceName(cue, style));
        Assert.NotNull(stream);
        var level = UiSoundEffect.CueLevel(cue, style);
        Assert.NotNull(level);
        Assert.True(level!.Value.PeakDbfs <= UiSoundEffect.PeakCeilingDbfs + 0.05, $"{style}/{cue} peak {level.Value.PeakDbfs:0.0}");
        Assert.InRange(level.Value.ShortTermDbfs, UiSoundEffect.TargetShortTermDbfs - 12, UiSoundEffect.TargetShortTermDbfs + 0.3);
    }

    [Fact]
    public void SettingsList_NamesEveryCueOnce_InPlainWords()
    {
        Assert.Equal(Enum.GetValues<UiCue>().OrderBy(c => c), UiSoundEffect.Catalog.Select(c => c.Cue).OrderBy(c => c));
        Assert.All(UiSoundEffect.Catalog, c => Assert.False(string.IsNullOrWhiteSpace(c.Label) || string.IsNullOrWhiteSpace(c.When)));
    }

    [Theory]
    [InlineData("Soft", UiSoundStyle.Soft)]
    [InlineData("crisp", UiSoundStyle.Crisp)]
    [InlineData("Current", UiSoundStyle.Current)]
    [InlineData("loud", UiSoundStyle.Current)]
    [InlineData(null, UiSoundStyle.Current)]
    [InlineData("7", UiSoundStyle.Current)]
    public void UnknownStyles_FallBackToTheCurrentSounds(string? name, UiSoundStyle expected)
        => Assert.Equal(expected, UiSoundEffect.ParseStyle(name));

    [Fact]
    public void SnapCue_PlaysOnlyWhenASnapStarts()
    {
        int plays = 0;
        var cue = new SnapCue(() => plays++);
        cue.Update(false);
        cue.Update(true);
        cue.Update(true);
        cue.Update(true);
        Assert.Equal(1, plays);
        cue.Update(false);
        cue.Update(true);
        Assert.Equal(2, plays);
    }

    [Fact]
    public void KeyboardMarksUndoRedoDropAndExport_EachHaveTheirCue()
    {
        string keys = Read("FreeVideoStudio.App", "MainWindow.Shortcuts.cs");
        Assert.Equal(2, Regex.Matches(keys, @"UiSoundEffect\.PlayMark\(\);\s*ShowTacticalFeedback\(\$""(Start|End) set at").Count);
        Assert.Contains("_projectSession.HistoryStepped += undo => { if (undo) UiSoundEffect.PlayUndo(); else UiSoundEffect.PlayRedo(); };", Read("FreeVideoStudio.App", "MainWindow.axaml.cs"));
        string session = Read("FreeVideoStudio.App", "Services", "ProjectSession.cs");
        Assert.Contains("Apply(previous);\n        HistoryStepped?.Invoke(true);", session);
        Assert.Contains("Apply(next);\n        HistoryStepped?.Invoke(false);", session);
        Assert.Contains("UiSoundEffect.PlayDrop();\n                await LoadVideoIntoEditorAsync(path, \"dropped\");", Read("FreeVideoStudio.App", "MainWindow.axaml.cs"));
        Assert.Contains("UiSoundEffect.PlayExportStart();\n        var result = await controller.ExecuteExportAsync(", Read("FreeVideoStudio.App", "MainWindow.Export.cs"));
        Assert.Contains("_zoomSnapCue.Update(_zoomDrag != ZoomDrag.None", Read("FreeVideoStudio.App", "GranularSpeedEditorWindow.axaml.cs"));
        Assert.Contains("_snapCue.Update(guideX.HasValue || guideY.HasValue);", Read("FreeVideoStudio.App", "CropToolWindow.axaml.cs"));
    }

    [Fact]
    public void Notices_PlayWarningOrError_AndThoseAreThrottled()
    {
        string notice = Read("FreeVideoStudio.App", "Controls", "FloatingNotice.cs");
        Assert.Contains("UiSoundEffect.PlayWarning();\n        Show(window, text, NoticeKind.Warning);", notice);
        Assert.Contains("UiSoundEffect.PlayError();\n        Show(window, text, NoticeKind.Error);", notice);
        string engine = Read("FreeVideoStudio.App", "UiSoundEffect.cs");
        Assert.Contains("private const double NoticeThrottleMs = 1500;", engine);
        Assert.Contains("(UiCue)cue is UiCue.Warning or UiCue.Error ? NoticeThrottleMs : MinThrottleMs", engine);
    }

    [Fact]
    public void RecordingStillSilencesEveryCue_AndThereAreNoCountdownBeeps()
    {
        Assert.Contains("_uiSoundMute = UiSoundEffect.Suppress();", Read("FreeVideoStudio.App", "VoiceOverWindow.axaml.cs"));
        Assert.Contains("if (Volatile.Read(ref _suppressionDepth) > 0) return;", Read("FreeVideoStudio.App", "UiSoundEffect.cs"));
        foreach (var file in Directory.GetFiles(RepoRoot.SourcePath("src", "FreeVideoStudio.App"), "VoiceOverWindow*.cs"))
            Assert.DoesNotMatch(new Regex(@"Countdown[^\n]*UiSoundEffect|UiSoundEffect[^\n]*Countdown"), File.ReadAllText(file));
    }

    [Fact]
    public void PreviewButtons_DoNotAlsoPlayTheGenericClick()
    {
        Assert.Null(UiSoundRouter.Resolve(new Button { Classes = { "Secondary", "CuePreview" } }));
        Assert.Null(UiSoundRouter.Resolve(new MenuItem { Name = "MenuUndo" }));
        Assert.Equal(UiCue.Click, UiSoundRouter.Resolve(new Button { Name = "SomeOtherBtn" }));
    }

    [AvaloniaFact]
    public void SoundSettings_ListEveryCueWithAPlayButton_AndAStylePicker()
    {
        var w = new Controls.SettingsWindow(FreeVideoStudio.Core.Infrastructure.ApplicationPaths.CreateDefault(), new FreeVideoStudio.Core.Ipc.SessionStateWriter((_, _) => System.Threading.Tasks.Task.FromResult(true)));
        Assert.Equal(UiSoundEffect.Catalog.Length, w.Vm.UiSoundCues.Count);
        Assert.All(w.Vm.UiSoundCues, r => Assert.StartsWith("Play the ", r.PlayName));
        Assert.True(w.Vm.UiSoundCues[0].Play.CanExecute(null));
        string xaml = File.ReadAllText(RepoRoot.SourcePath("src", "FreeVideoStudio.App", "Controls", "SettingsWindow.axaml"));
        Assert.Contains("ItemsSource=\"{Binding Vm.UiSoundCues}\"", xaml);
        Assert.Contains("Classes=\"Secondary CuePreview\" Content=\"▶\"", xaml);
        var combo = w.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.Name == "UiSoundStyleCombo");
        Assert.Equal(3, combo.ItemCount);
        w.Vm.UiSoundStyleIndex = 2;
        Assert.Equal(UiSoundStyle.Crisp, w.Vm.SelectedUiSoundStyle);
        Assert.Equal("Crisp", w.Vm.P.UiSoundStyle);
    }
}
