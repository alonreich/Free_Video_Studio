using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class AudioLayoutAndTrackTests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { AudioTempoFilterBuilderTests.FindRepoRoot(), "src" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    [Fact]
    public void Mono_IsCopiedToBothSpeakersAtUnity_SurroundIsMixedDownLikeThePlayer_StereoIsUntouched()
    {
        Assert.Equal("pan=stereo|c0=c0|c1=c0", AudioLayout.ToStereo(1));
        Assert.Null(AudioLayout.ToStereo(2));
        Assert.Equal("aformat=sample_fmts=fltp:channel_layouts=stereo", AudioLayout.ToStereo(6));
        Assert.Equal("", AudioLayout.Prefix(2));
        Assert.Equal("pan=stereo|c0=c0|c1=c0,", AudioLayout.Prefix(1));
        Assert.Equal(3.0103, AudioLayout.MonoLoudnessOffsetLu, 4);
    }

    [Fact]
    public void ExportInput_GetsALayoutStep_OnlyWhenTheSourceIsNotStereo()
    {
        Assert.Equal("[0:a]", AudioLayout.Input("[0:a]", 2, "[a_src_layout]", out string? none));
        Assert.Null(none);
        Assert.Equal("[a_src_layout]", AudioLayout.Input("[0:a:1]", 1, "[a_src_layout]", out string? mono));
        Assert.Equal("[0:a:1]pan=stereo|c0=c0|c1=c0[a_src_layout]", mono);
    }

    [Fact]
    public void LivePlayer_UpmixesOnlyMonoSources_WithAByteCountedLavfiGraph()
    {
        Assert.Equal("", AudioLayout.MpvAf(2));
        Assert.Equal("", AudioLayout.MpvAf(6));
        string af = AudioLayout.MpvAf(1);
        Assert.Equal($"@fvsmono:lavfi=graph=%{Encoding.UTF8.GetByteCount(AudioLayout.MonoToStereo)}%{AudioLayout.MonoToStereo}", af);
        Assert.Equal(af + ",@x:volume=1", AudioLayout.JoinAf(af, "@x:volume=1"));
        Assert.Equal("@x:volume=1", AudioLayout.JoinAf("", "@x:volume=1"));
    }

    [Theory]
    [InlineData(1, 0, true)]
    [InlineData(1, 2, true)]
    [InlineData(1, 6, true)]
    [InlineData(1, 1, false)]
    [InlineData(2, 1, false)]
    [InlineData(2, 2, false)]
    public void MonoOnAMonoOutput_IsNotUpmixed_BecauseTheOutputWouldSumItBackAt3dBLouder(int source, int output, bool upmix)
    {
        Assert.Equal(upmix, AudioLayout.WantsMonoUpmix(source, output));
        Assert.Equal(upmix, AudioLayout.MpvAf(source, output).Length > 0);
    }

    [Theory]
    [InlineData("mono", true)]
    [InlineData(" Mono ", true)]
    [InlineData("1", true)]
    [InlineData("1.0", true)]
    [InlineData("fc", true)]
    [InlineData("stereo", false)]
    [InlineData("auto-safe", false)]
    [InlineData("auto", false)]
    [InlineData(null, false)]
    public void AMonoOutputSetting_IsRecognised(string? option, bool mono)
        => Assert.Equal(mono, AudioLayout.IsMonoOutputOption(option));

    [Fact]
    public void LivePlayer_WatchesTheOutputLayout_AndReadsTheChannelsOptionInTheHook()
    {
        string client = Src("FreeVideoStudio.Core", "Media", "MpvIpcClient.cs");
        Assert.Contains("ObserveProperty(_mpvHandle, \"audio-out-params/channel-count\", MpvWrapper.MpvFormat.Double);", client);
        Assert.Contains("AudioLayout.IsMonoOutputOption(MpvWrapper.GetPropertyString(_mpvHandle, \"audio-channels\"))", client);
        Assert.Contains("AudioLayout.MpvAf(_sourceChannels, _outputChannels)", client);
    }

    [Fact]
    public void LiveFilter_KeepsTheMonoUpmixInFrontOfEveryFilterTheAppSets()
    {
        string mpv = Src("FreeVideoStudio.Core", "Media", "MpvIpcClient.cs");
        Assert.Contains("MpvWrapper.mpv_hook_add(_mpvHandle, 0, PreloadedHook, 0);", mpv);
        Assert.Contains("public const string PreloadedHook = \"on_preloaded\";", mpv);
        Assert.Contains("MpvWrapper.GetPropertyString(_mpvHandle, \"track-list\"), MpvWrapper.GetPropertyString(_mpvHandle, \"aid\"));", mpv);
        Assert.Contains("MpvWrapper.mpv_hook_continue(_mpvHandle, hook.Id);", mpv);
        Assert.Contains("ObserveProperty(_mpvHandle, \"audio-params/channel-count\"", mpv);
        Assert.Contains("return Enqueue([\"set\", \"af\", ComposedAfMarker]);", mpv);
        Assert.Contains("MpvWrapper.CommandAsync(_mpvHandle, request.Id, WithComposedAf(request.Arguments));", mpv);
    }

    [Theory]
    [InlineData("auto", 1)]
    [InlineData("", 1)]
    [InlineData("2", 6)]
    [InlineData("3", 2)]
    [InlineData("9", 1)]
    [InlineData("no", 0)]
    public void BeforePlaybackStarts_TheTrackThatWillPlayIsFound_LikeMpvPicksIt(string aid, int channels)
    {
        const string list = "[{\"id\":1,\"type\":\"video\"},{\"id\":1,\"type\":\"audio\",\"demux-channel-count\":2},"
            + "{\"id\":2,\"type\":\"audio\",\"demux-channel-count\":6},{\"id\":3,\"type\":\"audio\",\"default\":false,\"demux-channel-count\":2},"
            + "{\"id\":4,\"type\":\"audio\",\"default\":true,\"demux-channel-count\":1}]";
        Assert.Equal(channels, AudioLayout.ChannelsOfTrackToPlay(list, aid));
        Assert.Equal(0, AudioLayout.ChannelsOfTrackToPlay(null, aid));
        Assert.Equal(2, AudioLayout.ChannelsOfTrackToPlay("[{\"id\":1,\"type\":\"audio\",\"demux-channel-count\":2}]", "auto"));
    }

    [Theory]
    [InlineData("  Stream #0:0: Audio: pcm_s16le ([1][0][0][0] / 0x0001), 48000 Hz, mono, s16, 768 kb/s\n", true)]
    [InlineData("  Stream #0:1(eng): Audio: aac (LC) (mp4a / 0x6134706D), 48000 Hz, stereo, fltp, 192 kb/s (default)\n", false)]
    [InlineData("  Stream #0:0: Audio: ac3, 48000 Hz, 5.1(side), fltp, 448 kb/s\n", false)]
    [InlineData("  Stream #0:0: Audio: aac, 48000 Hz, stereo, fltp\nOutput #0, null, to 'pipe:':\n  Stream #0:0: Audio: pcm_s16le, 48000 Hz, mono, s16\n", false)]
    [InlineData("", false)]
    public void LoudnessMeter_RecognisesAMonoInput_OnlyFromTheInputSection(string log, bool mono)
        => Assert.Equal(mono, AudioLayout.FirstAudioIsMono(log));

    [Fact]
    public void LoudnessMeter_MeasuresTheTrackThatPlays_InTheLayoutItPlays()
    {
        string probe = Src("FreeVideoStudio.Core", "Media", "AudioLoudnessProbe.cs");
        Assert.Contains("args.AddRange(new[] { \"-map\", $\"0:a:{audioTrack}?\" });", probe);
        Assert.Contains("\"-af\", AudioLayout.Prefix(channels) + \"loudnorm=print_format=json\",", probe);
        Assert.Contains("AudioTrackChoice.Resolve(inputPath, streams)", probe);
        Assert.Contains("\"auto\" + AudioTrackChoice.MpvAid(inputPath)", probe);
    }

    [Fact]
    public void ProbeStreams_ListOnlyAudio_InOrder_WithChannelsNamesAndDefault()
    {
        var data = JsonNode.Parse("""
            {"streams":[
              {"index":0,"codec_type":"video"},
              {"index":1,"codec_type":"audio","channels":2,"tags":{"language":"eng","title":"Game"},"disposition":{"default":1}},
              {"index":2,"codec_type":"audio","channels":1,"tags":{"language":"und"},"disposition":{"default":0}},
              {"index":3,"codec_type":"audio","channels":6}
            ]}
            """)!.AsObject();
        var s = AudioStreamInfo.FromProbe(data);
        Assert.Equal(3, s.Count);
        Assert.Equal(new[] { 0, 1, 2 }, s.Select(x => x.Ordinal));
        Assert.Equal(new[] { 2, 1, 6 }, s.Select(x => x.Channels));
        Assert.Equal("Game (stereo, eng)", s[0].Label);
        Assert.Equal("Track 2 (mono)", s[1].Label);
        Assert.Equal("Track 3 (6 channels)", s[2].Label);
        Assert.True(s[0].IsDefault);
        Assert.Empty(AudioStreamInfo.FromProbe(null));
    }

    [Fact]
    public void TrackChoice_PinsThePlayerAndTheExportToTheSameTrack()
    {
        string path = Path.Combine(Path.GetTempPath(), $"fvs-track-{Guid.NewGuid():N}.mkv");
        var streams = new[] { new AudioStreamInfo(0, 2, null, null, false), new AudioStreamInfo(1, 2, null, null, true) };
        try
        {
            Assert.Null(AudioTrackChoice.Get(path));
            Assert.Equal("auto", AudioTrackChoice.MpvAid(path));
            Assert.Equal(1, AudioTrackChoice.Resolve(path, streams));

            AudioTrackChoice.Set(path, 0);
            Assert.Equal("1", AudioTrackChoice.MpvAid(path));
            Assert.Equal(0, AudioTrackChoice.Resolve(path, streams));
            Assert.Equal("[0:a:0]", AudioTrackChoice.FilterInput(0, 0, 2));

            AudioTrackChoice.Set(path.ToUpperInvariant(), 5);
            Assert.Equal("6", AudioTrackChoice.MpvAid(path));
            Assert.Equal(1, AudioTrackChoice.Resolve(path, streams));
            Assert.Equal("[0:a:1]", AudioTrackChoice.FilterInput(0, 5, 2));
            Assert.Equal("[3:a]", AudioTrackChoice.FilterInput(3, 0, 1));
        }
        finally
        {
            AudioTrackChoice.Set(path, null);
        }
        Assert.Equal("auto", AudioTrackChoice.MpvAid(path));
    }

    [Fact]
    public void EveryPlayerAndExport_UsesTheChosenTrack()
    {
        Assert.Contains("string aid = AudioTrackChoice.MpvAid(path);", Src("FreeVideoStudio.Core", "Media", "MpvIpcClient.cs"));
        string worker = Src("FreeVideoStudio.Core", "Media", "ProcessWorker.cs");
        Assert.Contains("string baseAudioLabel = AudioTrackChoice.FilterInput(0, audioTrack, sourceAudioStreams.Count);", worker);
        Assert.Contains("baseAudioLabel = AudioLayout.Input(baseAudioLabel, sourceAudioChannels, \"[a_src_layout]\", out string? layoutFilter);", worker);
        Assert.Contains("audioTrack: audioTrack).ConfigureAwait(false);", worker);
        Assert.Contains("string memeAudio = AudioLayout.Prefix(m.Channels) + \"aresample=48000:async=1\";", worker);
        Assert.Contains("musicTracks = await WithMusicChannelsAsync(musicTracks).ConfigureAwait(false);", worker);
        Assert.Contains("int track = AudioTrackChoice.Resolve(source, streams);",
            File.ReadAllText(Path.Combine(AudioTempoFilterBuilderTests.FindRepoRoot(), "src", "FreeVideoStudio.App", "Services", "VoiceOverPreviewRenderer.cs")));
        string merger = Src("FreeVideoStudio.Core", "Media", "MergerWorker.cs");
        Assert.Contains("{MergeClipGraph.MonoPrefix(fileChannels[i])}aformat=", merger);
        Assert.Contains("inputChannels: fileChannels[i]", merger);
        Assert.Contains("memeFiles[k].Channels", merger);
    }

    [Fact]
    public void VoiceStudioPreview_UsesTheChosenTrack_AndPlaysMonoAtUnity()
    {
        var plan = new VoiceOverPlaybackPlan(0, 4, new List<SpeedSegment>(), 1.0);
        string graph = plan.BuildGraph(true, audioTrack: 1, trackCount: 2, channels: 1).Graph;
        Assert.StartsWith("[0:a:1]pan=stereo|c0=c0|c1=c0[a_vo_layout];", graph);
        Assert.Contains("[a_vo_layout]", graph[graph.IndexOf(';')..]);
        string plain = plan.BuildGraph(true).Graph;
        Assert.DoesNotContain("pan=stereo", plain);
        Assert.Contains("[0:a]", plain);
    }

    private const string Canvas = "scale=1920:1080:flags=lanczos,setsar=1";
    private const string MemeCanvas = "scale=1920:1080:force_original_aspect_ratio=decrease,pad=1920:1080:(ow-iw)/2:(oh-ih)/2,format=yuv420p";

    [Fact]
    public void MergerClipsAndMemes_ConvertMonoBeforeTheStereoPin()
    {
        var mono = MergeClipGraph.Build(0, "[0:v]", "[0:a]", 0, 3, EdlEffects.None, 1.0, Canvas, MemeCanvas,
            new[] { new MergeMemeInput(4, false, true, 1.0, 1.0, Channels: 1) }, inputChannels: 1);
        string all = string.Join(";", mono.Filters);
        Assert.Contains("asetpts=PTS-STARTPTS,pan=stereo|c0=c0|c1=c0,aformat=sample_fmts=fltp:channel_layouts=stereo", all);
        Assert.Contains("[4:a]atrim=duration=1.000000,asetpts=PTS-STARTPTS,pan=stereo|c0=c0|c1=c0,aformat=", all);

        var stereo = MergeClipGraph.Build(0, "[0:v]", "[0:a]", 0, 3, EdlEffects.None, 1.0, Canvas, MemeCanvas,
            new[] { new MergeMemeInput(4, false, true, 1.0, 1.0) });
        Assert.DoesNotContain("pan=stereo", string.Join(";", stereo.Filters));
    }

    [Theory]
    [InlineData(1, "pan=stereo|c0=c0|c1=c0,atrim=")]
    [InlineData(6, "aformat=sample_fmts=fltp:channel_layouts=stereo,atrim=")]
    [InlineData(2, "]atrim=")]
    public void MusicTracks_AreConvertedToStereoLikeThePreviewPlaysThem(int channels, string expected)
    {
        var tracks = new List<MusicTrack> { new("song.wav", 0, 8, Channels: channels) };
        var (chain, _) = AudioFilterChain.Build(new JsonObject(), 0, 8, 1.0, false, 0, null, 48000, tracks, 1, 8, "[0:a]");
        string song = chain.Single(c => c.StartsWith("[1:a]", StringComparison.Ordinal));
        Assert.Contains(expected, song);
    }

    [Fact]
    public async Task NativeProbe_ReportsChannelsTitlesAndTracks_LikeFfprobe()
    {
        if (!OperatingSystem.IsWindows()) return;
        string root = AudioTempoFilterBuilderTests.FindRepoRoot();
        string ffmpeg = Path.Combine(root, "binaries", "ffmpeg.exe"), ffprobe = Path.Combine(root, "binaries", "ffprobe.exe");
        string work = Path.Combine(Path.GetTempPath(), $"fvs-tracks-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        try
        {
            string file = Path.Combine(work, "tracks.mka");
            var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string a in new[] { "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=1",
                "-filter_complex", "[0:a]asplit=2[m][s];[s]aformat=channel_layouts=5.1[six]",
                "-map", "[m]", "-map", "[six]", "-metadata:s:a:0", "title=Microphone", "-c:a", "pcm_s16le", file })
                psi.ArgumentList.Add(a);
            var r = await AsyncProcessRunner.RunAsync(psi, TimeSpan.FromSeconds(60));
            Assert.True(r.ExitCode == 0, r.StandardError);

            var native = await MediaMetadataProbe.ProbeAsync(ffprobe, file, TimeSpan.FromSeconds(15), default, MediaProbeBackend.Native);
            var external = await MediaMetadataProbe.ProbeAsync(ffprobe, file, TimeSpan.FromSeconds(15), default, MediaProbeBackend.Ffprobe);
            var a1 = AudioStreamInfo.FromProbe(native.Data);
            var a2 = AudioStreamInfo.FromProbe(external.Data);
            Assert.Equal(new[] { 1, 6 }, a1.Select(x => x.Channels));
            Assert.Equal(a2.Select(x => x.Channels), a1.Select(x => x.Channels));
            Assert.Equal("Microphone", a1[0].Title);
            Assert.Equal(a2.Select(x => x.Title), a1.Select(x => x.Title));
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }
}
