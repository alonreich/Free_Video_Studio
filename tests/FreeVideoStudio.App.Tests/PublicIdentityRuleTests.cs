using System.IO;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class PublicIdentityRuleTests
{
    private const string Owner = "alonreich";
    private const string ContactEmail = "Alon.Reich@GMail.com";

    [Fact]
    public void UpdateUrlsKeepTheRealGitHubOwner()
    {
        string code = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "Services", "UpdateService.cs"));
        Assert.Contains($"https://api.github.com/repos/{Owner}/Free_Video_Studio/releases/latest", code);
        Assert.Contains($"https://github.com/{Owner}/Free_Video_Studio/releases", code);
    }

    [Fact]
    public void LeakCheckAllowsTheOwnerNameAndTheContactEmail()
    {
        string allow = File.ReadAllText(Path.Combine(RepoRoot.Path, "build", "sanitize-allowlist.txt"));
        Assert.Contains("category=Your GitHub / git user name", allow);
        Assert.Contains($"value={ContactEmail}", allow);
    }

    [Fact]
    public void ReadmeShowsTheContactEmail()
    {
        string readme = File.ReadAllText(Path.Combine(RepoRoot.Path, "README.md"));
        Assert.Contains($"mailto:{ContactEmail}", readme);
    }
}
