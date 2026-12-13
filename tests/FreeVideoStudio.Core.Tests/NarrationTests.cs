using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FreeVideoStudio.Core.LocalAi.Voice;
using FreeVideoStudio.Core.Media;
using FreeVideoStudio.Testing;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class NarrationTests
{
    private static string Work(string name)
    {
        string dir = Path.Combine(TestArtifactDirectory.SuiteWork(TestOutputSuite.Name), "Narration", name + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static CaptionTrack Track(CaptionVoice voice, string lang = "en", params (double S, double E, string T)[] lines)
        => new(Language: lang, Voice: voice, Lines: lines.Select((l, i) => new CaptionLine(i + 1, l.S, l.E, l.T)).ToList());

    private static float[] Tone(double seconds) => Enumerable.Range(0, (int)(seconds * KokoroVoice.SampleRate)).Select(i => 0.25f * MathF.Sin(i * 0.05f)).ToArray();

    [Fact]
    public void VoiceDuck_UserTakesOnly_MatchesTheOldExpressionExactly()
    {
        var take = new VoiceOverTake("a.wav", 0);
        var windows = VoiceDuck.GameWindows(take, 1.5, 2.25, userDuckOn: true).ToList();
        Assert.Equal("clip(clip((t-(1.5-0.3))/0.3,0,1)*clip(((3.75+0.3)-t)/0.3,0,1),0,1)", VoiceDuck.PulseExpr(windows));
        Assert.Empty(VoiceDuck.GameWindows(take, 1.5, 2.25, userDuckOn: false));
        Assert.Single(VoiceDuck.MusicWindows(take, 1.5, 2.25, protectOn: true));
        Assert.Equal(AudioFilterChain.VoiceProtectionPulseAt(2.0, [(1.5, 3.75)]), VoiceDuck.PulseAt(2.0, windows));
    }

    [Fact]
    public void VoiceDuck_Narration_UsesOnlyTheUsersChoicesPerLine()
    {
        var take = new VoiceOverTake("bed.wav", 0, GameDip: VoiceDuck.NarrationGameDip, Spans: [new(0, 1), new(3, 4)]);
        Assert.Empty(VoiceDuck.GameWindows(take, 10, 4, userDuckOn: true));
        Assert.Empty(VoiceDuck.MusicWindows(take, 10, 4, protectOn: true));
        var windows = VoiceDuck.NarrationWindows(take, 10, 4).ToList();
        Assert.Equal(2, windows.Count);
        Assert.Equal(1, VoiceDuck.PulseAt(10.5, windows), 6);
        Assert.Equal(0, VoiceDuck.PulseAt(12, windows));
        Assert.True(VoiceDuck.NarrationGameDip < AudioFilterChain.VoiceDuckDepth / 2);

        var off = take with { GameDip = 0 };
        Assert.True(off.IsNarration);
        Assert.False(off.Protects);
        Assert.Empty(VoiceDuck.NarrationWindows(off, 10, 4));
        Assert.Single(VoiceDuck.NarrationWindows(off with { Carve = true, Spans = null }, 10, 4));
    }

    [Fact]
    public void NarrationProtection_DuckOnly_CarveOnly_AndBoth()
    {
        string duck = string.Join(";", AudioFilterChain.NarrationProtection("[g]", "P", 0.35, false, "n", "[o]"));
        Assert.Equal("[g]volume='1.0-0.35*(P)':eval=frame[o]", duck);
        string carve = string.Join(";", AudioFilterChain.NarrationProtection("[g]", "P", 0, true, "n", "[o]"));
        Assert.Contains(AudioFilterChain.VoiceCarveEq, carve);
        Assert.EndsWith("[n_carved]anull[o]", carve);
        Assert.DoesNotContain("1.0-", carve);
        string both = string.Join(";", AudioFilterChain.NarrationProtection("[g]", "P", 0.35, true, "n", "[o]"));
        Assert.Contains(AudioFilterChain.VoiceCarveEq, both);
        Assert.EndsWith("[n_carved]volume='1.0-0.35*(P)':eval=frame[o]", both);
    }

    [Fact]
    public void CaptionTrack_RemembersDuckAndCarve_InJson_AndDefaultsOff()
    {
        var plain = new CaptionTrack(Voice: CaptionVoice.Female, Lines: [new CaptionLine(1, 1, 2, "Go.")]);
        Assert.False(plain.DuckUnderVoice);
        Assert.False(plain.CarveUnderVoice);
        Assert.DoesNotContain("duckUnderVoice", CaptionTrackJson.Write(plain)!.ToJsonString());
        var on = plain with { DuckUnderVoice = true, CarveUnderVoice = true };
        var back = CaptionTrackJson.Read(CaptionTrackJson.Write(on));
        Assert.True(back!.DuckUnderVoice);
        Assert.True(back.CarveUnderVoice);
        Assert.NotEqual(plain, on);
    }

    [Fact]
    public void Fit_AsksForFewerWordsBeforeFasterSpeech_AndKeepsABreath()
    {
        Assert.Equal(new FitDecision(1f, false), NarrationFit.Decide(2.0, 2.5));
        var hair = NarrationFit.Decide(2.05, 2.0);
        Assert.Equal(1.03f, hair.Speed);
        Assert.False(hair.NeedsShorterText);
        var mild = NarrationFit.Decide(2.2, 2.0);
        Assert.True(mild.NeedsShorterText);
        Assert.InRange(mild.Speed, 1.1f, NarrationFit.MaxSpeedUp);
        Assert.Equal(new FitDecision(NarrationFit.MaxSpeedUp, true), NarrationFit.Decide(4.0, 2.0));
        Assert.Equal(2.0 + 1.0 - NarrationFit.BreathSec, NarrationFit.Budget(2.0, 1.0), 9);
        Assert.Equal(2.0, NarrationFit.Budget(2.0, 0.2), 9);
    }

    [Fact]
    public void Fit_TrimFadesOutInsteadOfClicking()
    {
        var s = Enumerable.Repeat(0.5f, KokoroVoice.SampleRate * 2).ToArray();
        var cut = NarrationFit.TrimToBudget(s, 1.0, KokoroVoice.SampleRate, out bool trimmed);
        Assert.True(trimmed);
        Assert.Equal(KokoroVoice.SampleRate, cut.Length);
        Assert.Equal(0f, cut[^1], 4);
        Assert.Equal(0.5f, cut[0]);
        Assert.Same(s, NarrationFit.TrimToBudget(s, 3.0, KokoroVoice.SampleRate, out bool kept));
        Assert.False(kept);
    }

    [Fact]
    public void Planner_PlacesLinesInOutputTimeAndMeasuresTheGapAfter()
    {
        var track = Track(CaptionVoice.Female, "en", (10, 12, "one"), (16, 18, "two"));
        var timeline = OutputTimeline.Create(20_000, null, 2.0, 0);
        var slots = NarrationPlanner.Slots(track, timeline);
        Assert.Equal(2, slots.Count);
        Assert.Equal(5.0, slots[0].OutputStartSec, 3);
        Assert.Equal(1.0, slots[0].WindowSec, 3);
        Assert.Equal(2.0, slots[0].RoomAfterSec, 3);
        Assert.Equal(1.0, slots[1].RoomAfterSec, 3);
    }

    [Fact]
    public void Bed_KeepsEachLineAtItsPlaceAndAnchorsTheTake()
    {
        var bed = NarrationBed.Compose([(7.0, Tone(1)), (5.0, Tone(0.5))]);
        Assert.Equal(5.0, bed.AnchorOutputSec);
        Assert.Equal(3.0, bed.Seconds, 3);
        Assert.Equal(new SpeechSpan(0, 0.5), bed.Spans[0]);
        Assert.Equal(2.0, bed.Spans[1].StartSec, 6);
        var timeline = OutputTimeline.Create(20_000, null, 1.0, 0);
        var take = bed.ToTake("bed.wav", 5.0, timeline);
        Assert.Equal(0, take.OutputOffsetSec, 9);
        Assert.True(take.IsNarration);
        Assert.Equal(VoiceDuck.NarrationGameDip, take.GameDip);
    }

    [Fact]
    public void Builder_SpeaksOnceThenReusesTheCacheAndRevoicesOnlyEditedLines()
    {
        string cache = Work("cache");
        var timeline = OutputTimeline.Create(30_000, null, 1.0, 0);
        var calls = new List<(string Text, float Speed)>();
        SpeakLine speak = (text, _, _, speed, _) => { calls.Add((text, speed)); return Tone(1.0 / speed); };

        var track = Track(CaptionVoice.Male, "en", (1, 3, "first"), (10, 12, "second"));
        var first = NarrationBuilder.Build(track, timeline, cache, speak, CancellationToken.None)!;
        Assert.Equal(2, first.Synthesized);
        Assert.Equal(2, first.Spoken);
        Assert.NotNull(first.Take);
        Assert.True(File.Exists(first.Take!.Path));
        Assert.Equal(1.0, first.Take.StartSec);

        var cachedOnly = NarrationBuilder.Build(track, timeline, cache, null, CancellationToken.None)!;
        Assert.Equal(0, cachedOnly.Synthesized);
        Assert.Equal(first.Take.Path, cachedOnly.Take!.Path);

        var edited = track with { Lines = [track.Lines![0], track.Lines[1] with { Text = "second, edited" }] };
        Assert.Null(NarrationBuilder.Build(edited, timeline, cache, null, CancellationToken.None));
        calls.Clear();
        var rebuilt = NarrationBuilder.Build(edited, timeline, cache, speak, CancellationToken.None)!;
        Assert.Equal(1, rebuilt.Synthesized);
        Assert.Equal("second, edited", Assert.Single(calls).Text);
        Assert.NotEqual(first.Take.Path, rebuilt.Take!.Path);

        var female = NarrationBuilder.Build(track with { Voice = CaptionVoice.Female }, timeline, cache, speak, CancellationToken.None)!;
        Assert.Equal(2, female.Synthesized);
    }

    [Fact]
    public void Builder_TooLongLine_SpeedsUpThenFadesAtTheNextLine()
    {
        string cache = Work("fit");
        var timeline = OutputTimeline.Create(30_000, null, 1.0, 0);
        SpeakLine speak = (_, _, _, speed, _) => Tone(3.0 / speed);
        var track = Track(CaptionVoice.Female, "en", (1, 2, "long words here"), (3, 4, "next"));
        var build = NarrationBuilder.Build(track, timeline, cache, speak, CancellationToken.None)!;
        var line = build.Lines[0];
        Assert.Equal(NarrationFit.MaxSpeedUp, line.Speed);
        Assert.True(line.NeedsShorterText);
        Assert.True(line.Trimmed);
        Assert.Equal(2.0 - NarrationFit.BreathSec, line.Seconds, 3);
    }

    [Fact]
    public void Builder_OneBadLine_IsSkippedAndTheRestStillSpeak()
    {
        string cache = Work("bad");
        var timeline = OutputTimeline.Create(30_000, null, 1.0, 0);
        SpeakLine speak = (text, _, _, _, _) => text == "bad" ? throw new VoiceLineException("VOICENAN_01: no sound") : Tone(0.5);
        var build = NarrationBuilder.Build(Track(CaptionVoice.Female, "en", (1, 2, "bad"), (5, 6, "good")), timeline, cache, speak, CancellationToken.None)!;
        Assert.Equal(1, build.Spoken);
        Assert.NotNull(build.Lines[0].Problem);
        Assert.Equal(5.0, build.Take!.StartSec);
    }

    [Theory]
    [InlineData("he")]
    [InlineData("iw")]
    [InlineData("he-IL")]
    [InlineData("Hebrew")]
    [InlineData("Spanish")]
    [InlineData("ja")]
    public void OnlyEnglish_Speaks_AndVoiceOffNeverSpeaks(string lang)
    {
        Assert.False(NarrationBuilder.WantsVoice(Track(CaptionVoice.Female, lang, (1, 2, "x"))));
        Assert.False(NarrationBuilder.WantsVoice(Track(CaptionVoice.Off, "en", (1, 2, "x"))));
        Assert.True(NarrationBuilder.WantsVoice(Track(CaptionVoice.Male, "en", (1, 2, "x"))));
        Assert.True(NarrationBuilder.LanguageCanSpeak("English"));
        Assert.True(NarrationBuilder.LanguageCanSpeak("en-US"));
        Assert.True(NarrationBuilder.LanguageCanSpeak(null));
        var b = NarrationBuilder.Build(Track(CaptionVoice.Female, lang, (1, 2, "x")), OutputTimeline.Create(5000, null), Work("he"),
            (_, _, _, _, _) => throw new InvalidOperationException(), CancellationToken.None)!;
        Assert.Null(b.Take);
    }

    [Fact]
    public void CaptionJson_VoiceOffWritesNothingNew_AndVoiceRoundTrips()
    {
        var off = Track(CaptionVoice.Off, "en", (1, 2, "hi"));
        Assert.False(CaptionTrackJson.Write(off)!.ContainsKey("voice"));
        var on = off with { Voice = CaptionVoice.Male };
        Assert.Equal(on, CaptionTrackJson.Read(CaptionTrackJson.Write(on)));
        var json = CaptionTrackJson.Write(on)!;
        json["voice"] = "Robot";
        Assert.Equal(CaptionVoice.Off, CaptionTrackJson.Read(json)!.Voice);
    }

    [Fact]
    public void WhineFilter_RemovesTheModelsFixedTonesAndKeepsTheVoice()
    {
        static double Level(double hz)
        {
            int n = KokoroVoice.SampleRate * 2;
            var s = new float[n];
            for (int i = 0; i < n; i++) s[i] = 0.5f * MathF.Sin((float)(2 * Math.PI * hz * i / KokoroVoice.SampleRate));
            VoiceWhineFilter.Apply(s);
            double rms = Math.Sqrt(s.Skip(n / 2).Average(v => (double)v * v));
            return 20 * Math.Log10(rms / (0.5 / Math.Sqrt(2)));
        }
        Assert.True(Level(9600) < -30, $"9600 Hz left at {Level(9600):0.0} dB");
        Assert.True(Level(4800) < -30, $"4800 Hz left at {Level(4800):0.0} dB");
        foreach (double speech in new[] { 150.0, 500, 1000, 3000, 6000 })
            Assert.InRange(Level(speech), -0.5, 0.1);
    }

    [Fact]
    public void Cache_KeyChangesWhenTheVoiceOrSpeedChanges()
    {
        string a = NarrationBuilder.LineKey("hi", null, null, NarratorVoice.Male, 1f);
        Assert.NotEqual(a, NarrationBuilder.LineKey("hi", null, null, NarratorVoice.Female, 1f));
        Assert.NotEqual(a, NarrationBuilder.LineKey("hi", null, null, NarratorVoice.Male, 1.05f));
        Assert.Equal(a, NarrationBuilder.LineKey("hi", null, null, NarratorVoice.Male, 1f));
    }

    [Fact]
    public void Cache_ReadsBackWhatWasWrittenAndRefusesForeignFiles()
    {
        string dir = Work("wav");
        string path = Path.Combine(dir, "x.wav");
        KokoroSynthesizer.WriteWav(path, new[] { 0f, 0.5f, -0.5f });
        Assert.True(NarrationBuilder.TryReadWav(path, out var back));
        Assert.Equal(3, back.Length);
        Assert.Equal(0.5f, back[1], 3);
        File.WriteAllText(path, "not a wav");
        Assert.False(NarrationBuilder.TryReadWav(path, out _));
    }
}
