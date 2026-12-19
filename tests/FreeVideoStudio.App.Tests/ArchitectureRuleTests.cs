using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FvsVerify;
using Xunit;

namespace FreeVideoStudio.App.Tests;

public sealed class ArchitectureRuleTests
{
    [Fact]
    public void ProductionNamespacesUseTheProductRoot()
    {
        foreach (string file in Directory.EnumerateFiles(Path.Combine(RepoRoot.Path, "src"), "*.cs", SearchOption.AllDirectories)
                     .Where(file => !file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                                 && !file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)))
        {
            foreach (Match declaration in Regex.Matches(File.ReadAllText(file), @"(?m)^namespace\s+([\w.]+)"))
                Assert.StartsWith("FreeVideoStudio.", declaration.Groups[1].Value);
        }
    }

    [Fact]
    public void NoControlCarriesBothCommandAndClick()
    {
        var offenders = new List<string>();

        foreach (string file in RepoRoot.SourceFiles(".axaml"))
        {
            string text = File.ReadAllText(file);

            foreach (Match element in Regex.Matches(text, @"<[A-Za-z][^<>]*?/?>", RegexOptions.Singleline))
            {
                string e = element.Value;
                bool hasCommand = Regex.IsMatch(e, @"\sCommand\s*=");
                bool hasClick = Regex.IsMatch(e, @"\sClick\s*=");

                if (hasCommand && hasClick)
                {
                    int line = text.Take(element.Index).Count(c => c == '\n') + 1;
                    offenders.Add($"{RepoRoot.Relative(file)}:{line}  {Condense(e)}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "DOUBLEFIRE_01 — these controls carry BOTH Command and Click. Avalonia raises both on one "
          + "press, so a toggle silently undoes itself and the control 'does nothing'. Keep exactly one:"
          + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void NoRawHexColoursInSharedStyling()
    {
        var offenders = new List<string>();

        foreach (string file in RepoRoot.SourceFiles(".axaml"))
        {
            if (Path.GetFileName(file).Equals("AvaloniaApp.axaml", StringComparison.OrdinalIgnoreCase))
                continue;

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];

                Match m = Regex.Match(line, @"=""\s*(#[0-9A-Fa-f]{6,8})\s*""");
                if (!m.Success) continue;

                if (line.Contains("AppOnAccentTextBrush", StringComparison.OrdinalIgnoreCase)) continue;
                if (line.Contains("ARCHTEST_ALLOW_HEX", StringComparison.Ordinal)) continue;

                offenders.Add($"{RepoRoot.Relative(file)}:{i + 1}  {m.Groups[1].Value}  {Condense(line)}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Invariant #5 (Zero Raw Hex Styling) — resolve these through a named DynamicResource token "
          + "in AvaloniaApp.axaml. If a literal is genuinely correct, annotate the line with "
          + "ARCHTEST_ALLOW_HEX and say why:"
          + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void ZoompanFilterIsNeverEmitted()
    {
        var offenders = new List<string>();

        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (!line.Contains("zoompan", StringComparison.OrdinalIgnoreCase)) continue;

                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("//") || trimmed.StartsWith("///") || trimmed.StartsWith("*")) continue;

                offenders.Add($"{RepoRoot.Relative(file)}:{i + 1}  {Condense(line)}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Invariant #4 — the FFmpeg zoompan filter is banned suite-wide (fatal native heap leaks). "
          + "Use frame-evaluated padding, dynamic scaling, cropping and cas=0.5 instead:"
          + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void UnexplainedEmptyCatchBlocksDoNotIncrease()
    {
        const int Baseline = 33;

        var offenders = new List<string>();

        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            string raw = File.ReadAllText(file);
            string code = BlankCommentsAndStrings(raw);

            foreach (Match m in Regex.Matches(
                         code,
                         @"catch\s*(\([^)]*\))?\s*(when\s*\([^)]*\)\s*)?\{(?<body>[^{}]*)\}",
                         RegexOptions.Singleline))
            {
                if (!string.IsNullOrWhiteSpace(m.Groups["body"].Value)) continue;

                string original = raw.Substring(m.Index, m.Length);
                if (original.Contains("//", StringComparison.Ordinal)
                 || original.Contains("/*", StringComparison.Ordinal)) continue;

                int line = code.Take(m.Index).Count(c => c == '\n') + 1;
                offenders.Add($"{RepoRoot.Relative(file)}:{line}");
            }
        }

        Assert.True(offenders.Count <= Baseline,
            $"FAULTTIER_01 — unexplained empty catch blocks went UP: {offenders.Count} found, baseline "
          + $"{Baseline}. Report the failure through IFaultSink (Recoverable / Degraded / Fatal), or "
          + "explain in the owning spec why there is nothing to do (code comments are banned, NOCOMMENTS_02). If you reduced the "
          + "count, lower the baseline in this test in the same change:"
          + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryCatchBlockReportsSomewhere()
    {
        string[] reportingPath =
        {
            "src/FreeVideoStudio.App/RuntimeLog.cs",
            "src/FreeVideoStudio.Core/Infrastructure/CoreLogger.cs",
            "src/FreeVideoStudio.App/Services/UserFacingFaultSink.cs",
            "src/FreeVideoStudio.Core/Abstractions/IFaultSink.cs",
            "src/FreeVideoStudio.Core/Abstractions/Faults.cs",
            "src/FreeVideoStudio.App/Controls/FloatingNotice.cs",
            "src/FreeVideoStudio.App/NativeDialog.cs",
        };

        const int Baseline = 7;

        var offenders = new List<string>();

        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            string relative = RepoRoot.Relative(file).Replace('\\', '/');
            if (reportingPath.Any(a => relative.EndsWith(a, StringComparison.OrdinalIgnoreCase))) continue;

            string raw = File.ReadAllText(file);
            string code = BlankCommentsAndStrings(raw);

            foreach (Match m in Regex.Matches(code, @"\bcatch\b\s*(\([^()]*\))?\s*(when\s*\([^)]*\)\s*)?\{"))
            {
                int start = m.Index + m.Length;
                int depth = 1, j = start;
                while (j < code.Length && depth > 0)
                {
                    if (code[j] == '{') depth++;
                    else if (code[j] == '}') depth--;
                    j++;
                }
                if (depth != 0) continue;

                string body = code[start..(j - 1)];

                string clause = m.Groups[1].Success ? m.Groups[1].Value : string.Empty;
                if (clause.Contains("OperationCanceledException", StringComparison.Ordinal)
                 || clause.Contains("TaskCanceledException", StringComparison.Ordinal)) continue;

                bool reports =
                    body.Contains(".Swallowed(", StringComparison.Ordinal)
                 || body.Contains("Faults.", StringComparison.Ordinal)
                 || body.Contains(".Report(", StringComparison.Ordinal)
                 || Regex.IsMatch(body, @"\b[A-Za-z_]\w*\s*\.\s*(Recoverable|Degraded|Fatal)\s*\(")
                 || Regex.IsMatch(body, @"\b(RuntimeLog|CoreLogger)\s*\.")
                 || Regex.IsMatch(body, @"\bthrow\b")
                 || Regex.IsMatch(body, @"FloatingNotice|Notify|NotifyError|Alert");

                if (reports) continue;

                int line = code.Take(m.Index).Count(c => c == '\n') + 1;
                offenders.Add($"{relative}:{line}");
            }
        }

        Assert.True(offenders.Count <= Baseline,
            $"FAULTTIER_02 — catch blocks that report NOTHING went UP: {offenders.Count} found, "
          + $"baseline {Baseline}. Invariant #9: no failure is silent. Classify it "
          + "(Faults.Recoverable / Degraded / Fatal), or if the outcome really is unchanged call "
          + "RuntimeLog.Swallowed(ex) / CoreLogger.Swallowed(ex), which routes to the sink at the "
          + "Recoverable tier. If you reduced the count, lower the baseline in the same change:"
          + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void BlockingWaitsOnAsyncCodeDoNotIncrease()
    {
        const int Baseline = 5;

        var sites = new List<string>();

        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("//") || trimmed.StartsWith("///") || trimmed.StartsWith("*")) continue;

                if (Regex.IsMatch(line, @"\.GetAwaiter\(\)\s*\.GetResult\(\)")
                 || Regex.IsMatch(line, @"\.Wait\(\s*\)")
                 || Regex.IsMatch(line, @"(?<!\w)(?:Task|task|_task|\))\.Result(?!\w)"))
                {
                    sites.Add($"{RepoRoot.Relative(file)}:{i + 1}  {Condense(line)}");
                }
            }
        }

        Assert.True(sites.Count <= Baseline,
            $"ASYNCUI_01 — blocking waits on async code went UP: {sites.Count} found, baseline {Baseline}. "
          + "Await it, or move the work off the UI thread. If you genuinely reduced the count, lower "
          + "the baseline in this test in the same change:"
          + Environment.NewLine + string.Join(Environment.NewLine, sites));
    }

    [Fact]
    public void AsyncVoidMethodsDoNotIncrease()
    {
        const int Baseline = 20;

        var sites = new List<string>();

        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!Regex.IsMatch(lines[i], @"\basync\s+void\b")) continue;

                string trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//") || trimmed.StartsWith("///")) continue;

                sites.Add($"{RepoRoot.Relative(file)}:{i + 1}  {Condense(lines[i])}");
            }
        }

        Assert.True(sites.Count <= Baseline,
            $"ASYNCUI_02 — `async void` count went UP: {sites.Count} found, baseline {Baseline}. Return "
          + "Task unless this is an event handler bound directly to an Avalonia event; if it is a "
          + "handler, its whole body must sit inside one try/catch that reports through IFaultSink:"
          + Environment.NewLine + string.Join(Environment.NewLine, sites));
    }

    [Fact]
    public void BackgroundTasksAreNeverDiscardedUnobserved()
    {
        var sites = new List<string>();
        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            string code = BlankCommentsAndStrings(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(code, @"(?<![\w.])_\s*=\s*(?!await\b)[^;\n]*\bAsync\s*\("))
            {
                if (m.Value.Contains("InvokeAsync", StringComparison.Ordinal)) continue;
                sites.Add($"{RepoRoot.Relative(file)}:{code.Take(m.Index).Count(c => c == '\n') + 1}");
            }
        }
        Assert.True(sites.Count == 0,
            "FORGET_01 — a Task was discarded with '_ ='. Its failure would only surface at garbage collection. "
          + "Use .Forget() (Recoverable) or .Forget(\"what stopped\") (Degraded):"
          + Environment.NewLine + string.Join(Environment.NewLine, sites));
    }

    [Fact]
    public void SettingsSaveResultsAreNeverIgnored()
    {
        var sites = new List<string>();
        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            string[] lines = BlankCommentsAndStrings(File.ReadAllText(file)).Split('\n');
            for (int i = 0; i < lines.Length; i++)
                if (Regex.IsMatch(lines[i], @"^\s*(?:Infrastructure\.)?SettingsManager\s*\.\s*Update\s*\("))
                    sites.Add($"{RepoRoot.Relative(file)}:{i + 1}");
        }
        Assert.True(sites.Count == 0,
            "SETSAVE_01 — a settings save threw away its result, so a failed save looks like a saved one. "
          + "Use UpdateOrReport / UpdateOrReportAsync, or branch on the bool:"
          + Environment.NewLine + string.Join(Environment.NewLine, sites));
    }

    [Fact]
    public void AmbientSettingsAndPathsUsageDoesNotIncrease()
    {
        const int SettingsBaseline = 149;
        const int PathsBaseline = 49;
        int settings = 0, paths = 0;
        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            string rel = RepoRoot.Relative(file).Replace('\\', '/');
            if (rel.StartsWith("src/FreeVideoStudio.App/Infrastructure/", StringComparison.OrdinalIgnoreCase)) continue;
            string code = BlankCommentsAndStrings(File.ReadAllText(file));
            settings += Regex.Matches(code, @"\bSettingsManager\s*\.\s*Instance\b").Count;
            if (rel.StartsWith("src/FreeVideoStudio.App/", StringComparison.OrdinalIgnoreCase))
                paths += Regex.Matches(code, @"\bApplicationPaths\s*\.\s*CreateDefault\s*\(").Count;
        }
        Assert.True(settings <= SettingsBaseline,
            $"DECOUPLE_01 — SettingsManager.Instance reads outside Infrastructure went UP: {settings}, baseline {SettingsBaseline}. Take ISettingsStore instead; lower the baseline when you remove some.");
        Assert.True(paths <= PathsBaseline,
            $"DECOUPLE_01 — ApplicationPaths.CreateDefault() calls in App outside Infrastructure went UP: {paths}, baseline {PathsBaseline}. Pass ApplicationPaths in; lower the baseline when you remove some.");
    }

    [Fact]
    public void ProcessWideEventsAreReleasedFirstWhenAWindowCloses()
    {
        string[] windows = { "GranularSpeedEditorWindow.axaml.cs", "VoiceOverWindow.axaml.cs", "MusicWizardWindow.axaml.cs" };
        var offenders = new List<string>();
        foreach (string file in RepoRoot.SourceFiles(".cs").Where(f => windows.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)))
        {
            string code = BlankCommentsAndStrings(File.ReadAllText(file));
            Match closed = Regex.Match(code, @"protected override void OnClosed\(EventArgs e\)\s*\{\s*(?<first>[^;]*;)");
            if (!closed.Success || !closed.Groups["first"].Value.Contains("GlobalMasterVolumeChanged -=", StringComparison.Ordinal))
                offenders.Add(Path.GetFileName(file) + ": OnClosed does not release GlobalMasterVolumeChanged first");
            if (Regex.IsMatch(code, @"^\s*(?:FreeVideoStudio\.Core\.Media\.)?MpvIpcClient\.GlobalMasterVolumeChanged \+=", RegexOptions.Multiline))
                offenders.Add(Path.GetFileName(file) + ": subscribes in the constructor instead of on Opened");
        }
        Assert.True(offenders.Count == 0, "EVTRELEASE_01 — " + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void AiTrackingRunsHaveOneOwnerForTheirCancellation()
    {
        string file = RepoRoot.SourceFiles(".cs").Single(f => Path.GetFileName(f) == "GranularSpeedEditorWindow.AiZoom.cs");
        string code = BlankCommentsAndStrings(File.ReadAllText(file));
        Assert.Single(Regex.Matches(code, @"new CancellationTokenSource\(\)"));
        Assert.Equal(Regex.Matches(code, @"BeginAiTrackingRun\(\);").Count, Regex.Matches(code, @"EndAiTrackingRun\(aiRun\);").Count);
        Assert.DoesNotMatch(@"if \(_aiTrackingCts != null\) return;", code);
    }

    [Fact]
    public void ServiceLocatorUsageDoesNotIncrease()
    {
        const int Baseline = 3;

        var sites = new List<string>();

        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            if (Path.GetFileName(file).Equals("AppServices.cs", StringComparison.OrdinalIgnoreCase)) continue;

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("AppServices.Current", StringComparison.Ordinal)) continue;

                string trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//") || trimmed.StartsWith("///")) continue;

                sites.Add($"{RepoRoot.Relative(file)}:{i + 1}");
            }
        }

        Assert.True(sites.Count <= Baseline,
            $"COMPOSITION_02 — AppServices.Current usage went UP: {sites.Count} found, baseline {Baseline}. "
          + "New code takes its dependencies as constructor parameters. This shim is scheduled for "
          + "deletion at the end of the view-model extraction phase; raise the baseline ONLY when "
          + "wiring an existing legacy window, and lower it whenever one is migrated:"
          + Environment.NewLine + string.Join(Environment.NewLine, sites));
    }

    private static int CountComments(string text) =>
        Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(text).GetRoot().DescendantTrivia(descendIntoTrivia: true)
            .Count(t => Microsoft.CodeAnalysis.CSharp.CSharpExtensions.Kind(t)
                is Microsoft.CodeAnalysis.CSharp.SyntaxKind.SingleLineCommentTrivia
                or Microsoft.CodeAnalysis.CSharp.SyntaxKind.MultiLineCommentTrivia
                or Microsoft.CodeAnalysis.CSharp.SyntaxKind.SingleLineDocumentationCommentTrivia
                or Microsoft.CodeAnalysis.CSharp.SyntaxKind.MultiLineDocumentationCommentTrivia);

    [Fact]
    public void NoCSharpFileContainsAComment()
    {
        char sep = Path.DirectorySeparatorChar;
        var offenders = new[] { "src", "tests", "build", "developer_tools" }
            .Select(d => Path.Combine(RepoRoot.Path, d))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{sep}bin{sep}", StringComparison.OrdinalIgnoreCase)
                        && !f.Contains($"{sep}obj{sep}", StringComparison.OrdinalIgnoreCase))
            .Select(f => (File: RepoRoot.Relative(f), Count: CountComments(File.ReadAllText(f))))
            .Where(x => x.Count > 0)
            .Select(x => $"{x.File}: {x.Count} comment(s)")
            .ToList();

        Assert.True(offenders.Count == 0,
            "NOCOMMENTS_02: .cs files carry no comments (README GOV-START). Move the text into the owning spec "
          + "or run developer_tools/Find_and_Remove_Comments.cmd:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryFixSentinelStillResolves()
    {
        IReadOnlyList<Sentinel> sentinels = SentinelList.Load(RepoRoot.Path, out IReadOnlyList<string> malformed);
        IReadOnlyList<SentinelResult> failures = SentinelList.Check(RepoRoot.Path, sentinels);

        Assert.True(sentinels.Count > 0,
            $"Parsed zero sentinels out of {SentinelList.RelativePath} — the format changed and the "
          + "whole mechanism is silently off.");

        Assert.True(malformed.Count == 0 && failures.Count == 0,
            SentinelList.FormatFailures(malformed, failures));
    }

    [Fact]
    public void DevCmdDelegatesTheSentinelCheckRatherThanParsingIt()
    {
        string text = File.ReadAllText(Path.Combine(RepoRoot.Path, "dev.cmd"));
        string steps = File.ReadAllText(Path.Combine(RepoRoot.Path, "build", "app.json"));
        string bootstrap = File.ReadAllText(Path.Combine(RepoRoot.Path, "build", "Bootstrap.ps1"));

        Assert.DoesNotContain("for %%P in (", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CHECK_TAG", text, StringComparison.Ordinal);
        Assert.Contains("FvsVerify", steps, StringComparison.Ordinal);

        Assert.Contains("if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }", bootstrap, StringComparison.Ordinal);
    }

    [Fact]
    public void ImperativeControlLookupsDoNotIncrease()
    {
        const int Baseline = 627;

        int count = 0;
        var perFile = new List<string>();

        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            string code = BlankCommentsAndStrings(File.ReadAllText(file));
            int n = Regex.Matches(code, @"\bFindControl\s*<|\bthis\s*\.\s*Get\s*<").Count;
            if (n == 0) continue;

            count += n;
            perFile.Add($"{n,5}  {RepoRoot.Relative(file)}");
        }

        perFile.Sort((a, b) => string.CompareOrdinal(b, a));

        Assert.True(count <= Baseline,
            $"MVVM_01 — imperative control lookups went UP: {count} found, baseline {Baseline}. New "
          + "state belongs in a view-model with a binding, not in a FindControl against a named "
          + "control. If you reduced the count, lower the baseline in this test:"
          + Environment.NewLine + string.Join(Environment.NewLine, perFile));
    }

    [Fact]
    public void WindowCodeBehindDoesNotGrow()
    {
        var ceilings = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["GranularSpeedEditorWindow.axaml.cs"] = 6587,
            ["CropToolWindow.axaml.cs"]            = 5403,
            ["MusicWizardWindow.axaml.cs"]         = 3756,
            ["VoiceOverWindow.axaml.cs"]           = 3194,
            ["MainWindow.axaml.cs"]                = 3144,
            ["VideoMergerWindow.axaml.cs"]         = 2240,
            ["PhaseOverlayControl.axaml.cs"]       = 2425,
            ["SettingsWindow.axaml.cs"]            = 264,
        };

        const int LimitForNewFiles = 1000;

        var offenders = new List<string>();

        foreach (string file in RepoRoot.SourceFiles(".axaml.cs"))
        {
            string name = Path.GetFileName(file);
            int lines = File.ReadAllLines(file).Length;
            int ceiling = ceilings.TryGetValue(name, out int c) ? c : LimitForNewFiles;

            if (lines > ceiling)
                offenders.Add($"{name}: {lines} lines (ceiling {ceiling})");
        }

        Assert.True(offenders.Count == 0,
            "MVVM_02 — window code-behind grew past its ceiling. Move the new state into a "
          + "view-model and bind to it; if you legitimately shrank a grandfathered file, lower its "
          + "ceiling in this test in the same change:"
          + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    private const string SettingsAssignOp = @"(?:=(?![=>])|\+=|-=|\*=|/=|%=|&=|\|=|\^=|\?\?=|<<=|>>=|\+\+|--)";
    private const string SettingsInstance = @"\bSettingsManager\s*\.\s*Instance";
    private const string SettingsMemberChain = @"(?:\s*\.\s*[A-Za-z_]\w*)+";

    internal static IReadOnlyList<string> FindDirectSettingsWrites(string source)
    {
        string code = BlankCommentsAndStrings(source);
        var hits = new List<string>();
        string LineOf(int index) => "line " + (code.Take(index).Count(c => c == '\n') + 1);

        foreach (Match m in Regex.Matches(code, SettingsInstance + SettingsMemberChain + @"\s*" + SettingsAssignOp))
            hits.Add(LineOf(m.Index));
        foreach (Match m in Regex.Matches(code, @"(?:\+\+|--)\s*(?:[A-Za-z_]\w*\s*\.\s*)*" + SettingsInstance.Substring(2) + SettingsMemberChain))
            hits.Add(LineOf(m.Index));

        foreach (Match alias in Regex.Matches(code,
                     @"\b(?:var|AppSettings|KeyBinds|DefaultValues)\s+(?<alias>[A-Za-z_]\w*)\s*=\s*(?:[A-Za-z_]\w*\s*\.\s*)*"
                   + SettingsInstance.Substring(2) + @"(?:\s*\.\s*[A-Za-z_]\w*)*\s*;"))
        {
            int start = alias.Index + alias.Length, end = start, depth = 0;
            while (end < code.Length)
            {
                if (code[end] == '{') depth++;
                else if (code[end] == '}' && --depth < 0) break;
                end++;
            }
            string scope = code[start..end];
            string name = Regex.Escape(alias.Groups["alias"].Value);
            foreach (Match w in Regex.Matches(scope,
                         @"(?<![\w.])" + name + SettingsMemberChain + @"\s*" + SettingsAssignOp
                       + @"|(?:\+\+|--)\s*(?<![\w.])" + name + SettingsMemberChain))
                hits.Add(LineOf(start + w.Index) + " (via alias '" + alias.Groups["alias"].Value + "')");
        }

        return hits;
    }

    [Fact]
    public void NoExternalDirectAssignmentThroughSettingsManagerInstance()
    {
        string[] mustFlag =
        {
            "SettingsManager.Instance.Volume = 5;",
            "Infrastructure.SettingsManager.Instance.KeyBinds.PlayPause = Key.A;",
            "SettingsManager.Instance.Volume += 5;",
            "SettingsManager.Instance.Volume++;",
            "--SettingsManager.Instance.Volume;",
            "SettingsManager.Instance.GeminiApiKey ??= \"\";",
            "void F() { var kb = SettingsManager.Instance.KeyBinds; kb.PlayPause = Key.A; }",
            "void F() { var s = FreeVideoStudio.App.Infrastructure.SettingsManager.Instance; s.Defaults.DefaultSpeed = 2; }",
        };
        string[] mustPass =
        {
            "if (SettingsManager.Instance.Volume == 5) { }",
            "var v = SettingsManager.Instance.Volume;",
            "bool b = SettingsManager.Instance.ThemeMode != ThemeMode.Dark;",
            "Func<int> f = () => SettingsManager.Instance.Volume;",
            "SettingsManager.Update(s => s.Volume = 5);",
            "// SettingsManager.Instance.Volume = 5;",
            "string t = \"SettingsManager.Instance.Volume = 5\";",
            "void F() { var kb = SettingsManager.Instance.KeyBinds; Use(kb.PlayPause); } void G() { kb.PlayPause = 1; }",
        };
        foreach (string sample in mustFlag) Assert.True(FindDirectSettingsWrites(sample).Count > 0, "Not flagged: " + sample);
        foreach (string sample in mustPass) Assert.True(FindDirectSettingsWrites(sample).Count == 0, "Falsely flagged: " + sample);

        var offenders = new List<string>();
        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            if (file.EndsWith(Path.DirectorySeparatorChar + "SettingsManager.cs", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (string hit in FindDirectSettingsWrites(File.ReadAllText(file)))
                offenders.Add($"{RepoRoot.Relative(file)}: {hit}");
        }

        Assert.True(offenders.Count == 0,
            "SETTX_01 — settings were written directly through SettingsManager.Instance outside SettingsManager. "
          + "Use SettingsManager.Update(s => …) (or SetAutoUpdateChecks) so the change is read fresh, "
          + "persisted atomically under the settings mutex and published only after it is durable:"
          + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    private static string BlankCommentsAndStrings(string text)
    {
        char[] buffer = text.ToCharArray();
        int i = 0, n = text.Length;

        while (i < n)
        {
            if (text[i] == '@' && i + 1 < n && text[i + 1] == '"')
            {
                i += 2;
                while (i < n)
                {
                    if (text[i] == '"')
                    {
                        if (i + 1 < n && text[i + 1] == '"') { buffer[i] = ' '; buffer[i + 1] = ' '; i += 2; continue; }
                        i++; break;
                    }
                    if (text[i] != '\n') buffer[i] = ' ';
                    i++;
                }
                continue;
            }

            if (text[i] == '"')
            {
                i++;
                while (i < n && text[i] != '"')
                {
                    if (text[i] == '\\') { buffer[i] = ' '; i++; if (i < n) { buffer[i] = ' '; i++; } continue; }
                    if (text[i] != '\n') buffer[i] = ' ';
                    i++;
                }
                i++;
                continue;
            }

            if (text[i] == '\'')
            {
                i++;
                while (i < n && text[i] != '\'')
                {
                    if (text[i] == '\\') { buffer[i] = ' '; i++; }
                    if (i < n) { buffer[i] = ' '; i++; }
                }
                i++;
                continue;
            }

            if (i + 1 < n && text[i] == '/' && text[i + 1] == '/')
            {
                while (i < n && text[i] != '\n') { buffer[i] = ' '; i++; }
                continue;
            }

            if (i + 1 < n && text[i] == '/' && text[i + 1] == '*')
            {
                while (i < n && !(i + 1 < n && text[i] == '*' && text[i + 1] == '/'))
                {
                    if (text[i] != '\n') buffer[i] = ' ';
                    i++;
                }
                if (i + 1 < n) { buffer[i] = ' '; buffer[i + 1] = ' '; i += 2; }
                continue;
            }

            i++;
        }

        return new string(buffer);
    }

    private static string Condense(string s)
    {
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length <= 140 ? s : s[..140] + "…";
    }

    [Fact]
    public void UiCodeNeverBlocksOnSessionStateIpc()
    {
        string[] banned =
        [
            "UpdatePropertiesSync(", "SendHandoffSync(", "GetStateSync(", "SaveStateSync(",
            "ClearStateSync(", "LoadSync(", "SaveBoundsSync(",
        ];
        var ipc = new Regex(@"StateTransferStore|NamedPipeState|SessionStateWriter|IpcProtocol|UpdatePropertiesAsync|SendHandoffAsync|GetStateAsync|FlushAsync");
        var blocking = new Regex(@"\.GetAwaiter\(\)\s*\.GetResult\(\)|\.Wait\(|\.Result(?!\w)");
        var hits = new List<string>();

        foreach (string file in RepoRoot.SourceFiles(".cs"))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].TrimStart();
                if (t.StartsWith("//") || t.StartsWith("*")) continue;
                foreach (string b in banned)
                    if (lines[i].Contains(b, StringComparison.Ordinal))
                        hits.Add($"{RepoRoot.Relative(file)}:{i + 1}  {b}");
                if (ipc.IsMatch(lines[i]) && blocking.IsMatch(lines[i]))
                    hits.Add($"{RepoRoot.Relative(file)}:{i + 1}  blocking wait on IPC");
            }
        }

        string client = File.ReadAllText(System.IO.Path.Combine(RepoRoot.Path, "src", "FreeVideoStudio.Core", "Ipc", "NamedPipeStateClient.cs"));
        if (client.Contains("ReadFrame(", StringComparison.Ordinal) || client.Contains(".Connect(", StringComparison.Ordinal))
            hits.Add("NamedPipeStateClient.cs uses a synchronous Connect/ReadFrame (IPCDEADLINE_01)");

        Assert.True(hits.Count == 0, "UIIPC_01 — synchronous / blocking session-state IPC is back:" + Environment.NewLine + string.Join(Environment.NewLine, hits));
    }

    [Fact]
    public void ChangelogEnforcesTopStagingAndFiveReleaseLimit()
    {
        string changelogPath = System.IO.Path.Combine(RepoRoot.Path, "docs", "CHANGELOG.md");
        Assert.True(File.Exists(changelogPath), "docs/CHANGELOG.md must exist (CHANGELOG_01).");
        var changelog = FreeVideoStudio.Core.Infrastructure.ReleaseChangelog.Parse(File.ReadAllText(changelogPath));

        Assert.True(changelog.Sections.Count > 0 && changelog.Sections[0].Title == FreeVideoStudio.Core.Infrastructure.ReleaseChangelog.UpcomingTitle,
            "docs/CHANGELOG.md must open with the '## Upcoming' staging section (RELNOTES_01) - never a guessed version.");
        IReadOnlyList<string> problems = FreeVideoStudio.Core.Infrastructure.ReleaseChangelog.LintUserNotes(changelog.Sections[0].Bullets);
        if (changelog.Sections[0].Bullets.Count > 0)
            Assert.True(problems.Count == 0, "docs/CHANGELOG.md '## Upcoming' fails the release lint (RELNOTES_02):"
                + Environment.NewLine + string.Join(Environment.NewLine, problems));

        Assert.True(changelog.Releases.Count <= FreeVideoStudio.Core.Infrastructure.ReleaseChangelog.PublicReleasesKept,
            $"docs/CHANGELOG.md must retain at most 5 releases (found {changelog.Releases.Count}).");
        foreach (var release in changelog.Releases)
            Assert.True(release.Bullets.Count > 0, $"{release.Heading} must describe its changes in at least one bullet.");

        string technicalPath = System.IO.Path.Combine(RepoRoot.Path, "docs", "changes.md");
        Assert.True(File.Exists(technicalPath), "docs/changes.md (the technical change log) must exist (RELNOTES_01).");
        Assert.NotNull(FreeVideoStudio.Core.Infrastructure.ReleaseChangelog.Parse(File.ReadAllText(technicalPath))
            .Find(FreeVideoStudio.Core.Infrastructure.ReleaseChangelog.UnreleasedTitle));
    }
}
