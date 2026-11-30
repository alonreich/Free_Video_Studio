using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Abstractions;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Core.Project;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

[CollectionDefinition("Ambient fault sink", DisableParallelization = true)]
public sealed class AmbientFaultSinkCollection
{
}

public sealed class PlaybackSpeedTests
{
    [Theory]
    [InlineData(0.0, true)]
    [InlineData(0.0005, true)]
    [InlineData(-0.0005, true)]
    [InlineData(0.1, false)]
    [InlineData(1.0, false)]
    public void IsFreeze_MatchesTheFreezeSentinel(double speed, bool expected)
        => Assert.Equal(expected, PlaybackSpeed.IsFreeze(speed));

    [Theory]
    [InlineData(0.05, 0.1)]
    [InlineData(9.0, 4.0)]
    [InlineData(1.5, 1.5)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    public void Clamp_KeepsSpeedInsideTheEditorRange(double speed, double expected)
        => Assert.Equal(expected, PlaybackSpeed.Clamp(speed), 6);

    [Theory]
    [InlineData(-2.0, false, 1.0)]
    [InlineData(double.NaN, false, 1.0)]
    [InlineData(0.0, true, 0.0)]
    [InlineData(0.02, true, 0.1)]
    [InlineData(6.0, true, 4.0)]
    [InlineData(2.0, true, 2.0)]
    public void TryNormalizeSegment_RejectsNonsenseAndClampsTheRest(double speed, bool ok, double expected)
    {
        Assert.Equal(ok, PlaybackSpeed.TryNormalizeSegment(speed, out double normalized));
        Assert.Equal(expected, normalized, 6);
    }
}

public sealed class ProjectDocumentRepairTests
{
    private static JsonObject ValidRoot()
    {
        var doc = new ProjectDocument
        {
            Source = new SourceClip { FilePath = @"C:\clips\a.mp4", DurationMs = 60_000, Width = 1920, Height = 1080, Fps = 60 },
            BaseSpeed = 1.0,
            Segments = new List<SpeedSegment> { new(1_000, 2_000, 2.0) },
            Cuts = new List<OutputTimeline.Cut> { new(3, 4) },
        };
        return ProjectSerializer.Write(doc);
    }

    [Fact]
    public void ValidDocument_OpensUnchangedWithNoRepairs()
    {
        ProjectDocument? doc = ProjectSerializer.Read(ValidRoot(), out string? error);
        Assert.Null(error);
        Assert.NotNull(doc);
        Assert.Empty(doc!.LoadRepairs);
        Assert.Single(doc.Segments);
        Assert.Equal(2.0, doc.Segments[0].Speed);
    }

    [Fact]
    public void ImpossibleValues_AreRepairedAtTheBoundaryAndListed()
    {
        JsonObject root = ValidRoot();
        root["base_speed"] = 25.0;
        var segments = (JsonArray)root["segments"]!;
        segments.Add(new JsonObject { ["start_ms"] = 5_000.0, ["end_ms"] = 4_000.0, ["speed"] = 1.0 });
        segments.Add(new JsonObject { ["start_ms"] = 6_000.0, ["end_ms"] = 7_000.0, ["speed"] = -2.0 });
        segments.Add(new JsonObject { ["start_ms"] = 8_000.0, ["end_ms"] = 9_000.0, ["speed"] = 12.0 });
        segments.Add(new JsonObject { ["start_ms"] = 10_000.0, ["end_ms"] = 11_000.0, ["speed"] = 1.0, ["zoom_x"] = 10, ["zoom_y"] = 10, ["zoom_w"] = -5, ["zoom_h"] = 100 });
        ((JsonArray)root["cuts"]!).Add(new JsonObject { ["start_sec"] = 9.0, ["end_sec"] = 8.0 });

        ProjectDocument doc = ProjectSerializer.Read(root, out _)!;

        Assert.Equal(PlaybackSpeed.Max, doc.BaseSpeed);
        Assert.Equal(3, doc.Segments.Count);
        Assert.Contains(doc.Segments, s => s.StartMs == 8_000 && s.Speed == PlaybackSpeed.Max);
        Assert.Contains(doc.Segments, s => s.StartMs == 10_000 && s.ZoomW is null && s.ZoomX is null);
        Assert.Single(doc.Cuts);
        Assert.NotEmpty(doc.LoadRepairs);
    }

    [Fact]
    public void FreezeSegments_SurviveRepair()
    {
        JsonObject root = ValidRoot();
        ((JsonArray)root["segments"]!).Add(new JsonObject { ["start_ms"] = 5_000.0, ["end_ms"] = 6_000.0, ["speed"] = 0.0 });
        ProjectDocument doc = ProjectSerializer.Read(root, out _)!;
        Assert.Contains(doc.Segments, s => s.StartMs == 5_000 && PlaybackSpeed.IsFreeze(s.Speed));
        Assert.Empty(doc.LoadRepairs);
    }

    [Fact]
    public void Repairs_DoNotChangeDocumentEquality()
    {
        ProjectDocument doc = ProjectSerializer.Read(ValidRoot(), out _)!;
        ProjectDocument withNote = doc with { LoadRepairs = new[] { "note" } };
        Assert.Equal(doc, withNote);
    }
}

[Collection("Ambient fault sink")]
public sealed class TaskForgetTests : IDisposable
{
    private readonly RecordingSink _sink = new();

    public TaskForgetTests()
    {
        Faults.ResetForTests();
        Faults.Install(_sink);
    }

    public void Dispose() => Faults.ResetForTests();

    [Fact]
    public async Task FaultedTask_WithoutMessage_IsRecordedAsRecoverableWithItsOrigin()
    {
        string marker = "forget-" + Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource();
        tcs.Task.Forget();
        tcs.SetException(new InvalidOperationException(marker));
        Fault fault = await _sink.WaitForAsync(marker);
        Assert.Equal(FaultTier.Recoverable, fault.Tier);
        Assert.Contains(nameof(FaultedTask_WithoutMessage_IsRecordedAsRecoverableWithItsOrigin), fault.TechnicalDetail);
    }

    [Fact]
    public async Task FaultedTask_WithMessage_IsDegradedAndNamesWhatStopped()
    {
        string marker = "forget-" + Guid.NewGuid().ToString("N");
        Task.FromException(new InvalidOperationException(marker)).Forget("The preview stopped.");
        Fault fault = await _sink.WaitForAsync(marker);
        Assert.Equal(FaultTier.Degraded, fault.Tier);
        Assert.Equal("The preview stopped.", fault.UserMessage);
    }

    [Fact]
    public async Task CancelledAndSuccessfulTasks_ReportNothing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Task.FromCanceled(cts.Token).Forget("should not show");
        Task.FromException(new OperationCanceledException()).Forget("should not show");
        Task.CompletedTask.Forget("should not show");
        await Task.Delay(50);
        Assert.DoesNotContain(_sink.Captured, f => f.UserMessage == "should not show");
    }

    private sealed class RecordingSink : IFaultSink
    {
        private readonly ConcurrentQueue<Fault> _faults = new();

        public IReadOnlyList<Fault> Captured => _faults.ToArray();

        public void Report(Fault fault) => _faults.Enqueue(fault);

        public async Task<Fault> WaitForAsync(string marker)
        {
            for (int i = 0; i < 200; i++)
            {
                Fault? hit = _faults.FirstOrDefault(f => (f.TechnicalDetail ?? string.Empty).Contains(marker, StringComparison.Ordinal));
                if (hit is not null) return hit;
                await Task.Delay(10);
            }
            throw new TimeoutException("The fault was never reported.");
        }
    }
}
