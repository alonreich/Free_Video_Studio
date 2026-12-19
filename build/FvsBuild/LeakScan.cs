using System.Text.Json;
using System.Text.RegularExpressions;

namespace FvsBuild;

internal static class LeakScan
{
    internal const string Allowlist = "build/sanitize-allowlist.txt";

    private static readonly string[] SensitiveNames = ["*.pfx", "*.p12", "*.snk", "*.key.pem", "*.password.txt", "*.kdbx", "*.jks", "*.keystore", "*.dmp", "*.mdmp", ".env", "*.env", "id_rsa*", "id_ed25519*", "credentials*.json", "*.ppk"];

    internal static string? FindScanner(string root)
    {
        string[] candidates =
        [
            Environment.GetEnvironmentVariable("SANITIZE_EXE") ?? string.Empty,
            Path.Combine(root, "Compiled", "ai-sanitize.exe"),
            Path.GetFullPath(Path.Combine(root, "..", "Sanitization", "Compiled", "ai-sanitize.exe")),
        ];
        return candidates.FirstOrDefault(c => c.Length > 0 && File.Exists(c));
    }

    internal static void Check(List<string> problems, BuildLog log)
    {
        string root = Directory.GetCurrentDirectory();
        log.Info("[RELEASE] Scanning files, hidden folders and git history for sensitive data (SANITIZE_01)...");
        string? exe = FindScanner(root);
        if (exe is null)
        {
            problems.Add(@"The shared leak scanner ai-sanitize.exe was not found (SANITIZE_EXE or ..\Sanitization\Compiled), so it cannot be proven that nothing sensitive is published (SANITIZE_01). Build Sanitization once with its dev_build.cmd.");
            return;
        }
        Cli.TryCapture(exe, ["scan", root, "--low", "--json"], out List<string> lines);
        string json = string.Join("\n", lines);
        if (json.Length == 0)
        {
            problems.Add("The leak scanner failed to run (ai-sanitize.exe scan). Nothing could be checked (SANITIZE_01).");
            return;
        }
        List<Dictionary<string, string>> allow = LoadAllowlist(Path.Combine(root, Allowlist));
        int leaks = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            foreach (JsonElement project in doc.RootElement.GetProperty("projects").EnumerateArray())
            {
                if (!project.TryGetProperty("findings", out JsonElement findings)) continue;
                foreach (JsonElement f in findings.EnumerateArray())
                {
                    var finding = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["severity"] = Text(f, "severity"), ["category"] = Text(f, "category"), ["value"] = Text(f, "value"),
                        ["path"] = Text(f, "path"), ["state"] = Text(f, "state"),
                    };
                    if (finding["path"].Length > 0) seen.Add(finding["path"].Replace('\\', '/'));
                    if (finding["severity"].Equals("low", StringComparison.OrdinalIgnoreCase)) continue;
                    if (finding["state"] == "gitignored-never-committed") continue;
                    if (Allowed(finding, allow)) continue;
                    leaks++;
                    log.Error($"  LEAK {finding["category"]} | {(finding["path"].Length > 0 ? finding["path"] : Text(f, "where"))} | {finding["state"]}");
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            problems.Add("The leak scanner's report could not be read (SANITIZE_01): " + ex.Message);
            return;
        }
        if (Cli.TryCapture("git", ["ls-files"], out List<string> tracked))
            foreach (string rel in tracked)
                if (IsSensitive(Path.GetFileName(rel)) && seen.Add(rel)) { leaks++; log.Error($"  LEAK Sensitive file | {rel} | tracked"); }
        if (Cli.TryCapture("git", ["log", "--all", "--diff-filter=A", "--name-only", "--format="], out List<string> added))
            foreach (string rel in added.Distinct())
                if (IsSensitive(Path.GetFileName(rel)) && seen.Add(rel)) { leaks++; log.Error($"  LEAK Sensitive file in git history | {rel} | history-only"); }
        if (leaks > 0)
            problems.Add($"The leak scan found {leaks} secret(s) or personal data that would be published (SANITIZE_01, red LEAK lines above). Fix it, or accept a false alarm in {Allowlist}.");
        else
            log.Success("[RELEASE] Nothing sensitive can reach GitHub.");
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) ? v.ValueKind switch { JsonValueKind.String => v.GetString() ?? string.Empty, JsonValueKind.Array => string.Join(",", v.EnumerateArray().Select(x => x.ToString())), _ => v.ToString() } : string.Empty;

    private static bool IsSensitive(string name) => SensitiveNames.Any(p => Like(name, p));

    private static bool Like(string value, string pattern) =>
        Regex.IsMatch(value, "^" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$", RegexOptions.IgnoreCase);

    internal static List<Dictionary<string, string>> LoadAllowlist(string path)
    {
        var rules = new List<Dictionary<string, string>>();
        if (!File.Exists(path)) return rules;
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var rule = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in line.Split(';'))
            {
                string[] pair = part.Split('=', 2);
                if (pair.Length == 2) rule[pair[0].Trim()] = pair[1].Trim();
            }
            if (rule.Count > 0) rules.Add(rule);
        }
        return rules;
    }

    private static bool Allowed(Dictionary<string, string> finding, List<Dictionary<string, string>> rules) =>
        rules.Any(rule => rule.All(kv => finding.TryGetValue(kv.Key, out string? actual) && Like(actual.Replace('\\', '/'), kv.Value)));
}
