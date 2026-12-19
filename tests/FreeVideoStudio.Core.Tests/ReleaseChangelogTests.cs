using FreeVideoStudio.Core.Infrastructure;
using FvsBuild;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class ReleaseChangelogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fvs-relnotes-tests-" + Guid.NewGuid().ToString("N"));

    private const string Sample = """
        # Title

        Intro line.

        ---

        ## Upcoming
        - **Faster export:** Videos save twice as fast.
        - **Fixed a freeze:** The preview no longer stops.

        ## v2026.10.13.2238 — 2026-10-13
        - Older one.

        ## v2026.10.11.1830
        - Older two.
        """;

    [Fact]
    public void Promote_RenamesUpcomingToTheBuiltVersion_AndOpensAFreshUpcoming()
    {
        ReleaseChangelog log = ReleaseChangelog.Parse(Sample);
        log.Promote(ReleaseChangelog.UpcomingTitle, "2026.10.17.0905", new DateOnly(2026, 10, 17), keepReleases: 5);
        string text = log.ToString();

        ReleaseChangelog again = ReleaseChangelog.Parse(text);
        Assert.Empty(again.Find(ReleaseChangelog.UpcomingTitle)!.Bullets);
        ReleaseChangelog.Section newest = again.Releases[0];
        Assert.Equal("2026.10.17.0905", newest.Version);
        Assert.Contains("2026-10-17", newest.Heading, StringComparison.Ordinal);
        Assert.Equal(2, newest.Bullets.Count);
        Assert.True(text.IndexOf("## Upcoming", StringComparison.Ordinal) < text.IndexOf("## v2026.10.17.0905", StringComparison.Ordinal));
        Assert.Contains("Intro line.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Promote_KeepsOnlyTheNewestReleases_RetentionIsEnforcedNotRemembered()
    {
        ReleaseChangelog log = ReleaseChangelog.Parse(Sample);
        log.Promote(ReleaseChangelog.UpcomingTitle, "2026.10.17.0905", new DateOnly(2026, 10, 17), keepReleases: 2);
        Assert.Equal(["2026.10.17.0905", "2026.10.13.2238"], log.Releases.Select(r => r.Version));
    }

    [Fact]
    public void Promote_RefusesAMissingStagingSectionOrADuplicateVersion()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ReleaseChangelog.Parse("# T\n\n## v1.0.0.0\n- a\n").Promote("Upcoming", "2.0.0.0", new DateOnly(2026, 1, 1), 5));
        Assert.Throws<InvalidOperationException>(() =>
            ReleaseChangelog.Parse(Sample).Promote("Upcoming", "2026.10.13.2238", new DateOnly(2026, 1, 1), 5));
    }

    [Fact]
    public void Parse_KeepsCrLfFiles_CrLf()
    {
        string crlf = Sample.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
        ReleaseChangelog log = ReleaseChangelog.Parse(crlf);
        log.Promote("Upcoming", "2026.10.17.0905", new DateOnly(2026, 10, 17), 5);
        string text = log.ToString();
        Assert.Contains("\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\r", text, StringComparison.Ordinal);
        Assert.Equal(text.Split("\r\n").Length - 1, text.Count(c => c == '\n'));
    }

    [Theory]
    [InlineData("**Faster export:** Videos save twice as fast.", true)]
    [InlineData("**Fix:** NODROPPER_01 stops the dropper pattern.", false)]
    [InlineData("**Fix:** `UpdateService` no longer crashes.", false)]
    [InlineData("**Fix:** UpdatePreparer.cs checks space.", false)]
    [InlineData("**Fix:** UpdateService.StartBackgroundUpdate retries.", false)]
    [InlineData("**Fix:** Calls Run() less often.", false)]
    public void Lint_RejectsJargonInUserNotes(string bullet, bool clean)
    {
        Assert.Equal(clean, ReleaseChangelog.LintUserNotes([bullet]).Count == 0);
    }

    [Fact]
    public void Lint_RejectsEmptyNotes_DuplicateHeadlines_AndTooManyBullets()
    {
        Assert.NotEmpty(ReleaseChangelog.LintUserNotes([]));
        Assert.NotEmpty(ReleaseChangelog.LintUserNotes(["**Same:** one.", "**same:** two."]));
        Assert.NotEmpty(ReleaseChangelog.LintUserNotes(Enumerable.Range(0, ReleaseChangelog.MaxUserBullets + 1).Select(i => $"**Item {i}:** text.").ToList()));
        Assert.NotEmpty(ReleaseChangelog.LintUserNotes([new string('a', ReleaseChangelog.MaxUserBulletLength + 1)]));
    }

    [Fact]
    public void PlainHighlights_GivesTheCardShortPlainText()
    {
        string notes = "- **Faster export:** Videos save [twice](https://x) as fast.\n- Plain bullet `code`.\n- third\n";
        Assert.Equal(["Faster export", "Plain bullet code."], ReleaseChangelog.PlainHighlights(notes, 2, headlinesOnly: true));
        Assert.Equal("Faster export: Videos save twice as fast.", ReleaseChangelog.PlainHighlights(notes, 1)[0]);
        Assert.Empty(ReleaseChangelog.PlainHighlights(null, 4));
    }

    [Fact]
    public void TheRepositoryChangelogsFollowTheReleaseContract()
    {
        string repo = AudioTempoFilterBuilderTests.FindRepoRoot();
        ReleaseChangelog user = ReleaseChangelog.Parse(File.ReadAllText(Path.Combine(repo, "docs", "CHANGELOG.md")));
        ReleaseChangelog.Section? upcoming = user.Find(ReleaseChangelog.UpcomingTitle);
        Assert.NotNull(upcoming);
        Assert.Same(upcoming, user.Sections[0]);
        Assert.Empty(ReleaseChangelog.LintUserNotes(upcoming!.Bullets.Count == 0 ? ["**Placeholder:** none."] : upcoming.Bullets));
        Assert.True(user.Releases.Count <= ReleaseChangelog.PublicReleasesKept);

        ReleaseChangelog technical = ReleaseChangelog.Parse(File.ReadAllText(Path.Combine(repo, "docs", "changes.md")));
        Assert.NotNull(technical.Find(ReleaseChangelog.UnreleasedTitle));
        Assert.True(technical.Releases.Count <= ReleaseChangelog.TechnicalReleasesKept);
    }

    [Fact]
    public void Retain01_KeepsTenReleases_AndNeverTouchesPreReleasesDraftsOrNonVersions()
    {
        string json = """
            [
              {"tagName":"v2026.10.22.0900","isDraft":false,"isPrerelease":false},
              {"tagName":"v2026.10.21.0900","isDraft":false,"isPrerelease":false},
              {"tagName":"v2026.10.20.0900","isDraft":false,"isPrerelease":false},
              {"tagName":"v2026.10.19.0900","isDraft":false,"isPrerelease":false},
              {"tagName":"v2026.10.18.0900","isDraft":false,"isPrerelease":false},
              {"tagName":"v2026.10.17.0900","isDraft":false,"isPrerelease":true},
              {"tagName":"v2026.10.16.0900","isDraft":false,"isPrerelease":false},
              {"tagName":"v2026.10.15.0900","isDraft":false,"isPrerelease":true},
              {"tagName":"v2026.10.14.0900","isDraft":false,"isPrerelease":false},
              {"tagName":"v2026.10.13.0900","isDraft":false,"isPrerelease":false},
              {"tagName":"v2026.10.12.0900","isDraft":false,"isPrerelease":false},
              {"tagName":"v2026.10.11.0900","isDraft":false,"isPrerelease":false},
              {"tagName":"v2026.10.10.0900","isDraft":false,"isPrerelease":false},
              {"tagName":"v2026.10.09.0900","isDraft":true,"isPrerelease":false},
              {"tagName":"nightly","isDraft":false,"isPrerelease":false}
            ]
            """;
        IReadOnlyList<string> doomed = GitHubReleasePublisher.ReleasesToPrune(json);
        Assert.Equal(["v2026.10.10.0900"], doomed);
    }

    [Fact]
    public void RetainCount01_CountsTheNewestFiveReleasesThatStillCarryTheInstaller()
    {
        string json = """
            [
              {"tag_name":"v2026.12.10.0900","draft":false,"prerelease":false,"assets":[{"name":"FreeVideoStudio.exe"}]},
              {"tag_name":"v2026.12.09.0900","draft":false,"prerelease":false,"assets":[{"name":"update.json"}]},
              {"tag_name":"localai-v1","draft":false,"prerelease":true,"assets":[{"name":"FreeVideoStudio.exe"}]},
              {"tag_name":"v2026.12.11.0900","draft":true,"prerelease":false,"assets":[{"name":"FreeVideoStudio.exe"}]}
            ]
            """;
        (int installable, IReadOnlyList<string> missing) = GitHubReleasePublisher.InstallableReleases(json, "FreeVideoStudio.exe");
        Assert.Equal(1, installable);
        Assert.Equal(["v2026.12.09.0900"], missing);
    }

    [Fact]
    public void PruneAfterLatest01_OldFilesGoOnlyWhenGitHubAnswersTheNewReleaseAsLatest()
    {
        string folder = Path.Combine(Path.GetTempPath(), "fvs-latest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string file = Path.Combine(folder, "FreeVideoStudio.exe");
            File.WriteAllText(file, "installer");
            string digest = "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
            string Latest(string tag, string sha) => $$"""{"tag_name":"{{tag}}","assets":[{"name":"FreeVideoStudio.exe","digest":"{{sha}}"}]}""";
            Assert.True(GitHubReleasePublisher.IsConfirmedLatest(Latest("v2", digest), "v2", [file]));
            Assert.False(GitHubReleasePublisher.IsConfirmedLatest(Latest("v1", digest), "v2", [file]));
            Assert.False(GitHubReleasePublisher.IsConfirmedLatest(Latest("v2", "sha256:00"), "v2", [file]));
            Assert.False(GitHubReleasePublisher.IsConfirmedLatest("not json", "v2", [file]));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void UpgradeSmoke01_FindsTheRunStartedByThisRelease()
    {
        var requested = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
        string runs = """
            [
              {"databaseId":101,"createdAt":"2026-12-12T09:59:00Z"},
              {"databaseId":102,"createdAt":"2026-12-12T10:00:20Z"}
            ]
            """;
        Assert.Equal("102", GitHubReleasePublisher.DispatchedRunId(runs, requested));
        Assert.Null(GitHubReleasePublisher.DispatchedRunId("""[{"databaseId":101,"createdAt":"2026-12-12T09:59:00Z"}]""", requested));
        Assert.Null(GitHubReleasePublisher.DispatchedRunId("oops", requested));
    }

    [Fact]
    public void SignPathRejected01_NoPageClaimsSignPathSigning()
    {
        string root = AudioTempoFilterBuilderTests.FindRepoRoot();
        foreach (string file in new[] { "README.md", "CODE_SIGNING_POLICY.md", Path.Combine("build", "FvsBuild", "GitHubReleasePublisher.cs") })
            Assert.DoesNotContain("Free code signing provided by", File.ReadAllText(Path.Combine(root, file)), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("signpath", File.ReadAllText(Path.Combine(root, "README.md")), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("REJECTED", File.ReadAllText(Path.Combine(root, "CODE_SIGNING_POLICY.md")), StringComparison.Ordinal);
    }

    [Fact]
    public void RelAvGate01_TheReleaseRunsTheFullAvGate()
    {
        string repo = AudioTempoFilterBuilderTests.FindRepoRoot();
        Assert.Contains("tests/run-av-tests.ps1", ReleaseGate.AvGateCheck.Args);
        Assert.Equal("full", ReleaseGate.AvGateCheck.Args[^1]);
        Assert.True(File.Exists(Path.Combine(repo, "tests", "run-av-tests.ps1")));
    }

    [Fact]
    public void NoBeta01_ReleaseNotesAndTitleNeverMentionABeta()
    {
        var plan = new ReleasePlan("2026.12.12.1000", "v2026.12.12.1000", "main", "abc", "- **A:** b.");
        Assert.Equal("Free Video Studio v2026.12.12.1000", GitHubReleasePublisher.ReleaseTitle(plan));
        Assert.Equal("docs: release notes for v2026.12.12.1000", ReleaseGate.NotesCommitSubject(plan.Tag));
        string repo = AudioTempoFilterBuilderTests.FindRepoRoot();
        foreach (string file in new[] { "Program.cs", "ReleaseGate.cs", "GitHubReleasePublisher.cs" })
            Assert.DoesNotContain("beta", File.ReadAllText(Path.Combine(repo, "build", "FvsBuild", file)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NewVersion_IsTheUtcMinute_InFourParts()
    {
        Assert.Equal("2026.10.07.0905", ReleaseGate.NewVersion(new DateTime(2026, 10, 7, 9, 5, 59, DateTimeKind.Utc)));
        Assert.True(Version.TryParse(ReleaseGate.NewVersion(DateTime.UtcNow), out _));
    }

    [Fact]
    public void DevVersion01_RanksBelowEveryRelease_AndFitsTheWindowsVersionLimits()
    {
        DateTime latest = new(2099, 12, 31, 23, 59, 0, DateTimeKind.Utc);
        Assert.Equal("0.2610.723.5", ReleaseGate.NewDevVersion(new DateTime(2026, 10, 7, 23, 5, 0, DateTimeKind.Utc)));
        Version dev = Version.Parse(ReleaseGate.NewDevVersion(latest));
        Assert.True(dev < Version.Parse(ReleaseGate.NewVersion(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc))));
        Assert.True(dev.Minor <= ushort.MaxValue && dev.Build <= ushort.MaxValue && dev.Revision <= ushort.MaxValue);
    }

    [Fact]
    public void SignTsa01_SigningFallsBackAcrossSeveralTimestampServers()
    {
        Assert.True(CodeSigning.TimestampServers.Length >= 3);
        Assert.All(CodeSigning.TimestampServers, s => Assert.StartsWith("http", s, StringComparison.Ordinal));
    }

    [Fact]
    public void AssetHash01_DecompressionStopsAtThePromisedSize_AndLeavesNothingBehind()
    {
        Directory.CreateDirectory(_root);
        string source = Path.Combine(_root, "asset.br");
        using (var output = File.Create(source)) BrotliFile.Compress(new byte[4 * 1024 * 1024], output);
        string target = Path.Combine(_root, "out.bin");

        Assert.Throws<InvalidDataException>(() => BrotliFile.DecompressFile(source, target, maxBytes: 1024 * 1024));
        Assert.False(File.Exists(target));

        BrotliFile.DecompressFile(source, target, maxBytes: 4 * 1024 * 1024);
        Assert.Equal(4 * 1024 * 1024, new FileInfo(target).Length);
    }

    [Fact]
    public void AssetHash01_TheAssetHashIsOptional_ForListsWrittenBeforeIt()
    {
        var file = new SmartFile();
        Assert.Equal(string.Empty, file.AssetSha256);
        Assert.Equal(string.Empty, new SmartPatch().AssetSha256);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
