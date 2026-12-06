using System.Text.Json.Nodes;
using FreeVideoStudio.Core.Project;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class ProjectQaFieldsRoundTripTests
{
    private static ProjectDocument Doc() => new()
    {
        Source = new SourceClip { FilePath = @"C:\clips\game.mp4", DurationMs = 10_000, AudioTrack = 1 },
        ThumbnailMs = 6_500,
        EnableFade = false,
    };

    [Fact]
    public void ThumbnailFadesAndSoundTrack_AreRootKeys_AndRoundTrip()
    {
        JsonObject written = ProjectSerializer.Write(Doc());
        Assert.Equal(6_500, written["thumbnail"]!["time_ms"]!.GetValue<double>());
        Assert.False(written["fades"]!.GetValue<bool>());
        Assert.Equal(1, written["audio_track"]!.GetValue<int>());
        ProjectDocument read = Assert.IsType<ProjectDocument>(ProjectSerializer.Read(written, out _));
        Assert.Equal((6_500d, (bool?)false, (int?)1), (read.ThumbnailMs, read.EnableFade, read.Source.AudioTrack));
        Assert.Null(read.UnknownFields);
    }

    [Fact]
    public void OlderProjects_HaveNoThumbnailNoFadeChoiceAndTheDefaultTrack()
    {
        JsonObject written = ProjectSerializer.Write(Doc() with { ThumbnailMs = -1, EnableFade = null, Source = Doc().Source with { AudioTrack = null } });
        Assert.False(written.ContainsKey("thumbnail") || written.ContainsKey("fades") || written.ContainsKey("audio_track"));
        ProjectDocument read = Assert.IsType<ProjectDocument>(ProjectSerializer.Read(written, out _));
        Assert.Equal((-1d, (bool?)null, (int?)null), (read.ThumbnailMs, read.EnableFade, read.Source.AudioTrack));
    }

    [Fact]
    public void ThumbnailAndFadeChoice_TakePartInEquality_SoTheyAreUndoable()
    {
        Assert.NotEqual(Doc(), Doc() with { ThumbnailMs = 1_000 });
        Assert.NotEqual(Doc(), Doc() with { EnableFade = true });
        Assert.Equal(Doc(), Doc());
    }
}
