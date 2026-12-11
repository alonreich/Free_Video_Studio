using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

public sealed record ViralPostResult(
    string Title,
    string Caption,
    IReadOnlyList<string> Hashtags)
{
    public string FormattedDescription =>
        string.IsNullOrWhiteSpace(Caption)
            ? string.Join(" ", Hashtags)
            : $"{Caption}\n\n{string.Join(" ", Hashtags)}";
}

public enum ViralPostStatus
{
    AiGenerated,
    NoKey,
    Failed,
    AccountProblem,
}

public sealed record ViralPostOutcome(ViralPostStatus Status, ViralPostResult? Post, string? Message);

public static class AiViralPostService
{
    public static readonly TimeSpan OverallDeadline = TimeSpan.FromSeconds(75);

    private sealed record CachedFrameSet(double DurationSec, IReadOnlyList<AiImageInput> Images);
    private const int MaxFrameCacheEntries = 16;
    private static readonly object s_frameCacheLock = new();
    private static readonly Dictionary<string, CachedFrameSet> s_frameCache = new(StringComparer.Ordinal);
    private static readonly Queue<string> s_frameCacheOrder = new();

    internal const string AnswerCacheTag = "AIVIRALCACHE_01";
    private static readonly object s_answerLock = new();
    private static readonly Dictionary<string, ViralPostResult> s_answers = new(StringComparer.Ordinal);

    internal static string AnswerKey(string videoPath, AiVendor vendor, string model, string? platform)
        => $"{BuildVideoFingerprint(videoPath)}|{vendor}|{model}|{platform ?? "any"}";

    internal static void ForgetAnswers()
    {
        lock (s_answerLock) s_answers.Clear();
    }

    internal static string PlatformLine(string? platform)
        => string.IsNullOrWhiteSpace(platform)
            ? string.Empty
            : $"The user is about to post this on {platform.Trim()}. Write it for {platform.Trim()} first (its style, length and hashtags), and keep it usable on the others.";

    internal static int CachedFrameSetCount
    {
        get { lock (s_frameCacheLock) return s_frameCache.Count; }
    }

    private static string BuildVideoFingerprint(string videoPath)
    {
        long size = 0, mtime = 0;
        try
        {
            var fi = new FileInfo(videoPath);
            if (fi.Exists) { size = fi.Length; mtime = fi.LastWriteTimeUtc.Ticks; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { RuntimeLog.Swallowed(ex); }
        return $"{videoPath}|{size}|{mtime}";
    }

    private const string ViralPostJsonSchema = """
        {
          "type": "object",
          "properties": {
            "title": { "type": "string" },
            "caption": { "type": "string" },
            "hashtags": {
              "type": "array",
              "items": { "type": "string" }
            }
          },
          "required": ["title", "caption", "hashtags"]
        }
        """;

    public static async Task<ViralPostResult?> GenerateViralPostAsync(
        string ffmpegPath,
        string videoPath,
        AiVendor vendor,
        string apiKey,
        string? model = null,
        CancellationToken ct = default)
        => (await GenerateAsync(ffmpegPath, videoPath, vendor, apiKey, model, null, ct).ConfigureAwait(false)).Post;

    public static Task<ViralPostOutcome> GenerateAsync(
        string ffmpegPath,
        string videoPath,
        AiVendor vendor,
        string apiKey,
        string? model = null,
        string? avoidTitle = null,
        CancellationToken ct = default)
        => GenerateWithStatusAsync(ffmpegPath, videoPath, vendor, apiKey, model, avoidTitle, null, ct);

    public static async Task<ViralPostOutcome> GenerateWithStatusAsync(
        string ffmpegPath,
        string videoPath,
        AiVendor vendor,
        string apiKey,
        string? model = null,
        string? avoidTitle = null,
        Action<string>? statusCallback = null,
        CancellationToken ct = default,
        string? platform = null)
    {
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
            throw new FileNotFoundException("Video file not found", videoPath);

        if (string.IsNullOrWhiteSpace(apiKey))
            return new ViralPostOutcome(ViralPostStatus.NoKey, null, "Add an AI key to get a title, caption and hashtags written for this video.");
        if (AiKeyHealth.IsNotWorking(vendor, apiKey))
            return new ViralPostOutcome(ViralPostStatus.AccountProblem, null, $"Your {AiVisionProviders.DisplayName(vendor)} key does not work any more. {AiAccountFix.NothingCharged} Press SET UP AI to fix it.");

        var provider = AiVisionProviders.Get(vendor);
        string effectiveModel = !string.IsNullOrWhiteSpace(model) ? model : provider.DefaultModel;
        string vendorName = AiVisionProviders.DisplayName(vendor);
        string answerKey = AnswerKey(videoPath, vendor, effectiveModel, platform);
        if (avoidTitle == null)
        {
            ViralPostResult? saved;
            lock (s_answerLock) s_answers.TryGetValue(answerKey, out saved);
            if (saved != null)
            {
                RuntimeLog.Info("AI_VIRAL", $"Reused the post written earlier for this file ({AnswerCacheTag}).");
                return new ViralPostOutcome(ViralPostStatus.AiGenerated, saved, "Reused the post written earlier for this file, so no new AI request. Press ↻ NEW VERSION for a different one.");
            }
        }
        AiProgress.Plan(
            new AiProgressStage("pictures", "Taking 3 pictures of your video on this PC", 4),
            new AiProgressStage("ask", $"Asking {vendorName} to write the post", AiRequestTiming.TypicalSeconds(vendor) + 5));
        AiProgress.Enter("pictures");

        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadlineCts.CancelAfter(OverallDeadline);
        CancellationToken runCt = deadlineCts.Token;

        var tempFrames = new List<string>();
        try
        {
            string fp = BuildVideoFingerprint(videoPath);
            CachedFrameSet? cached;
            lock (s_frameCacheLock) s_frameCache.TryGetValue(fp, out cached);

            double durationSec;
            IReadOnlyList<AiImageInput> images;
            if (cached != null && cached.Images.Count > 0)
            {
                durationSec = cached.DurationSec;
                images = cached.Images;
                statusCallback?.Invoke("Using the pictures taken earlier…");
            }
            else
            {
                statusCallback?.Invoke("Checking your video…");
                durationSec = await AiFfmpeg.ProbeDurationSecAsync(ffmpegPath, videoPath, runCt).ConfigureAwait(false);
                if (durationSec <= 0) durationSec = 30.0;

                var extracted = new List<AiImageInput>();
                double[] fracs = { 0.20, 0.50, 0.80 };
                for (int i = 0; i < fracs.Length; i++)
                {
                    runCt.ThrowIfCancellationRequested();
                    double t = Math.Clamp(durationSec * fracs[i], 0.2, Math.Max(0.2, durationSec - 0.2));
                    statusCallback?.Invoke($"Taking picture {i + 1} of {fracs.Length}…");
                    string tempPath = Path.Combine(Path.GetTempPath(), $"fvs_viral_frame_{Guid.NewGuid():N}.jpg");
                    tempFrames.Add(tempPath);

                    if (await AiFfmpeg.ExtractFrameJpegAsync(ffmpegPath, videoPath, t, tempPath, runCt).ConfigureAwait(false))
                    {
                        byte[] data = await File.ReadAllBytesAsync(tempPath, runCt).ConfigureAwait(false);
                        extracted.Add(new AiImageInput(data, "image/jpeg", $"Scene at {t:F1}s of {durationSec:F0}s"));
                    }
                }

                if (extracted.Count == 0)
                    return new ViralPostOutcome(ViralPostStatus.Failed, null, "Could not read frames from the exported video.");

                images = extracted;
                lock (s_frameCacheLock)
                {
                    if (!s_frameCache.ContainsKey(fp))
                    {
                        while (s_frameCacheOrder.Count >= MaxFrameCacheEntries)
                            s_frameCache.Remove(s_frameCacheOrder.Dequeue());
                        s_frameCache[fp] = new CachedFrameSet(durationSec, images);
                        s_frameCacheOrder.Enqueue(fp);
                    }
                }
            }

            string different = string.IsNullOrWhiteSpace(avoidTitle)
                ? string.Empty
                : $"\nThe user asked for a NEW version. Write a clearly different angle than this previous title: \"{avoidTitle.Trim()}\".\n";

            string prompt = $"""
                You are a top social media strategist and viral short-form video editor.
                Look at these scenes from a {durationSec:F0}-second exported video and write high-engagement copy for YouTube Shorts, TikTok and Instagram Reels.
                Describe what is ACTUALLY visible; never invent events that are not shown.
                {different}
                {PlatformLine(platform)}
                1. "title": a scroll-stopping title strictly UNDER 60 CHARACTERS. Use a curiosity gap, high stakes or current meme framing (e.g. "Bro pushed the wrong building...", "POV: they thought they won 💀", "The 1v4 that broke their lobby"). Never generic titles like "Epic Gameplay Clip".
                2. "caption": 1-2 punchy sentences that hook the viewer and end with a comment-driving call to action (e.g. "Rate this clutch 1-10 👇").
                3. "hashtags": 6 to 8 high-reach hashtags. For gameplay include broad ones like #gaming #fyp #shorts plus the game / genre if you recognise it; otherwise pick tags that fit what is shown.

                Return strictly a JSON object matching the requested schema.
                """;

            statusCallback?.Invoke($"Asking {vendorName} to write a title, caption and hashtags…");
            AiProgress.Enter("ask");
            string jsonResponse = await provider.GenerateJsonAsync(
                apiKey,
                effectiveModel,
                prompt,
                images,
                video: null,
                ViralPostJsonSchema,
                options: GeminiCallOptions.Creative,
                userLog: beat => statusCallback?.Invoke($"{vendorName}: {beat}"),
                ct: runCt).ConfigureAwait(false);

            ViralPostResult? post = TryParseJsonResponse(jsonResponse);
            if (post == null)
            {
                RuntimeLog.Fail("AI_VIRAL", AiDiagnostics.Tag + GeminiClient.Redact(
                    $"{vendorName} ({effectiveModel}) unparseable viral post response. Prompt excerpt: {Truncate(prompt, 400)} | Raw response: {Truncate(jsonResponse, 1200)}",
                    apiKey));
                return new ViralPostOutcome(ViralPostStatus.Failed, null, "The AI's answer could not be read. Try again.");
            }
            lock (s_answerLock)
            {
                if (s_answers.Count >= MaxFrameCacheEntries) s_answers.Clear();
                s_answers[answerKey] = post;
            }
            return new ViralPostOutcome(ViralPostStatus.AiGenerated, post, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ViralPostOutcome(ViralPostStatus.Failed, null,
                $"Timed out after {(int)OverallDeadline.TotalSeconds}s waiting on {vendorName} ({effectiveModel}). Click ↻ RETRY to try again.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AiProviderException ex)
        {
            RuntimeLog.Fail("AI_VIRAL", AiDiagnostics.Tag + GeminiClient.Redact($"{ex.Vendor} {ex.Kind}: {ex.Message} {ex.Detail}", apiKey));
            if (AiAccountFix.KindFor(ex.Kind) != AiFixKind.None)
                return new ViralPostOutcome(ViralPostStatus.AccountProblem, null, $"{ex.Message} {AiAccountFix.NothingCharged} Press SET UP AI to fix it.");
            return new ViralPostOutcome(ViralPostStatus.Failed, null, ex.Message);
        }
        catch (Exception ex)
        {
            RuntimeLog.Fail("AI_VIRAL", AiDiagnostics.Tag + GeminiClient.Redact($"{ex.GetType().Name}: {ex.Message}", apiKey));
            return new ViralPostOutcome(ViralPostStatus.Failed, null, "Something went wrong while writing the post. Try again.");
        }
        finally
        {
            foreach (string file in tempFrames)
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); }
                    catch (Exception ex) { RuntimeLog.Swallowed(ex); }
                }
            }
        }
    }

    private static string Truncate(string? s, int max)
        => string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max] + "…");

    public static ViralPostResult? TryParseJsonResponse(string? json)
    {
        try
        {
            using var doc = JsonDocument.Parse(GeminiClient.StripCodeFence(json));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string title = root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? (t.GetString() ?? "").Trim() : "";
            string caption = root.TryGetProperty("caption", out var c) && c.ValueKind == JsonValueKind.String ? (c.GetString() ?? "").Trim() : "";
            var tags = new List<string>();
            if (root.TryGetProperty("hashtags", out var h) && h.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in h.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.String) continue;
                    string tag = (el.GetString() ?? "").Trim().Replace(" ", "");
                    if (tag.Length == 0) continue;
                    if (!tag.StartsWith('#')) tag = "#" + tag;
                    if (!tags.Contains(tag, StringComparer.OrdinalIgnoreCase)) tags.Add(tag);
                }
            }
            return title.Length == 0 ? null : new ViralPostResult(title, caption, tags);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            RuntimeLog.Swallowed(ex);
            return null;
        }
    }

    public static ViralPostResult ParseJsonResponse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return CreateOfflineFallback();

        string cleanJson = json.Trim();
        if (cleanJson.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
            cleanJson = cleanJson[7..];
        else if (cleanJson.StartsWith("```", StringComparison.Ordinal))
            cleanJson = cleanJson[3..];
        if (cleanJson.EndsWith("```", StringComparison.Ordinal))
            cleanJson = cleanJson[..^3];
        cleanJson = cleanJson.Trim();

        using var doc = JsonDocument.Parse(cleanJson);
        var root = doc.RootElement;

        string title = "";
        if (root.TryGetProperty("title", out var tProp))
            title = tProp.GetString() ?? "";

        string caption = "";
        if (root.TryGetProperty("caption", out var cProp))
            caption = cProp.GetString() ?? "";

        var tags = new List<string>();
        if (root.TryGetProperty("hashtags", out var tagsProp) && tagsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in tagsProp.EnumerateArray())
            {
                string? s = el.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    s = s.Trim();
                    if (!s.StartsWith("#", StringComparison.Ordinal)) s = "#" + s;
                    tags.Add(s);
                }
            }
        }

        if (string.IsNullOrWhiteSpace(title)) title = "Bro thought he was safe... 💀";
        if (string.IsNullOrWhiteSpace(caption)) caption = "Wait until the end. Rate this play 1-10 in the comments 👇";
        if (tags.Count == 0) tags.AddRange(new[] { "#gaming", "#fyp", "#viral", "#clutch", "#shorts", "#gamersoftiktok" });

        return new ViralPostResult(title, caption, tags);
    }

    public static ViralPostResult CreateOfflineFallback()
    {
        return new ViralPostResult(
            Title: "Bro thought he was safe... 💀",
            Caption: "Wait until the very end. Rate this play 1-10 in the comments 👇",
            Hashtags: new[] { "#gaming", "#fyp", "#viral", "#clutch", "#shorts", "#gamersoftiktok" });
    }
}
