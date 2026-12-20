using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class AotSafetyRuleTests
{
    private static XDocument LoadAppProject()
        => XDocument.Load(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "FreeVideoStudio.App.csproj"));

    [Fact]
    public void TrimAndAotAnalysersStayOn()
    {
        var doc = LoadAppProject();
        foreach (string name in new[] { "SuppressTrimAnalysisWarnings", "SuppressAotAnalysisWarnings" })
        {
            var values = doc.Descendants(name).Select(e => e.Value.Trim()).ToList();
            Assert.NotEmpty(values);
            Assert.All(values, v => Assert.Equal("false", v, ignoreCase: true));
        }
    }

    [Fact]
    public void NoTrimOrAotCodeIsNonFatal()
    {
        var doc = LoadAppProject();
        var codes = doc.Descendants("WarningsNotAsErrors")
            .SelectMany(e => e.Value.Split(';'))
            .Select(c => c.Trim())
            .Where(c => c.StartsWith("IL", System.StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Empty(codes);
    }

    [Fact]
    public void NoTrimOrAotCodeIsMuted()
    {
        var doc = LoadAppProject();
        var muted = doc.Descendants("NoWarn")
            .SelectMany(e => e.Value.Split(';'))
            .Select(c => c.Trim())
            .Where(c => c.StartsWith("IL", System.StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Empty(muted);
    }

    [Fact]
    public void ThirdPartyFindingsAreNeverCollapsed()
    {
        var doc = LoadAppProject();
        Assert.DoesNotContain(doc.Descendants("TrimmerSingleWarn"), e => e.Value.Trim().Equals("true", System.StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("NAudio")]
    [InlineData("NAudio.Wasapi")]
    [InlineData("Vortice.Direct3D11")]
    [InlineData("Vortice.DXGI")]
    public void AotHostilePackagesStayOut(string package)
    {
        foreach (string project in new[] { "FreeVideoStudio.App", "FreeVideoStudio.Core" })
        {
            var doc = XDocument.Load(Path.Combine(RepoRoot.Path, "src", project, project + ".csproj"));
            Assert.DoesNotContain(doc.Descendants("PackageReference"), e => (string?)e.Attribute("Include") == package);
        }
    }

    [Fact]
    public void NAudioWinMmStaysAtTheNativeAotFixedRelease()
    {
        var minimum = new System.Version(3, 1, 0);
        var versions = new System.Collections.Generic.List<string>();
        foreach (string project in new[] { "FreeVideoStudio.App", "FreeVideoStudio.Core" })
        {
            var doc = XDocument.Load(Path.Combine(RepoRoot.Path, "src", project, project + ".csproj"));
            foreach (string package in new[] { "NAudio.Core", "NAudio.WinMM" })
            {
                var reference = doc.Descendants("PackageReference").SingleOrDefault(e => (string?)e.Attribute("Include") == package);
                Assert.True(reference != null, $"{project} must reference {package} directly.");
                string version = (string?)reference!.Attribute("Version") ?? "";
                Assert.True(System.Version.TryParse(version, out var parsed) && parsed >= minimum,
                    $"{project} references {package} {version}; NativeAOT microphone capture needs >= {minimum}.");
                versions.Add(version);
            }
        }
        Assert.Single(versions.Distinct());
    }

    private static readonly string[] SkippedFolders = ["bin", "obj", ".git", ".claude", ".dev-run", "logs", "compiled", "RepoBuild"];

    private static System.Collections.Generic.IEnumerable<string> FirstPartyProjects()
        => Directory.EnumerateFiles(RepoRoot.Path, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(RepoRoot.Path, path)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(part => SkippedFolders.Contains(part, System.StringComparer.OrdinalIgnoreCase)));

    [Fact]
    public void EveryFirstPartyProjectTargetsStableDotNet11WithTheDefaultLanguage()
    {
        var projects = FirstPartyProjects().ToList();
        Assert.True(projects.Count >= 13, $"Expected the 13 first-party projects, found {projects.Count}.");
        foreach (string project in projects)
        {
            var doc = XDocument.Load(project);
            var frameworks = doc.Descendants("TargetFramework").Concat(doc.Descendants("TargetFrameworks"))
                .SelectMany(e => e.Value.Split(';')).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
            Assert.True(frameworks.Count > 0, $"{project} names no target framework.");
            Assert.All(frameworks, tfm => Assert.Matches(@"^net11\.0(-windows)?$", tfm));
            Assert.Empty(doc.Descendants("LangVersion"));
            Assert.DoesNotContain(doc.Descendants("EnablePreviewFeatures"), e => e.Value.Trim().Equals("true", System.StringComparison.OrdinalIgnoreCase));
        }
        Assert.False(File.Exists(Path.Combine(RepoRoot.Path, "global.json")), "A global.json would pin builds to a different SDK than the one Bootstrap.ps1 selects.");
    }

    [Fact]
    public void ShippedAppKeepsTheFullNativeAotReleaseConfiguration()
    {
        var properties = LoadAppProject().Descendants("PropertyGroup").Elements()
            .GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => g.Last().Value.Trim());
        Assert.Equal("win-x64", properties["RuntimeIdentifier"]);
        Assert.Equal("true", properties["SelfContained"], ignoreCase: true);
        Assert.Equal("true", properties["PublishAot"], ignoreCase: true);
        Assert.Equal("full", properties["TrimMode"], ignoreCase: true);
        Assert.Equal("false", properties["IlcTrimMetadata"], ignoreCase: true);
        Assert.Equal("false", properties["InvariantGlobalization"], ignoreCase: true);
        Assert.Contains(LoadAppProject().Descendants("LinkerArg"), e => (string?)e.Attribute("Include") == "/DEPENDENTLOADFLAG:0x800");
        var core = XDocument.Load(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.Core", "FreeVideoStudio.Core.csproj"));
        Assert.Contains(core.Descendants("IsAotCompatible"), e => e.Value.Trim().Equals("true", System.StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ReleaseAndCiNativeAotPublishesFailOnAnyWarning()
    {
        string staging = File.ReadAllText(Path.Combine(RepoRoot.Path, "build", "FvsBuild", "Staging.cs"));
        Assert.Contains("\"-p:TreatWarningsAsErrors=true\"", staging);
        Assert.Contains("\"-p:PublishAot=true\"", staging);
        string ci = File.ReadAllText(Path.Combine(RepoRoot.Path, ".github", "workflows", "ci.yml"));
        var publish = Regex.Match(ci, @"dotnet publish src/FreeVideoStudio\.App/FreeVideoStudio\.App\.csproj(?<args>(?:\s+-\S+(?:\s+[^\s-]\S*)?)+)");
        Assert.True(publish.Success, "ci.yml no longer publishes the app with NativeAOT.");
        string args = publish.Groups["args"].Value;
        foreach (string required in new[] { "-r win-x64", "-p:PublishAot=true", "-p:SelfContained=true", "-p:TreatWarningsAsErrors=true" })
        {
            Assert.Contains(required, Regex.Replace(args, @"\s+", " "));
        }
        var versions = Regex.Matches(ci, @"dotnet-version:\s*'([^']+)'").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(versions);
        Assert.All(versions, v => Assert.Equal("11.0.x", v));
    }

    [Fact]
    public void NoProjectTurnsOffNuGetVulnerabilityAuditing()
    {
        foreach (string project in FirstPartyProjects())
        {
            var doc = XDocument.Load(project);
            Assert.DoesNotContain(doc.Descendants("NuGetAudit"), e => e.Value.Trim().Equals("false", System.StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void CiBuildsEveryProjectAndLaunchesTheNativeProgram()
    {
        string ci = File.ReadAllText(Path.Combine(RepoRoot.Path, ".github", "workflows", "ci.yml"));
        Assert.Contains("name: Build the projects outside the solution", ci);
        Assert.Contains("git ls-files '*.csproj'", ci);
        Assert.Contains("dotnet sln FreeVideoStudio.sln list", ci);
        int publish = ci.IndexOf("dotnet publish src/FreeVideoStudio.App/FreeVideoStudio.App.csproj", System.StringComparison.Ordinal);
        int smoke = ci.IndexOf("tests/MediaPipelineChecks/NativeSmoke.ps1 -Executable", System.StringComparison.Ordinal);
        Assert.True(publish >= 0 && smoke > publish, "CI must launch the NativeAOT program it just published.");
    }

    [Fact]
    public void InstallerRefusesCpusBelowTheDotNet11Baseline()
    {
        string iss = File.ReadAllText(Path.Combine(RepoRoot.Path, "build", "installer", "FreeVideoStudio.iss"));
        Assert.Contains("ArchitecturesAllowed=x64compatible", iss);
        Assert.Contains("MinVersion=10.0", iss);
        Assert.Matches(@"PF_SSE4_2_INSTRUCTIONS_AVAILABLE\s*=\s*38;", iss);
        Assert.Matches(@"FirstBuildReportingSse42\s*=\s*19041;", iss);
        Assert.Contains("external 'IsProcessorFeaturePresent@kernel32.dll stdcall'", iss);
        var check = Regex.Match(iss, @"function CpuLacksX64V2Baseline: Boolean;(?<body>.*?)\nend;", RegexOptions.Singleline);
        Assert.True(check.Success, "The installer no longer checks the CPU.");
        Assert.Matches(@"Version\.Build\s*>=\s*FirstBuildReportingSse42", check.Groups["body"].Value);
        Assert.Matches(@"IsProcessorFeaturePresent\(PF_SSE4_2_INSTRUCTIONS_AVAILABLE\)\s*=\s*0", check.Groups["body"].Value);
        var setup = Regex.Match(iss, @"function InitializeSetup: Boolean;(?<body>.*?)\nend;", RegexOptions.Singleline);
        Assert.True(setup.Success, "InitializeSetup is missing, so nothing stops an unsupported PC.");
        string body = setup.Groups["body"].Value;
        Assert.Contains("if CpuLacksX64V2Baseline then", body);
        Assert.Contains("SuppressibleMsgBox(", body);
        Assert.True(body.IndexOf("Result := False", System.StringComparison.Ordinal) > body.IndexOf("if CpuLacksX64V2Baseline then", System.StringComparison.Ordinal));
    }

    [Fact]
    public void UnusedAvaloniaControlPackagesStayOutOfRelease()
    {
        string text = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.App", "FreeVideoStudio.App.csproj"));
        Assert.DoesNotMatch(new Regex(@"<(PackageReference|TrimmerRootAssembly)\s+Include=""Avalonia\.Controls\.DataGrid"""), text);

        var diagnostics = LoadAppProject().Descendants("PackageReference")
            .Where(e => (string?)e.Attribute("Include") == "Avalonia.Diagnostics")
            .ToList();
        Assert.All(diagnostics, e => Assert.Contains("Debug", (string?)e.Attribute("Condition") ?? string.Empty));
    }
}
