using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class PreviewMixSignatureMemoTests
{
    private static string Read(params string[] parts) => File.ReadAllText(RepoRoot.SourcePath(new[] { "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    [Fact]
    public void TakeLengths_AreReadFromDiskAtMostEveryTwoSeconds_NotOnEveryTick()
    {
        long size = 100;
        var memo = new FileLengthMemo { Measure = _ => size };
        for (long t = 0; t < FileLengthMemo.RefreshMs; t += 20) Assert.Equal(100, memo.Get("take1.wav", t));
        Assert.Equal(1, memo.Measurements);
        size = 250;
        Assert.Equal(100, memo.Get("take1.wav", FileLengthMemo.RefreshMs - 1));
        Assert.Equal(250, memo.Get("take1.wav", FileLengthMemo.RefreshMs));
        Assert.Equal(2, memo.Measurements);
        Assert.Equal(250, memo.Get("TAKE1.WAV", FileLengthMemo.RefreshMs + 5));
        Assert.Equal(2, memo.Measurements);
    }

    [Fact]
    public void MissingTake_CountsAsZeroLength_AndNeverThrows()
    {
        var memo = new FileLengthMemo();
        Assert.Equal(0, memo.Get(Path.Combine(Path.GetTempPath(), $"fvs-missing-{Guid.NewGuid():N}.wav"), 0));
        Assert.Equal(0, memo.Get(null, 0));
    }

    [Fact]
    public void Signature_UsesTheMemos_AndStillComparesEveryTick()
    {
        string mix = Read("FreeVideoStudio.App", "MainWindow.PreviewMix.cs");
        string sig = mix[mix.IndexOf("private string? PreviewMixSignature()", StringComparison.Ordinal)..];
        Assert.DoesNotContain("new FileInfo(", sig);
        Assert.DoesNotContain("NarrationService.Signature(", sig);
        Assert.Contains("string? narration = NarrationSignatureMemo(_viewModel.CaptionTrack);", sig);
        Assert.Contains("long len = _takeLengths.Get(t.Path, Environment.TickCount64);", sig);
        Assert.Contains("if (track != null && ReferenceEquals(memo.Track, track)) return memo.Text;", mix);
        Assert.Contains("if (_mixGate.Observe(PreviewMixSignature(), now) && wasActive != PreviewMixActive) OnPreviewMixActiveChanged();", mix);
    }

    [Fact]
    public void CaptionEdits_ReplaceTheTrack_SoAReferenceMemoCanNeverGoStale()
    {
        string lane = Read("FreeVideoStudio.App", "GranularSpeedEditorWindow.CaptionsLane.cs");
        Assert.Contains("ApplyCaptionEdit(track with { Lines = updatedLines }", lane);
        Assert.Contains("_edit.CaptionTrack = next.Lines is { Count: > 0 } ? next : null;", lane);
        Assert.DoesNotContain("_edit.CaptionTrack.Lines.Add", lane);
        Assert.True(typeof(CaptionTrack).GetProperty(nameof(CaptionTrack.Lines))!.PropertyType == typeof(System.Collections.Generic.IReadOnlyList<CaptionLine>));
    }

    [Fact]
    public async Task PreviewMixRender_RunsFfmpegBelowNormalPriority_SoPlaybackStaysSmooth()
    {
        Assert.Contains("priority: ProcessPriorityClass.BelowNormal).ConfigureAwait(false);", Read("FreeVideoStudio.Core", "Media", "ProcessWorker.cs"));
        var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "/c", "echo", "ok" }) psi.ArgumentList.Add(a);
        var (exit, output, _) = await AsyncProcessRunner.RunAsync(psi, TimeSpan.FromSeconds(30), priority: ProcessPriorityClass.BelowNormal);
        Assert.Equal(0, exit);
        Assert.Contains("ok", output);
    }
}
