using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class CommentaryNoRoomTests : IDisposable
{
    private const double Offset = 53.125, Length = 34.708, Speed = 1.1;

    private static readonly TimeSpanSec[] Protected =
    [
        new(53.125, 62.775), new(63.525, 64.575), new(65.075, 67.525), new(70.075, 71.825), new(72.575, 74.575),
        new(75.575, 75.875), new(76.675, 78.825), new(79.625, 81.875), new(83.225, 86.075), new(86.625, 87.825)
    ];

    private const string Story = """
        {"summary":"A fight that ends well.","beats":[
          {"start":0,"end":4,"phase":"beginning","what":"Opening."},{"start":4,"end":14,"phase":"build-up","what":"Leaving."},
          {"start":14,"end":22,"phase":"build-up","what":"Crossing."},{"start":22,"end":30,"phase":"suspense","what":"Waiting."},
          {"start":30,"end":35,"phase":"climax","what":"Ending."}],
         "highlights":[{"t":1,"why":"first contact","kind":"danger"},{"t":13.3,"why":"leaves the room","kind":"decision"},
          {"t":17.4,"why":"a hit lands","kind":"payoff"},{"t":31.7,"why":"low health","kind":"danger"},{"t":33.7,"why":"it is over","kind":"payoff"}]}
        """;

    private const string FirstPart = """
        [{"start":1,"end":2.9,"event":1,"moment":"danger","text":"One two three four five six seven eight","confidence":0.9},
         {"start":13.3,"end":15,"event":13.3,"moment":"escape","text":"Green river stones under cold water","confidence":0.9},
         {"start":17.4,"end":19,"event":17.4,"moment":"payoff","text":"Bright paper lamps near wooden doors","confidence":0.9}]
        """;

    private const string SecondPart = """
        [{"start":12.7,"end":14.1,"event":12.7,"moment":"danger","text":"Loud metal drums behind brick walls","confidence":0.9},
         {"start":14.8,"end":15.7,"event":14.7,"moment":"payoff","text":"Soft yellow birds sing loudly","confidence":0.9}]
        """;

    private readonly string _video;
    private readonly Func<string, double, double, CancellationToken, Task<IReadOnlyList<AiImageInput>>>? _frames = CommentaryService.FrameSamplerForTests;

    public CommentaryNoRoomTests()
    {
        _video = Path.Combine(FreeVideoStudio.Testing.TestArtifactDirectory.SuiteWork(FreeVideoStudio.Testing.TestOutputSuite.Name), "no_room.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(_video)!);
        File.WriteAllBytes(_video, [0]);
        CommentaryService.ViaPlanOverride = _ => true;
        CommentaryService.FrameSamplerForTests = (_, _, _, _) => Task.FromResult<IReadOnlyList<AiImageInput>>([new([1], "image/jpeg", "0 s")]);
        CommentaryService.StillSamplerForTests = (_, _, _) => Task.FromResult<byte[]?>([1]);
        CommentarySound.ProbeForTests = (_, start, dur, _) => Task.FromResult(Measured(start, dur));
    }

    public void Dispose()
    {
        CommentaryService.ViaPlanOverride = null;
        CommentaryService.FrameSamplerForTests = _frames;
        CommentaryService.StillSamplerForTests = null;
        CommentarySound.ProbeForTests = null;
    }

    private static SoundEvidence Measured(double start, double dur) => new(
        Protected.Where(p => p.End > start && p.Start < start + dur)
            .Select(p => new TimeSpanSec(Math.Max(0, p.Start - start), Math.Min(dur, p.End - start))).ToList(), SoundEvidenceSource.Measured);

    private CommentaryRequest Request(IAiVisionProvider provider, bool voice) => new(_video, Offset, Length, AiVendor.Anthropic, "fixture",
        Profile: CommentaryProfile.Fortnite, Personality: CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer), ForVoice: voice,
        Timeline: OutputTimeline.Create(Length * 1000, null, Speed), TimelineOffsetSec: Offset, Provider: provider, Parallelism: 2);

    private async Task<(CommentaryResult Result, PartProvider Provider, List<string> Log)> RunAsync(string one, string two, bool voice, bool twoFirst = true)
    {
        var provider = new PartProvider(Story, one, two, twoFirst);
        var log = new List<string>();
        var result = await CommentaryService.GenerateCommentaryWithReportAsync(Request(provider, voice), "fixture",
            consoleLog: s => { lock (log) log.Add(s); });
        return (result, provider, log);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FiveLinesOverTalking_AreLeftOutForTheRightReason_WhicheverPartAnswersFirst(bool twoFirst)
    {
        var (result, provider, log) = await RunAsync(FirstPart, SecondPart, voice: true, twoFirst);

        Assert.Equal(twoFirst ? [2, 1] : [1, 2], provider.Finished);
        Assert.Empty(result.Track.Lines!);
        Assert.Equal((0, 2), (result.FailedChunks, result.TotalChunks));
        Assert.Equal((5, 5, 0), (result.Outcome!.Suggested, result.Outcome.NoRoom, result.Outcome.FitWithoutVoice));
        string Left(string text) => Assert.Single(log, l => l.Contains("left out \"" + text));

        Assert.Contains("event 54.1", Left("One two"));
        Assert.Contains("needs 3.50 s; largest eligible gap 0.00 s; only 3.23 s left before the next part of the story; protected sound covers the rest", Left("One two"));
        Assert.Contains("needs 2.70 s; largest eligible gap 0.00 s; only 1.14 s left before the next part of the story; protected sound covers the rest", Left("Green river"));
        Assert.Contains("largest eligible gap 0.54 s; protected sound covers the rest", Left("Bright paper"));
        Assert.Contains("largest eligible gap 0.19 s; protected sound covers the rest", Left("Loud metal"));
        Assert.Contains("needs 2.30 s; largest eligible gap 0.00 s; only 0.92 s left before the end of the selection; protected sound covers the rest", Left("Soft yellow"));
    }

    [Fact]
    public async Task CaptionsOnly_AlsoFindsNoRoomForTheSameFive()
    {
        var (result, _, _) = await RunAsync(FirstPart, SecondPart, voice: false);
        Assert.Empty(result.Track.Lines!);
        Assert.Equal((5, 5), (result.Outcome!.Suggested, result.Outcome.NoRoom));
    }

    [Fact]
    public async Task TheAiIsToldTheOnlyFreeMomentAndItsWordLimit_AndThatPartTwoHasNone()
    {
        var (_, provider, _) = await RunAsync(FirstPart, SecondPart, voice: true);
        string one = provider.Prompts[1], two = provider.Prompts[2];
        Assert.Contains("ONLY free moments in this clip: 14.6–16.8 s (say at most 4 words, about something that happens at 14.0 s or later)", one);
        Assert.DoesNotContain(";", one[one.IndexOf("ONLY free moments", StringComparison.Ordinal)..one.IndexOf("Put each line inside", StringComparison.Ordinal)]);
        Assert.Contains("NO free moment long enough for a line", two);
        Assert.Contains("A line of 5 words needs 2.3 seconds", one);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AShortLineForTheFreeMoment_IsKeptClearOfEverySound(bool voice)
    {
        const string fits = """[{"start":14.6,"end":16.8,"event":14.4,"moment":"decision","text":"Taking the long way","confidence":0.9}]""";
        var (result, _, _) = await RunAsync(fits, SecondPart, voice);

        var line = Assert.Single(result.Track.Lines!);
        Assert.Equal("Taking the long way", line.Text);
        var clock = OutputTimeline.Create(Length * 1000, null, Speed);
        double Out(double abs) => clock.SourceToOutput(abs - Offset);
        double from = Out(line.SourceStartSec), to = Out(line.SourceEndSec);
        Assert.InRange(from, Out(67.525) + CommentaryEditorial.SoundPadSec - 1e-6, Out(67.525) + CommentaryEditorial.SoundPadSec + CommentaryEditorial.ScanStepSec + 1e-6);
        Assert.True(to - from >= (voice ? 1.9 : 1.2) - 1e-6, $"only {to - from:0.00} s");
        Assert.All(Protected, p => Assert.True(to <= Out(p.Start) - CommentaryEditorial.SoundPadSec + 1e-6 || from >= Out(p.End) + CommentaryEditorial.SoundPadSec - 1e-6));
        Assert.Equal(3, result.Outcome!.Suggested);
    }

    [Fact]
    public void SpeakingWindows_StopAtJoinsAndTheNextStoryPart_AndLongLinesNeedTheVoiceOff()
    {
        var mix = CommentaryPersonality.FromPreset(CommentaryPreset.HypeStreamer);
        var c = new EditorialContext(mix, true, 0, 30, 0, SceneBreaks: [10.0], Beats: [new(0, 20, "a", "a"), new(20, 30, "b", "b")],
            Sound: new([new(0, 8), new(12, 18), new(21, 30)], SoundEvidenceSource.Measured));
        var windows = CommentaryEditorial.SpeakingWindows(c, 0, 30);
        Assert.Equal([(8.15, 10.0), (10.0, 11.85), (18.15, 20.5)], windows.Select(w => (Math.Round(w.StartSec, 2), Math.Round(w.EndSec, 2))));
        Assert.Equal([3, 3, 4], windows.Select(w => w.MaxWords));
        Assert.All(CommentaryEditorial.SpeakingWindows(c with { ForVoice = false }, 0, 30), w => Assert.Equal(mix.MaxWordsPerLine, w.MaxWords));
        Assert.Null(CommentaryEditorial.DescribeWindows(c with { Sound = new([], SoundEvidenceSource.Measured) }, 0, 30));
        Assert.Null(CommentaryEditorial.DescribeWindows(c with { Sound = SoundEvidence.Unknown }, 0, 30));
        Assert.Contains("just after this clip ends", CommentaryEditorial.DescribeWindows(c, 0, 8));
    }

    private static CommentaryResult Nothing(CommentaryOutcome? outcome, int failed = 0) => new(
        new CaptionTrack(CaptionStyle.Karaoke, CaptionPosition.BottomContent, CaptionTone.Hype, "English", []), failed, 2, null, outcome);

    private static string[] NoRoom(int n) => Enumerable.Repeat(CommentaryEditorial.NoRoomReason + ": speaking needs 2.70 s", n).ToArray();

    [Fact]
    public void TheMessageSaysWhatReallyHappened()
    {
        var empty = CommentaryOutcome.DescribeNoCaptions(Nothing(new(0, 0, [], 0, true)), selectedBlock: false, hadCaptions: false);
        Assert.Equal("The AI Suggested No Captions", empty.Title);
        Assert.Contains("Nothing was added", empty.Message);

        var five = CommentaryOutcome.DescribeNoCaptions(Nothing(new(5, 0, NoRoom(5), 0, true)), selectedBlock: false, hadCaptions: true);
        Assert.Contains("suggested 5 captions, but none of them fit", five.Message);
        Assert.Contains("Turning off the voice would not have helped", five.Message);
        Assert.Contains("\"Selected block only\"", five.Message);
        Assert.Contains("Your existing captions were not changed.", five.Message);
        Assert.DoesNotContain("Turn off SPEAK IT", five.Message);

        var voiceOnly = CommentaryOutcome.DescribeNoCaptions(Nothing(new(5, 0, NoRoom(5), 2, true)), false, false);
        Assert.Contains("Turn off SPEAK IT", voiceOnly.Message);
        Assert.Contains("room for 2 captions", voiceOnly.Message);

        var captionsOnly = CommentaryOutcome.DescribeNoCaptions(Nothing(new(1, 0, NoRoom(1), 0, false)), true, false);
        Assert.Contains("suggested 1 caption, but it did not fit", captionsOnly.Message);
        Assert.DoesNotContain("voice", captionsOnly.Message);

        var partial = CommentaryOutcome.DescribeNoCaptions(Nothing(new(0, 0, [], 0, true), failed: 1), false, false);
        Assert.Contains("1 of 2 parts could not be checked", partial.Message);

        var other = CommentaryOutcome.DescribeNoCaptions(Nothing(new(1, 0, ["it repeats a line already in the video"], 0, true)), false, false);
        Assert.Contains("it repeats a line already in the video", other.Message);
    }

    [Fact]
    public async Task EmptyPartialAndFailedRuns_AreToldApart()
    {
        var (empty, _, _) = await RunAsync("[]", "[]", voice: true);
        Assert.Equal((0, 0), (empty.Outcome!.Suggested, empty.FailedChunks));

        var (partial, _, _) = await RunAsync("[]", "not json", voice: true);
        Assert.Equal((0, 1, 2), (partial.Outcome!.Suggested, partial.FailedChunks, partial.TotalChunks));

        await Assert.ThrowsAsync<AiProviderException>(() => RunAsync("bad", "bad", voice: true));

        var quota = new PartProvider(Story, FirstPart, SecondPart, false) { Failure = new(AiVendor.Anthropic, AiProviderErrorKind.QuotaExhausted, "plan limit") };
        var refused = await Assert.ThrowsAsync<AiProviderException>(() => CommentaryService.GenerateCommentaryWithReportAsync(Request(quota, true), "fixture"));
        Assert.Equal(AiProviderErrorKind.QuotaExhausted, refused.Kind);

        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CommentaryService.GenerateCommentaryWithReportAsync(
            Request(new PartProvider(Story, FirstPart, SecondPart, false), true), "fixture", cancellationToken: stop.Token));
    }

    [AvaloniaFact]
    public void AUsageLine_IsNeverShownAsTheRootCause()
    {
        const string allowance = "Allowance: Anthropic Claude did not report remaining quota on this task.";
        var dialog = new ErrorDialogWindow();
        dialog.SetDetail(null);
        dialog.SetUsage(allowance);
        dialog.ShowAsNotice();
        dialog.Show();
        Assert.False(dialog.FindControl<Border>("DetailContainer")!.IsVisible);
        Assert.True(dialog.FindControl<Border>("UsageContainer")!.IsVisible);
        Assert.Equal(allowance, dialog.FindControl<SelectableTextBlock>("UsageText")!.Text);
        Assert.False(dialog.FindControl<TextBlock>("MessageIcon")!.IsVisible);
        Assert.True(dialog.FindControl<TextBlock>("NoticeIcon")!.IsVisible);
        dialog.Close();
    }

    [Fact]
    public void PitchCheckKeepsVoicedBurstsSeparateFromGameNoise()
    {
        int rate = CommentarySound.Rate;
        var noise = new Random(27);
        var samples = Enumerable.Range(0, rate * 4).Select(i => i < rate || i >= rate * 3 ? 0f
            : i < rate * 2 ? (float)Math.Sin(2 * Math.PI * 180 * i / rate) : (float)(noise.NextDouble() - 0.5)).ToArray();
        var active = CommentarySound.Detect(samples, rate);
        Assert.Equal(new TimeSpanSec(1, 3), Assert.Single(active));
        var sound = new SoundEvidence(active, SoundEvidenceSource.Measured) { LikelySpeech = CommentarySound.SpeechSpans(samples, active) };
        var combined = SoundEvidence.Combine([CommentarySound.Shift(sound, Offset)]);
        var speech = Assert.Single(combined.LikelySpeech!);
        Assert.Equal(Offset + 1, speech.Start, 4);
        Assert.InRange(speech.End, Offset + 2, Offset + 2.25);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GameReviewRescuesTheRecordedFailureWithoutChangingTheOriginalWords(bool voice)
    {
        CommentarySound.ProbeForTests = (_, start, dur, _) => Task.FromResult(Measured(start, dur) with { LikelySpeech = [] });
        var provider = new PartProvider(Story, FirstPart, SecondPart, true);
        var result = await CommentaryService.GenerateCommentaryWithReportAsync(Request(provider, voice) with { InteractiveReview = true }, "fixture");
        Assert.True(result.ReviewOverSound);
        Assert.Contains("game effects", provider.Prompts[1]);
        var first = Assert.Single(result.Track.Lines!, l => l.Text == "One two three four five six seven eight");
        Assert.True(first.LimitVoiceToLine);
        var clock = OutputTimeline.Create(Length * 1000, null, Speed);
        double end = clock.SourceToOutput(first.SourceEndSec - Offset);
        Assert.Equal(voice ? 4.109 : 2.609, end, 3);
        Assert.True(end <= clock.SourceToOutput(4) + CommentaryEditorial.SceneToleranceSec);
        Assert.Equal(0, result.FailedChunks);
    }

    [Fact]
    public async Task ReadableButLongVoiceLineReachesTheFitterWithoutCrossingSpeech()
    {
        const string words = """[{"start":14.6,"end":16.8,"event":14.4,"moment":"decision","text":"Taking the long way around the hill","confidence":0.9}]""";
        var provider = new PartProvider(Story, words, "[]", false);
        var result = await CommentaryService.GenerateCommentaryWithReportAsync(Request(provider, true) with { InteractiveReview = true }, "fixture");
        Assert.False(result.ReviewOverSound);
        var line = Assert.Single(result.Track.Lines!);
        Assert.True(line.LimitVoiceToLine);
        Assert.InRange(line.SourceEndSec, Offset + 15.8, Offset + 16.8);
        Assert.Equal(0, result.FailedChunks);
        Assert.Equal(1, result.Outcome!.Skipped);
        Assert.Single(provider.Prompts);
    }

    [Fact]
    public async Task TooShortOnFinishedClockSkipsEvenTheStoryRequest()
    {
        var provider = new PartProvider(Story, FirstPart, SecondPart, false) { Failure = new(AiVendor.Anthropic, AiProviderErrorKind.QuotaExhausted, "unexpected request") };
        var result = await CommentaryService.GenerateCommentaryWithReportAsync(Request(provider, true) with { DurationSec = 1.25, InteractiveReview = true }, "fixture");
        Assert.Empty(result.Track.Lines!);
        Assert.Equal(1, result.Outcome!.Skipped);
        Assert.Equal("No Space for a Caption", CommentaryOutcome.DescribeNoCaptions(result, false, false).Title);
    }

    [Theory]
    [InlineData(CommentaryProfile.Fortnite, true)]
    [InlineData(CommentaryProfile.OtherGame, true)]
    [InlineData(CommentaryProfile.Everyday, false)]
    public async Task OneSuggestionOverEffectsOffersReviewOnlyForGames(CommentaryProfile profile, bool rescue)
    {
        CommentarySound.ProbeForTests = (_, start, dur, _) => Task.FromResult(Measured(start, dur) with { LikelySpeech = [] });
        const string one = """[{"start":1,"end":2.9,"event":1,"moment":"danger","text":"Watch out","confidence":0.9}]""";
        var provider = new PartProvider(Story, one, "[]", false);
        var result = await CommentaryService.GenerateCommentaryWithReportAsync(Request(provider, true) with { InteractiveReview = true, Profile = profile }, "fixture");
        Assert.Equal(1, result.Outcome!.Suggested);
        Assert.Equal(rescue, result.ReviewOverSound);
        if (rescue) Assert.Equal("Watch out", Assert.Single(result.Track.Lines!).Text);
        else
        {
            Assert.Empty(result.Track.Lines!);
            Assert.Contains("Watch out", CommentaryOutcome.DescribeNoCaptions(result, false, false).Message);
        }
    }

    private sealed class PartProvider(string story, string one, string two, bool twoFirst) : IAiVisionProvider
    {
        private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Dictionary<int, string> Prompts { get; } = [];
        public List<int> Finished { get; } = [];
        public AiProviderException? Failure { get; init; }
        public AiVendor Vendor => AiVendor.Anthropic;
        public string DefaultModel => "fixture";
        public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);

        public async Task<string> GenerateJsonAsync(string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images,
            AiVideoInput? video, string jsonSchema, AiReasoningConfig? reasoning = null, GeminiCallOptions? options = null,
            Action<string>? userLog = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (Failure != null) throw Failure;
            int part = prompt.Contains("This clip is part 1 of 2", StringComparison.Ordinal) ? 1 : prompt.Contains("This clip is part 2 of 2", StringComparison.Ordinal) ? 2 : 0;
            if (part == 0) return story;
            lock (Prompts) Prompts[part] = prompt;
            if (part == (twoFirst ? 1 : 2)) await _first.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            lock (Prompts) Finished.Add(part);
            _first.TrySetResult();
            return part == 1 ? one : two;
        }
    }
}
