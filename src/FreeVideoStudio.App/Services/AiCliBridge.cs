using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Diagnostics;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

public enum AiCliTool
{
    ClaudeCode,
    Codex,
    GeminiCli,
}

public sealed record AiCliLaunch(AiCliTool Tool, string FileName, IReadOnlyList<string> PrefixArgs, string ShownPath, bool ViaNode);

public sealed record AiCliRunResult(int ExitCode, string StandardOutput, string StandardError, string LastMessage);

public static class AiCliBridge
{
    internal const string Tag = "AICLIBRIDGE_01";
    internal const string MarkerPrefix = "local-cli:";
    internal const string DefaultModelChoice = "default";
    internal const string AccountTag = "AICLAUDEACCOUNTS_01";
    private static readonly AsyncLocal<string?> AccountFolder = new();

    public static string? ClaudeFolder
    {
        get => AccountFolder.Value;
        set => AccountFolder.Value = string.IsNullOrWhiteSpace(value) ? null : value;
    }
    internal static readonly TimeSpan MinimumWait = TimeSpan.FromMinutes(4);
    private static readonly SemaphoreSlim Lanes = new(2, 2);
    private static readonly object CacheGate = new();
    private static readonly Dictionary<AiCliTool, (AiCliLaunch? Launch, DateTime At)> Cache = new();
    private static readonly Regex ShimTarget = new("\"\\$basedir/([^\"]+\\.(?:exe|js|cjs|mjs))\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static Func<AiCliTool, AiCliLaunch?>? FindOverride { get; set; }
    public static string? WorkRoot { get; set; }
    internal static Func<AiCliLaunch, IReadOnlyList<string>, string, string, TimeSpan, CancellationToken, Task<AiCliRunResult>>? ExecOverride { get; set; }

    public static IReadOnlyList<AiCliTool> AllTools { get; } = new[] { AiCliTool.ClaudeCode, AiCliTool.Codex, AiCliTool.GeminiCli };

    public static string MarkerFor(AiVendor vendor) => MarkerPrefix + ToolFor(vendor).ToString().ToLowerInvariant();

    public static bool IsMarker(string? key)
        => key != null && key.Trim().StartsWith(MarkerPrefix, StringComparison.Ordinal);

    public static AiCliTool ToolFor(AiVendor vendor) => vendor switch
    {
        AiVendor.Anthropic => AiCliTool.ClaudeCode,
        AiVendor.OpenAI => AiCliTool.Codex,
        _ => AiCliTool.GeminiCli,
    };

    public static AiVendor VendorFor(AiCliTool tool) => tool switch
    {
        AiCliTool.ClaudeCode => AiVendor.Anthropic,
        AiCliTool.Codex => AiVendor.OpenAI,
        _ => AiVendor.Google,
    };

    public static string ToolName(AiCliTool tool) => tool switch
    {
        AiCliTool.ClaudeCode => "Claude Code",
        AiCliTool.Codex => "Codex",
        _ => "Gemini CLI",
    };

    public static string PlanName(AiCliTool tool) => tool switch
    {
        AiCliTool.ClaudeCode => "your Claude plan (Pro or Max)",
        AiCliTool.Codex => "your ChatGPT plan (Plus or Pro)",
        _ => "your Google account",
    };

    public static string PackageName(AiCliTool tool) => tool switch
    {
        AiCliTool.ClaudeCode => "@anthropic-ai/claude-code",
        AiCliTool.Codex => "@openai/codex",
        _ => "@google/gemini-cli",
    };

    public static string InstallPageUrl(AiCliTool tool) => tool switch
    {
        AiCliTool.ClaudeCode => "https://claude.com/product/claude-code",
        AiCliTool.Codex => "https://developers.openai.com/codex/cli",
        _ => "https://github.com/google-gemini/gemini-cli",
    };

    public static string LoginCommand(AiCliTool tool) => tool switch
    {
        AiCliTool.ClaudeCode => "claude",
        AiCliTool.Codex => "codex login",
        _ => "gemini",
    };

    public static bool CanWatchVideo(AiCliTool tool) => tool == AiCliTool.GeminiCli;

    public static IReadOnlyList<string> Models(AiCliTool tool) => tool switch
    {
        AiCliTool.ClaudeCode => new[] { "sonnet", "opus", "haiku" },
        _ => new[] { DefaultModelChoice },
    };

    public static string DefaultModel(AiCliTool tool) => Models(tool)[0];

    public static string ModelToSend(AiCliTool tool, string? configured)
    {
        string m = (configured ?? string.Empty).Trim();
        if (m.Length == 0 || string.Equals(m, DefaultModelChoice, StringComparison.OrdinalIgnoreCase)) return string.Empty;
        if (tool == AiCliTool.ClaudeCode)
        {
            if (Models(tool).Contains(m, StringComparer.OrdinalIgnoreCase)) return m.ToLowerInvariant();
            if (m.StartsWith("claude-", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(m, "^[A-Za-z0-9._-]{1,64}$")) return m;
            return string.Empty;
        }
        return string.Empty;
    }

    public static void ForgetDetection()
    {
        lock (CacheGate) Cache.Clear();
    }

    public static AiCliLaunch? Find(AiCliTool tool)
    {
        if (FindOverride is { } over) return over(tool);
        lock (CacheGate)
        {
            if (Cache.TryGetValue(tool, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromMinutes(2)) return hit.Launch;
        }
        AiCliLaunch? found = null;
        foreach (string candidate in Candidates(tool, FreshPath(),
                     Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                     Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                     Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)))
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                found = ToLaunch(tool, candidate);
                if (found != null) break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CoreLogger.Swallowed(ex);
            }
        }
        lock (CacheGate) Cache[tool] = (found, DateTime.UtcNow);
        return found;
    }

    internal static string BaseName(AiCliTool tool) => tool switch
    {
        AiCliTool.ClaudeCode => "claude",
        AiCliTool.Codex => "codex",
        _ => "gemini",
    };

    internal static IEnumerable<string> Candidates(AiCliTool tool, string? path, string userProfile, string roaming, string local)
    {
        string name = BaseName(tool);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> All()
        {
            foreach (string dir in (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                yield return Path.Combine(dir, name + ".exe");
                yield return Path.Combine(dir, name);
            }
            if (userProfile.Length > 0)
            {
                yield return Path.Combine(userProfile, ".local", "bin", name + ".exe");
                if (tool == AiCliTool.ClaudeCode) yield return Path.Combine(userProfile, ".claude", "local", "claude.exe");
            }
            if (roaming.Length > 0) yield return Path.Combine(roaming, "npm", name);
            if (tool == AiCliTool.Codex && userProfile.Length > 0)
                yield return Path.Combine(userProfile, ".codex", "packages", "standalone", "current", "bin", "codex.exe");
            if (local.Length > 0)
            {
                if (tool == AiCliTool.Codex) yield return Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe");
                yield return Path.Combine(local, "Microsoft", "WindowsApps", name + ".exe");
                yield return Path.Combine(local, "Programs", name, name + ".exe");
            }
        }
        foreach (string c in All())
            if (seen.Add(c)) yield return c;
    }

    internal const string FreshPathTag = "AICLIPATH_01";

    internal static string FreshPath()
    {
        var parts = new List<string>();
        foreach (string? p in new[]
                 {
                     Environment.GetEnvironmentVariable("PATH"),
                     ReadPath(EnvironmentVariableTarget.User),
                     ReadPath(EnvironmentVariableTarget.Machine),
                 })
            if (!string.IsNullOrWhiteSpace(p)) parts.Add(Environment.ExpandEnvironmentVariables(p));
        return string.Join(Path.PathSeparator, parts);
    }

    private static string? ReadPath(EnvironmentVariableTarget target)
    {
        try { return Environment.GetEnvironmentVariable("PATH", target); }
        catch (Exception ex) when (ex is System.Security.SecurityException or PlatformNotSupportedException)
        {
            CoreLogger.Swallowed(ex);
            return null;
        }
    }

    internal const string SignInTag = "AICLISIGNIN_01";

    internal static IReadOnlyList<string> SignInStatusArgs(AiCliTool tool) => tool switch
    {
        AiCliTool.ClaudeCode => new[] { "auth", "status" },
        AiCliTool.Codex => new[] { "login", "status" },
        _ => Array.Empty<string>(),
    };

    internal static bool? ParseSignedIn(AiCliTool tool, AiCliRunResult r)
    {
        string text = (r.StandardOutput ?? string.Empty) + " " + (r.StandardError ?? string.Empty);
        if (tool == AiCliTool.ClaudeCode)
        {
            if (text.Contains("\"loggedIn\": true", StringComparison.Ordinal) || text.Contains("\"loggedIn\":true", StringComparison.Ordinal)) return true;
            if (text.Contains("\"loggedIn\": false", StringComparison.Ordinal) || text.Contains("\"loggedIn\":false", StringComparison.Ordinal)) return false;
            return null;
        }
        if (tool == AiCliTool.Codex)
        {
            if (text.Contains("Not logged in", StringComparison.OrdinalIgnoreCase)) return false;
            if (r.ExitCode == 0 && text.Contains("Logged in", StringComparison.OrdinalIgnoreCase)) return true;
            return r.ExitCode == 0 ? null : false;
        }
        return null;
    }

    internal const string ReadyCheckTag = "AIPLANCHECK_01";

    internal static async Task EnsureReadyAsync(AiVendor vendor, Action<string>? progress, CancellationToken ct)
    {
        AiCliTool tool = ToolFor(vendor);
        if (Find(tool) == null) throw NotInstalled(vendor);
        progress?.Invoke($"Checking that {ToolName(tool)} is signed in…");
        bool? signedIn = await IsSignedInAsync(tool, ct).ConfigureAwait(false);
        if (signedIn == false)
            throw new AiProviderException(vendor, AiProviderErrorKind.InvalidKey,
                $"{ToolName(tool)} is not signed in. Open it once, sign in with {PlanName(tool)}, then try again.");
    }

    public static async Task<bool?> IsSignedInAsync(AiCliTool tool, CancellationToken ct)
    {
        var args = SignInStatusArgs(tool);
        if (args.Count == 0 || Find(tool) is not { } launch) return null;
        string work = Path.Combine(WorkRoot ?? Path.GetTempPath(), "ai-cli");
        try
        {
            Directory.CreateDirectory(work);
            var r = await (ExecOverride ?? ExecAsync)(launch, args, string.Empty, work, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            bool? signed = ParseSignedIn(tool, r);
            CoreLogger.Info("AI", $"{SignInTag}: {ToolName(tool)} signed in: {(signed?.ToString() ?? "unknown")}.");
            return signed;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            CoreLogger.Swallowed(ex);
            return null;
        }
    }

    internal static IReadOnlyList<string> SignInArgs(AiCliTool tool) => tool switch
    {
        AiCliTool.ClaudeCode => new[] { "/login" },
        AiCliTool.Codex => new[] { "login" },
        _ => Array.Empty<string>(),
    };

    public static bool OpenSignIn(AiCliTool tool, string? claudeFolder = null)
    {
        if (Find(tool) is not { } launch) return false;
        try
        {
            bool own = tool == AiCliTool.ClaudeCode && !string.IsNullOrWhiteSpace(claudeFolder);
            var psi = new ProcessStartInfo(launch.FileName) { UseShellExecute = !own, CreateNoWindow = false, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
            if (own) psi.Environment["CLAUDE_CONFIG_DIR"] = claudeFolder!;
            foreach (string a in launch.PrefixArgs) psi.ArgumentList.Add(a);
            foreach (string a in SignInArgs(tool)) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            CoreLogger.Info("AI", $"{SignInTag}: opened the {ToolName(tool)} sign-in window.");
            ForgetDetection();
            return p != null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            CoreLogger.Swallowed(ex);
            return false;
        }
    }

    internal static AiCliLaunch? ToLaunch(AiCliTool tool, string path)
    {
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return new AiCliLaunch(tool, path, Array.Empty<string>(), path, false);
        if (Path.HasExtension(path) || new FileInfo(path).Length > 64 * 1024) return null;
        return ResolveShim(tool, path, File.ReadAllText(path), FindNode);
    }

    internal static AiCliLaunch? ResolveShim(AiCliTool tool, string shimPath, string shimText, Func<string, string?> findNode)
    {
        string dir = Path.GetDirectoryName(shimPath) ?? string.Empty;
        string? target = ShimTarget.Matches(shimText).Select(m => m.Groups[1].Value).LastOrDefault();
        if (target == null) return null;
        string full = Path.GetFullPath(Path.Combine(dir, target.Replace('/', Path.DirectorySeparatorChar)));
        if (full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return new AiCliLaunch(tool, full, Array.Empty<string>(), shimPath, false);
        string? node = findNode(dir);
        return node == null ? null : new AiCliLaunch(tool, node, new[] { full }, shimPath, true);
    }

    internal static string? FindNode(string shimDir)
    {
        string local = Path.Combine(shimDir, "node.exe");
        if (File.Exists(local)) return local;
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                string p = Path.Combine(dir, "node.exe");
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException ex)
            {
                CoreLogger.Swallowed(ex);
            }
        }
        string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
        return File.Exists(pf) ? pf : null;
    }

    public static Task<IReadOnlyList<string>> ListModelsAsync(AiVendor vendor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        AiCliTool tool = ToolFor(vendor);
        if (Find(tool) == null) throw NotInstalled(vendor);
        return Task.FromResult(Models(tool));
    }

    internal static AiProviderException NotInstalled(AiVendor vendor)
    {
        AiCliTool tool = ToolFor(vendor);
        return new AiProviderException(vendor, AiProviderErrorKind.InvalidKey,
            $"{ToolName(tool)} was not found on this PC. Install it and sign in once with {PlanName(tool)}, or pick another AI in Settings › AI.");
    }

    internal static IReadOnlyList<string> BuildArgs(AiCliTool tool, string model, string schema, IReadOnlyList<string> imageFiles, string schemaFile, string answerFile)
    {
        var a = new List<string>();
        switch (tool)
        {
            case AiCliTool.ClaudeCode:
                if (imageFiles.Count > 0)
                    a.AddRange(new[] { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--strict-mcp-config", "--no-session-persistence", "--disable-slash-commands", "--tools", string.Empty });
                else
                    a.AddRange(new[] { "-p", "--output-format", "json", "--strict-mcp-config", "--no-session-persistence", "--disable-slash-commands", "--tools", "Read", "--allowedTools", "Read" });
                if (schema.Length > 0) { a.Add("--json-schema"); a.Add(schema); }
                if (model.Length > 0) { a.Add("--model"); a.Add(model); }
                break;
            case AiCliTool.Codex:
                a.AddRange(new[] { "exec", "--skip-git-repo-check", "--sandbox", "read-only", "--color", "never", "--output-last-message", answerFile });
                if (schema.Length > 0) { a.Add("--output-schema"); a.Add(schemaFile); }
                if (model.Length > 0) { a.Add("--model"); a.Add(model); }
                foreach (string img in imageFiles) { a.Add("--image"); a.Add(img); }
                a.Add("-");
                break;
            default:
                a.AddRange(new[] { "--output-format", "json" });
                if (model.Length > 0) { a.Add("--model"); a.Add(model); }
                a.Add("-p");
                a.Add("Follow the instructions above and answer with the JSON only.");
                break;
        }
        return a;
    }

    internal static string BuildPrompt(AiCliTool tool, string prompt, IReadOnlyList<AiImageInput> images, IReadOnlyList<string> imageFiles, string? videoFile, string schema)
    {
        var sb = new StringBuilder();
        bool inline = PicturesGoInline(tool, imageFiles.Count);
        sb.AppendLine(inline ? ClaudePictureIntro : "You are a helper inside a video editor. Do not change any file. Do not run commands. Only look at the files named below and answer.");
        if (imageFiles.Count > 0)
        {
            sb.AppendLine();
            if (!inline) sb.AppendLine(tool == AiCliTool.Codex ? "The pictures are attached in this order:" : "Look at these picture files, in this order:");
            for (int i = 0; i < imageFiles.Count; i++)
            {
                if (inline)
                {
                    sb.AppendLine(PictureHeading(i, images));
                    continue;
                }
                string label = i < images.Count && !string.IsNullOrWhiteSpace(images[i].Label) ? " — " + images[i].Label!.Trim() : string.Empty;
                string name = Path.GetFileName(imageFiles[i]);
                string reference = tool == AiCliTool.GeminiCli ? "@" + name : name;
                sb.Append("Picture ").Append(i + 1).Append(": ").Append(reference).AppendLine(label);
            }
        }
        if (videoFile != null)
        {
            sb.AppendLine();
            sb.Append("Video: @").AppendLine(Path.GetFileName(videoFile));
        }
        sb.AppendLine();
        sb.AppendLine(prompt);
        if (schema.Length > 0 && tool == AiCliTool.GeminiCli)
        {
            sb.AppendLine();
            sb.AppendLine("Answer with ONE JSON value that matches this JSON schema, and nothing else (no markdown, no text around it):");
            sb.AppendLine(schema);
        }
        return sb.ToString();
    }

    internal const string PicturesTag = "AICLIPICTURES_01";
    private const string ClaudePictureIntro = "You are a helper inside a video editor. The pictures are in this message, each one right after its own number and label. Look at every picture and answer.";

    internal static bool PicturesGoInline(AiCliTool tool, int pictures) => tool == AiCliTool.ClaudeCode && pictures > 0;

    private static string PictureHeading(int index, IReadOnlyList<AiImageInput> images)
    {
        string? label = index < images.Count ? images[index].Label : null;
        return string.IsNullOrWhiteSpace(label) ? $"Picture {index + 1}:" : $"Picture {index + 1} — {label.Trim()}:";
    }

    internal static string BuildClaudeMessage(string prompt, IReadOnlyList<AiImageInput> images)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            void Text(string value)
            {
                w.WriteStartObject();
                w.WriteString("type", "text");
                w.WriteString("text", value);
                w.WriteEndObject();
            }
            w.WriteStartObject();
            w.WriteString("type", "user");
            w.WriteStartObject("message");
            w.WriteString("role", "user");
            w.WriteStartArray("content");
            Text(ClaudePictureIntro);
            for (int i = 0; i < images.Count; i++)
            {
                Text(PictureHeading(i, images));
                w.WriteStartObject();
                w.WriteString("type", "image");
                w.WriteStartObject("source");
                w.WriteString("type", "base64");
                w.WriteString("media_type", images[i].MimeType);
                w.WriteBase64String("data", images[i].Data);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            Text(prompt);
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    internal static string ClaudeResultLine(string output)
    {
        foreach (string line in output.Split('\n').Reverse())
        {
            string t = line.Trim();
            if (!t.StartsWith('{')) continue;
            try
            {
                using var doc = JsonDocument.Parse(t);
                if (doc.RootElement.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "result") return t;
            }
            catch (JsonException ex)
            {
                CoreLogger.Swallowed(ex);
            }
        }
        return output;
    }

    public static async Task<string> GenerateJsonAsync(
        AiVendor vendor,
        string model,
        string prompt,
        IReadOnlyList<AiImageInput> images,
        AiVideoInput? video,
        string jsonSchema,
        GeminiCallOptions? options,
        Action<string>? userLog,
        CancellationToken ct)
    {
        AiCliTool tool = ToolFor(vendor);
        AiCliLaunch launch = Find(tool) ?? throw NotInstalled(vendor);
        if (video != null && !CanWatchVideo(tool))
            throw new AiProviderException(vendor, AiProviderErrorKind.BadRequest, $"{ToolName(tool)} cannot watch video clips. Pick Google Gemini for this step.");
        images ??= Array.Empty<AiImageInput>();
        string schema = tool switch
        {
            AiCliTool.ClaudeCode => AiJsonSchema.Translate(jsonSchema, strict: false).Schema,
            AiCliTool.Codex => AiJsonSchema.Translate(jsonSchema, strict: true).Schema,
            _ => AiJsonSchema.ToGeminiDialect(jsonSchema),
        };
        bool wrapped = tool != AiCliTool.GeminiCli && AiJsonSchema.Translate(jsonSchema, strict: tool == AiCliTool.Codex).Wrapped;
        string sendModel = ModelToSend(tool, model);
        TimeSpan wait = options?.Timeout is { } t && t > MinimumWait ? t + TimeSpan.FromMinutes(1) : MinimumWait;

        string work = Path.Combine(WorkRoot ?? Path.Combine(Path.GetTempPath(), "FreeVideoStudio"), "ai-cli", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var files = new List<string>();
            bool inline = PicturesGoInline(tool, images.Count);
            for (int i = 0; i < images.Count; i++)
            {
                string ext = images[i].MimeType.Contains("png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
                string f = Path.Combine(work, $"picture{i + 1:00}{ext}");
                if (!inline) await File.WriteAllBytesAsync(f, images[i].Data, ct).ConfigureAwait(false);
                files.Add(f);
            }
            string? videoFile = null;
            if (video != null)
            {
                videoFile = Path.Combine(work, "clip.mp4");
                await File.WriteAllBytesAsync(videoFile, video.Data, ct).ConfigureAwait(false);
            }
            string schemaFile = Path.Combine(work, "answer-schema.json");
            string answerFile = Path.Combine(work, "answer.txt");
            if (schema.Length > 0) await File.WriteAllTextAsync(schemaFile, schema, ct).ConfigureAwait(false);
            string fullPrompt = BuildPrompt(tool, prompt, images, files, videoFile, schema);
            string stdin = inline ? BuildClaudeMessage(prompt, images) : fullPrompt;
            var args = BuildArgs(tool, sendModel, schema, files, schemaFile, answerFile);

            string name = ToolName(tool);
            string marker = MarkerFor(vendor);
            if (Lanes.CurrentCount == 0)
                userLog?.Invoke($"Waiting for the previous {name} request on this PC to finish first…");
            await Lanes.WaitAsync(ct).ConfigureAwait(false);
            AiCliRunResult run;
            var clock = Stopwatch.StartNew();
            long mediaBytes = images.Sum(i => (long)i.Data.Length) + (video?.Data.Length ?? 0);
            string diagnosticId = AiDiagnostics.StartPlain(name, sendModel, fullPrompt, images.Count + (video != null ? 1 : 0), mediaBytes,
                $"tool={name} schema={(schema.Length > 0 ? "yes" : "no")} wait={(int)wait.TotalSeconds}s", marker);
            try
            {
                userLog?.Invoke($"Asking {name} on this PC ({PlanName(tool)}) — {images.Count} picture(s){(video != null ? " and a clip" : string.Empty)}…");
                AiUsageMeter.RequestStarted(vendor, marker);
                run = await AiHttpHelper.WithHeartbeatAsync(name, clock, userLog,
                    () => (ExecOverride ?? ExecAsync)(launch, args, stdin, work, wait, ct), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                AiDiagnostics.End(diagnosticId, "kind=Timeout", clock.Elapsed, marker);
                throw new AiProviderException(vendor, AiProviderErrorKind.Timeout, $"{name} did not answer within {(int)wait.TotalMinutes} minutes.");
            }
            catch (OperationCanceledException)
            {
                AiDiagnostics.End(diagnosticId, "cancelled by the user", clock.Elapsed, marker);
                throw;
            }
            finally
            {
                Lanes.Release();
            }
            if (run.LastMessage.Length == 0 && File.Exists(answerFile))
                run = run with { LastMessage = await File.ReadAllTextAsync(answerFile, ct).ConfigureAwait(false) };
            if (inline) run = run with { StandardOutput = ClaudeResultLine(run.StandardOutput) };
            AiDiagnostics.Write(diagnosticId, $"exit={run.ExitCode} answer={(run.LastMessage.Length > 0 ? run.LastMessage : run.StandardOutput)} stderr={run.StandardError}", marker);
            string answer;
            try
            {
                answer = ParseAnswer(vendor, run);
            }
            catch (AiProviderException ex)
            {
                AiDiagnostics.End(diagnosticId, $"exit={run.ExitCode} kind={ex.Kind}", clock.Elapsed, marker);
                throw;
            }
            AiDiagnostics.End(diagnosticId, $"exit={run.ExitCode} ok", clock.Elapsed, marker);
            if (tool != AiCliTool.ClaudeCode) AiUsageMeter.Record(vendor, name, 0, 0, 0, null, marker);
            AiRequestTiming.Observe(name, clock.Elapsed);
            userLog?.Invoke(AiHttpHelper.AnsweredLine(name, clock.Elapsed));
            RuntimeLog.Info("AICLI", $"{Tag}: {name} answered in {clock.ElapsedMilliseconds} ms ({images.Count} pictures).");
            return AiJsonSchema.Normalize(answer, wrapped);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CoreLogger.Swallowed(ex); }
        }
    }

    internal const string ProbeTag = "AIREADYPROBE_01";
    internal const string ProbePrompt = "This is a connection check. Do not use any tool. Reply with exactly this JSON and nothing else: {\"ok\":true}";
    internal static readonly TimeSpan ProbeWait = TimeSpan.FromSeconds(90);

    public static async Task ProbeAsync(AiVendor vendor, string model, CancellationToken ct)
    {
        AiCliTool tool = ToolFor(vendor);
        AiCliLaunch launch = Find(tool) ?? throw NotInstalled(vendor);
        string work = Path.Combine(WorkRoot ?? Path.Combine(Path.GetTempPath(), "FreeVideoStudio"), "ai-cli", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string answerFile = Path.Combine(work, "answer.txt");
            var args = BuildArgs(tool, ModelToSend(tool, model), string.Empty, Array.Empty<string>(), Path.Combine(work, "answer-schema.json"), answerFile);
            AiCliRunResult run;
            try
            {
                run = await (ExecOverride ?? ExecAsync)(launch, args, ProbePrompt, work, ProbeWait, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new AiProviderException(vendor, AiProviderErrorKind.Timeout, $"{ToolName(tool)} did not answer the connection check.");
            }
            if (run.LastMessage.Length == 0 && File.Exists(answerFile))
                run = run with { LastMessage = await File.ReadAllTextAsync(answerFile, ct).ConfigureAwait(false) };
            ParseAnswer(vendor, run);
            CoreLogger.Info("AI", $"{ProbeTag}: {ToolName(tool)}{(ClaudeFolder != null ? " (extra account)" : string.Empty)} answered the tiny connection check.");
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CoreLogger.Swallowed(ex); }
        }
    }

    internal static string ParseAnswer(AiVendor vendor, AiCliRunResult run)
    {
        AiCliTool tool = ToolFor(vendor);
        string text;
        switch (tool)
        {
            case AiCliTool.ClaudeCode:
                text = ClaudeAnswer(vendor, run);
                break;
            case AiCliTool.Codex:
                if (run.ExitCode != 0 || run.LastMessage.Trim().Length == 0) throw Failure(vendor, run.StandardError + "\n" + run.StandardOutput, run.ExitCode);
                text = run.LastMessage;
                break;
            default:
                text = GeminiAnswer(vendor, run);
                break;
        }
        string? json = ExtractJson(text);
        if (json == null)
            throw new AiProviderException(vendor, AiProviderErrorKind.MalformedResponse, $"{ToolName(tool)} answered, but not with the data the app asked for. Try again.", Trim(text));
        return json;
    }

    private static string ClaudeAnswer(AiVendor vendor, AiCliRunResult run)
    {
        JsonElement? result = null;
        try
        {
            using var doc = JsonDocument.Parse(run.StandardOutput);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement e in root.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.String && ty.GetString() == "result")
                        result = e.Clone();
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                result = root.Clone();
            }
        }
        catch (JsonException ex)
        {
            CoreLogger.Swallowed(ex);
        }
        if (result is not { } r) throw Failure(vendor, run.StandardError + "\n" + run.StandardOutput, run.ExitCode);
        string resultText = r.TryGetProperty("result", out var rt) && rt.ValueKind == JsonValueKind.String ? rt.GetString() ?? string.Empty : string.Empty;
        bool isError = r.TryGetProperty("is_error", out var ie) && ie.ValueKind == JsonValueKind.True;
        if (isError) throw Failure(vendor, resultText + "\n" + run.StandardError, run.ExitCode);
        if (r.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            long input = Num(u, "input_tokens") + Num(u, "cache_read_input_tokens") + Num(u, "cache_creation_input_tokens");
            AiUsageMeter.Record(vendor, "Claude Code", input, Num(u, "output_tokens"), 0, null, MarkerFor(vendor));
        }
        if (r.TryGetProperty("structured_output", out var so) && so.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            return so.GetRawText();
        return resultText;
    }

    private static string GeminiAnswer(AiVendor vendor, AiCliRunResult run)
    {
        string? body = ExtractJson(run.StandardOutput, allowFence: false);
        if (body != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
                    {
                        string msg = err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? string.Empty : err.GetRawText();
                        throw Failure(vendor, msg + "\n" + run.StandardError, run.ExitCode);
                    }
                    if (root.TryGetProperty("response", out var resp) && resp.ValueKind == JsonValueKind.String)
                        return resp.GetString() ?? string.Empty;
                }
            }
            catch (JsonException ex)
            {
                CoreLogger.Swallowed(ex);
            }
        }
        throw Failure(vendor, run.StandardError + "\n" + run.StandardOutput, run.ExitCode);
    }

    private static long Num(JsonElement o, string name)
        => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;

    internal static AiProviderException Failure(AiVendor vendor, string text, int exitCode)
    {
        AiCliTool tool = ToolFor(vendor);
        string t = text ?? string.Empty;
        string name = ToolName(tool);
        AiProviderErrorKind kind;
        string message;
        if (Has(t, "usage limit", "limit reached", "limit will reset", "out of credits", "credit balance", "quota", "exceeded your", "resource_exhausted", "plan limit", "hit your limit"))
        {
            kind = AiProviderErrorKind.QuotaExhausted;
            message = $"{name}: {PlanName(tool)} has used up its AI allowance for now.";
        }
        else if (Has(t, "rate limit", "429", "too many requests"))
        {
            kind = AiProviderErrorKind.RateLimited;
            message = $"{name} is getting too many requests right now.";
        }
        else if (Has(t, "not logged in", "please log in", "please login", "/login", "invalid api key", "authentication", "unauthorized", "401", "sign in", "login required", "oauth"))
        {
            kind = AiProviderErrorKind.InvalidKey;
            message = $"{name} is not signed in. Open it once, sign in with {PlanName(tool)}, then try again.";
        }
        else if (Has(t, "overloaded", "529", "503", "unavailable", "server error", "500"))
        {
            kind = AiProviderErrorKind.Overloaded;
            message = $"{name}'s AI service is busy or down right now.";
        }
        else if (Has(t, "enotfound", "econnreset", "etimedout", "network", "getaddrinfo", "connection"))
        {
            kind = AiProviderErrorKind.Network;
            message = $"{name} could not reach the internet.";
        }
        else
        {
            kind = AiProviderErrorKind.MalformedResponse;
            message = $"{name} stopped without an answer (code {exitCode}).";
        }
        return new AiProviderException(vendor, kind, message, Trim(t));
    }

    private static bool Has(string text, params string[] needles)
        => needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));

    private static string Trim(string text)
    {
        string s = SecretRedactor.RedactSecrets((text ?? string.Empty).Trim());
        return s.Length > 600 ? s[..600] : s;
    }

    internal static string? ExtractJson(string? text, bool allowFence = true)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string s = text.Trim();
        if (Balanced(s, 0) == s.Length - 1 && IsJson(s)) return s;
        var fence = allowFence ? Regex.Match(s, "```(?:json)?\\s*([\\s\\S]*?)```", RegexOptions.IgnoreCase) : Match.Empty;
        if (fence.Success) s = fence.Groups[1].Value.Trim();
        int tries = 0;
        for (int start = 0; start < s.Length && tries < 20; start++)
        {
            if (s[start] != '{' && s[start] != '[') continue;
            int end = Balanced(s, start);
            if (end < 0) continue;
            tries++;
            string candidate = s[start..(end + 1)];
            if (IsJson(candidate)) return candidate;
        }
        return null;
    }

    internal static int Balanced(string s, int start)
    {
        if (start >= s.Length || (s[start] != '{' && s[start] != '[')) return -1;
        int depth = 0;
        bool inString = false;
        for (int i = start; i < s.Length; i++)
        {
            char c = s[i];
            if (inString)
            {
                if (c == '\\') i++;
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"') inString = true;
            else if (c == '{' || c == '[') depth++;
            else if (c == '}' || c == ']')
            {
                depth--;
                if (depth == 0) return i;
                if (depth < 0) return -1;
            }
        }
        return -1;
    }

    private static bool IsJson(string s)
    {
        try
        {
            using var _ = JsonDocument.Parse(s);
            return true;
        }
        catch (JsonException ex)
        {
            CoreLogger.Swallowed(ex);
            return false;
        }
    }

    internal static async Task<AiCliRunResult> ExecAsync(AiCliLaunch launch, IReadOnlyList<string> args, string stdin, string workDir, TimeSpan wait, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = launch.FileName,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string p in launch.PrefixArgs) psi.ArgumentList.Add(p);
        foreach (string a in args) psi.ArgumentList.Add(a);
        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["CI"] = "1";
        if (launch.Tool == AiCliTool.ClaudeCode && AccountFolder.Value is { } folder) psi.Environment["CLAUDE_CONFIG_DIR"] = folder;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(wait);
        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new InvalidOperationException("Could not start " + launch.FileName);
        try { ChildProcessTracker.AddProcess(process); } catch (Exception ex) { CoreLogger.Swallowed(ex); }
        Task<string> outTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> errTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            var writer = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false));
            await writer.WriteAsync(stdin.AsMemory(), cts.Token).ConfigureAwait(false);
            await writer.FlushAsync(cts.Token).ConfigureAwait(false);
            writer.Close();
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception kill) { CoreLogger.Swallowed(kill); }
            if (ex is OperationCanceledException) throw;
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        string output = await outTask.ConfigureAwait(false);
        string error = await errTask.ConfigureAwait(false);
        return new AiCliRunResult(process.ExitCode, output, error, string.Empty);
    }
}
