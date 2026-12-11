using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

public sealed class ClaudeProvider : IAiVisionProvider
{
    public const string DefaultModelName = "claude-sonnet-5-5";
    public const string BaseUrl = "https://api.anthropic.com/v1/";
    public const string MessagesEndpoint = BaseUrl + "messages";
    public const string ModelsEndpoint = BaseUrl + "models";
    public const string ApiVersion = "2023-06-01";
    public const string ApiKeyHeader = "x-api-key";
    public const string VersionHeader = "anthropic-version";

    private static readonly Regex SafeModelName = new("^[A-Za-z0-9._-]{1,64}$", RegexOptions.CultureInvariant);

    private static readonly Lazy<HttpClient> SharedHttp = new(() =>
    {
        var client = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FreeVideoStudio-Claude/1.0");
        return client;
    });

    private readonly HttpClient _http;
    private readonly AiKeyHealthStore _keyHealth;
    private readonly Action<string> _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public ClaudeProvider(HttpClient? httpClient = null, Action<string>? log = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _keyHealth = AiKeyHealth.For(httpClient);
        _http = httpClient ?? SharedHttp.Value;
        _log = log ?? (line => CoreLogger.Info("CLAUDE", line));
        _delay = delay ?? ((d, ct) => Task.Delay(d, ct));
    }

    public AiVendor Vendor => AiVendor.Anthropic;

    public string DefaultModel => DefaultModelName;

    public static string ResolveModel(string? configured)
    {
        string? m = configured?.Trim();
        return !string.IsNullOrEmpty(m) && SafeModelName.IsMatch(m) ? m : DefaultModelName;
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default)
    {
        if (AiCliBridge.IsMarker(apiKey)) return await AiCliBridge.ListModelsAsync(AiVendor.Anthropic, ct).ConfigureAwait(false);
        string key = apiKey?.Trim() ?? string.Empty;
        if (key.Length == 0)
            throw new AiProviderException(Vendor, AiProviderErrorKind.InvalidKey, "Enter your Anthropic API key first.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));
        string body;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ModelsEndpoint + "?limit=100");
            request.Headers.TryAddWithoutValidation(ApiKeyHeader, key);
            request.Headers.TryAddWithoutValidation(VersionHeader, ApiVersion);
            using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
            body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw _keyHealth.Observe(Classify((int)response.StatusCode, body, key, "models", AiHttpHelper.ParseRetryAfter(response)), key);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new AiProviderException(Vendor, AiProviderErrorKind.Timeout, "Anthropic did not answer in time. Try again.", ex.GetType().Name);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderException(Vendor, AiProviderErrorKind.Network, "Could not reach Anthropic servers.", GeminiClient.Redact(ex.Message, key));
        }

        return ParseModelList(body);
    }

    internal static IReadOnlyList<string> ParseModelList(string? body)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(body)) return names;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array) return names;
            foreach (JsonElement m in data.EnumerateArray())
            {
                if (m.TryGetProperty("id", out JsonElement id) && id.ValueKind == JsonValueKind.String)
                {
                    string name = id.GetString() ?? "";
                    if (name.StartsWith("claude", StringComparison.OrdinalIgnoreCase) && SafeModelName.IsMatch(name))
                    {
                        names.Add(name);
                    }
                }
            }
        }
        catch (JsonException ex)
        {
            CoreLogger.Swallowed(ex);
        }
        names.Sort(CompareClaudeModelsNewestFirst);
        return names;
    }

    private static int CompareClaudeModelsNewestFirst(string a, string b)
    {
        var ka = ParseClaudeSortKey(a);
        var kb = ParseClaudeSortKey(b);
        int c = kb.VersionScore.CompareTo(ka.VersionScore);
        if (c != 0) return c;
        c = kb.FamilyRank.CompareTo(ka.FamilyRank);
        if (c != 0) return c;
        c = kb.DateStamp.CompareTo(ka.DateStamp);
        if (c != 0) return c;
        return string.CompareOrdinal(a, b);
    }

    private static (double VersionScore, int FamilyRank, int DateStamp) ParseClaudeSortKey(string name)
    {
        double version = 0;
        Match mFamilyFirst = Regex.Match(name, @"^claude-(?:opus|sonnet|haiku)-(\d{1,2})(?:[.-](\d{1,2})(?!\d))?", RegexOptions.IgnoreCase);
        Match mVerFirst = Regex.Match(name, @"^claude-(\d{1,2})(?:[.-](\d{1,2})(?!\d))?", RegexOptions.IgnoreCase);
        Match m = mFamilyFirst.Success ? mFamilyFirst : mVerFirst;
        if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int major))
        {
            int minor = m.Groups[2].Success && int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mn) ? mn : 0;
            version = major + minor / 100.0;
        }
        int familyRank = name.Contains("sonnet", StringComparison.OrdinalIgnoreCase) ? 3
            : name.Contains("opus", StringComparison.OrdinalIgnoreCase) ? 2
            : name.Contains("haiku", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        Match d = Regex.Match(name, @"-(\d{8})$");
        int dateStamp = d.Success && int.TryParse(d.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int dt) ? dt : 99999999;
        return (version, familyRank, dateStamp);
    }

    public async Task<string> GenerateJsonAsync(
        string apiKey,
        string model,
        string prompt,
        IReadOnlyList<AiImageInput> images,
        AiVideoInput? video,
        string jsonSchema,
        AiReasoningConfig? reasoning = null,
        GeminiCallOptions? options = null,
        Action<string>? userLog = null,
        CancellationToken ct = default)
    {
        if (AiCliBridge.IsMarker(apiKey)) return await AiCliBridge.GenerateJsonAsync(AiVendor.Anthropic, model, prompt, images, video, jsonSchema, options, userLog, ct).ConfigureAwait(false);
        string key = apiKey?.Trim() ?? string.Empty;
        if (key.Length == 0)
            throw new AiProviderException(Vendor, AiProviderErrorKind.InvalidKey, "No Anthropic API key is configured. Add one in Settings › AI.");
        _keyHealth.ThrowIfBlocked(Vendor, key);

        options ??= GeminiCallOptions.Tracking;
        string resolvedModel = AiVisionProviders.EffectiveModel(Vendor, ResolveModel(model), key);

        if (reasoning != null && AiReasoningPolicy.IsRejectedBy(Vendor, resolvedModel)) reasoning = null;
        AiJsonSchema.Translated schema = AiJsonSchema.Translate(jsonSchema, strict: false);
        byte[] requestBody = BuildClaudeRequestBody(resolvedModel, prompt, images, video, schema.Schema, reasoning);
        bool fallbackTried = false;
        bool jsonRetried = false;
        bool reasoningDropped = false;

        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string responseBody = await AiHttpHelper.SendWithProgressAsync(
                    "Anthropic Claude", resolvedModel, requestBody.Length, attempt, options.MaxRetries, options.Timeout, userLog,
                    () => PostOnceAsync(MessagesEndpoint, key, resolvedModel, requestBody, options.Timeout, userLog, ct),
                    ct).ConfigureAwait(false);
                if (AiAnswerGuard.IsTruncated(Vendor, responseBody))
                {
                    RuntimeLog.Fail("CLAUDE_PARSE", AiDiagnostics.Tag + GeminiClient.Redact($"Model '{resolvedModel}' answer cut off at its length limit. Raw response: {GeminiClient.Truncate(responseBody, 1200)}", key));
                    throw AiAnswerGuard.Truncated(Vendor, AiAnswerGuard.StopReason(Vendor, responseBody));
                }
                if (AiAnswerGuard.IsRefusal(Vendor, responseBody))
                {
                    RuntimeLog.Fail("CLAUDE_PARSE", AiDiagnostics.Tag + GeminiClient.Redact($"Model '{resolvedModel}' declined to answer. Raw response: {GeminiClient.Truncate(responseBody, 1200)}", key));
                    throw AiAnswerGuard.Refused(Vendor, "Anthropic", AiAnswerGuard.StopReason(Vendor, responseBody));
                }
                if (TryExtractToolResult(responseBody, out string result, out string? error))
                {
                    if (string.IsNullOrWhiteSpace(jsonSchema)) return result;
                    string normalized = AiJsonSchema.Normalize(result, schema.Wrapped);
                    if (AiAnswerGuard.IsReadableJson(normalized)) return normalized;
                    RuntimeLog.Fail("CLAUDE_PARSE", AiDiagnostics.Tag + GeminiClient.Redact($"Model '{resolvedModel}' answer is not readable JSON. Raw answer: {GeminiClient.Truncate(result, 1200)}", key));
                    if (!jsonRetried)
                    {
                        jsonRetried = true;
                        userLog?.Invoke($"Anthropic ({resolvedModel}) sent an answer that could not be read — asking once more…");
                        attempt--;
                        continue;
                    }
                    throw AiAnswerGuard.UnreadableTwice(Vendor, "Anthropic");
                }

                RuntimeLog.Fail("CLAUDE_PARSE", AiDiagnostics.Tag + GeminiClient.Redact(
                    $"Model '{resolvedModel}' parse failure ({error}). Prompt snippet: {GeminiClient.Truncate(prompt, 240)} | Raw response: {GeminiClient.Truncate(responseBody, 1200)}", key));
                throw new AiProviderException(Vendor, AiProviderErrorKind.MalformedResponse,
                    "Anthropic answer could not be parsed.", GeminiClient.Redact(error, key));
            }
            catch (AiProviderException ex) when (!reasoningDropped && reasoning != null && AiAnswerGuard.IsReasoningRejection(ex))
            {
                reasoningDropped = true;
                AiReasoningPolicy.MarkRejected(Vendor, resolvedModel);
                reasoning = null;
                requestBody = BuildClaudeRequestBody(resolvedModel, prompt, images, video, schema.Schema, reasoning);
                attempt--;
            }
            catch (AiProviderException ex) when (ex.Kind == AiProviderErrorKind.ModelNotFound && !fallbackTried)
            {
                fallbackTried = true;
                string? live = await AiVisionProviders.FindLiveReplacementAsync(this, key, resolvedModel, userLog, ct).ConfigureAwait(false);
                if (live == null) throw;
                resolvedModel = live;
                requestBody = BuildClaudeRequestBody(resolvedModel, prompt, images, video, schema.Schema, reasoning);
                attempt = -1;
            }
            catch (AiProviderException ex) when (ex.IsTransient && attempt < options.MaxRetries)
            {
                TimeSpan wait = ex.RetryAfter ?? TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt + 1)));
                if (wait > options.MaxRetryDelay)
                {
                    userLog?.Invoke($"Anthropic ask-back wait ({wait.TotalSeconds:0}s) exceeds retry ceiling ({options.MaxRetryDelay.TotalSeconds:0}s) — stopping.");
                    _log($"Claude {ex.Kind}: suggested wait {wait.TotalSeconds:0}s exceeds ceiling — aborting retry.");
                    throw;
                }
                string line = $"[Claude retry {attempt + 1}/{options.MaxRetries}] {ex.Message} Retrying in {wait.TotalSeconds:0}s…";
                userLog?.Invoke(line);
                _log(GeminiClient.Redact($"{line} ({ex.Detail})", key));
                await _delay(wait, ct).ConfigureAwait(false);
            }
            catch (AiProviderException ex)
            {
                RuntimeLog.Fail("CLAUDE_API", AiDiagnostics.Tag + GeminiClient.Redact($"{ex.Kind}: {ex.Message} {ex.Detail}", key));
                throw;
            }
        }
    }

    private async Task<string> PostOnceAsync(string url, string key, string model, byte[] requestBody, TimeSpan timeout, Action<string>? userLog, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        AiUsageMeter.RequestStarted(Vendor, key);
        string diagnosticId = AiDiagnostics.Start("Anthropic", model, requestBody, key);
        var attemptClock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.TryAddWithoutValidation(ApiKeyHeader, key);
            request.Headers.TryAddWithoutValidation(VersionHeader, ApiVersion);
            request.Content = new ByteArrayContent(requestBody);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            AiDiagnostics.Write(diagnosticId, $"HTTP {(int)response.StatusCode} response={body}", key);
            AiDiagnostics.End(diagnosticId, $"HTTP {(int)response.StatusCode}", attemptClock.Elapsed, key);
            if (response.IsSuccessStatusCode)
            {
                var (inTok, outTok, thinkTok) = AiUsageMeter.ParseClaudeUsage(body);
                AiUsageMeter.Record(Vendor, model, inTok, outTok, thinkTok, AiUsageMeter.ParseClaudeLimits(response), key);
                long totalTok = inTok + outTok + thinkTok;
                if (totalTok > 0)
                    userLog?.Invoke($"Anthropic Claude ({model}): {totalTok:N0} tokens ({inTok:N0} in + {outTok:N0} out).");
                return body;
            }

            TimeSpan? retryAfter = AiHttpHelper.ParseRetryAfter(response);
            throw _keyHealth.Observe(Classify((int)response.StatusCode, body, key, model, retryAfter), key);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            AiDiagnostics.End(diagnosticId, "cancelled by the user", attemptClock.Elapsed, key);
            throw;
        }
        catch (OperationCanceledException ex)
        {
            AiDiagnostics.End(diagnosticId, "kind=Timeout", attemptClock.Elapsed, key);
            throw new AiProviderException(Vendor, AiProviderErrorKind.Timeout,
                $"Anthropic did not answer within {timeout.TotalSeconds:0} seconds. Check your connection and try again.",
                ex.GetType().Name);
        }
        catch (HttpRequestException ex)
        {
            AiDiagnostics.End(diagnosticId, "kind=Network", attemptClock.Elapsed, key);
            throw new AiProviderException(Vendor, AiProviderErrorKind.Network,
                "Could not reach Anthropic servers. Check your internet connection and try again.",
                GeminiClient.Redact($"{ex.GetType().Name}: {ex.Message}", key));
        }
    }

    internal static byte[] BuildClaudeRequestBody(
        string model,
        string prompt,
        IReadOnlyList<AiImageInput> images,
        AiVideoInput? video,
        string jsonSchema,
        AiReasoningConfig? reasoning,
        double? temperature = null)
    {
        int estimatedSize = 4096 + prompt.Length * 2;
        foreach (var img in images) estimatedSize += img.Data.Length * 4 / 3 + 128;

        int budget = reasoning?.BudgetTokens ?? (reasoning?.Level == AiReasoningLevel.High ? 4096 : (reasoning?.Level == AiReasoningLevel.Medium ? 2048 : 0));
        bool enableThinking = budget > 0 && reasoning?.Level != AiReasoningLevel.Off;
        int maxTokens = enableThinking ? Math.Max(8192, budget + 4096) : 8192;

        var buffer = new ArrayBufferWriter<byte>(estimatedSize);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("model", model);
            w.WriteNumber("max_tokens", maxTokens);

            if (enableThinking)
            {
                w.WriteStartObject("thinking");
                w.WriteString("type", "enabled");
                w.WriteNumber("budget_tokens", Math.Max(1024, budget));
                w.WriteEndObject();
            }
            _ = temperature;

            if (!string.IsNullOrWhiteSpace(jsonSchema))
            {
                w.WriteStartArray("tools");
                w.WriteStartObject();
                w.WriteString("name", "submit_result");
                w.WriteString("description", "Submit structured analysis result matching schema");
                w.WritePropertyName("input_schema");
                try
                {
                    using var schemaDoc = JsonDocument.Parse(jsonSchema);
                    schemaDoc.RootElement.WriteTo(w);
                }
                catch (JsonException ex)
                {
                    CoreLogger.Swallowed(ex);
                    w.WriteStartObject();
                    w.WriteString("type", "object");
                    w.WriteEndObject();
                }
                w.WriteEndObject();
                w.WriteEndArray();

                w.WriteStartObject("tool_choice");
                w.WriteString("type", "auto");
                w.WriteEndObject();
            }

            w.WriteStartArray("messages");
            w.WriteStartObject();
            w.WriteString("role", "user");
            w.WriteStartArray("content");

            foreach (var img in images)
            {
                if (!string.IsNullOrEmpty(img.Label))
                {
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", img.Label);
                    w.WriteEndObject();
                }

                w.WriteStartObject();
                w.WriteString("type", "image");
                w.WriteStartObject("source");
                w.WriteString("type", "base64");
                w.WriteString("media_type", img.MimeType);
                w.WriteBase64String("data", img.Data);
                w.WriteEndObject();
                w.WriteEndObject();
            }

            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", !string.IsNullOrWhiteSpace(jsonSchema)
                ? prompt + "\n\nSubmit your answer by calling the submit_result tool."
                : prompt);
            w.WriteEndObject();

            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();

            w.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    internal static bool TryExtractToolResult(string responseJson, out string result, out string? error)
    {
        result = string.Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(responseJson)) { error = "empty response body"; return false; }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(responseJson);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("content", out JsonElement content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement block in content.EnumerateArray())
                {
                    if (block.TryGetProperty("type", out JsonElement type) && type.GetString() == "tool_use")
                    {
                        if (block.TryGetProperty("input", out JsonElement input))
                        {
                            result = input.GetRawText();
                            return true;
                        }
                    }
                }

                foreach (JsonElement block in content.EnumerateArray())
                {
                    if (block.TryGetProperty("type", out JsonElement type) && type.GetString() == "text")
                    {
                        if (block.TryGetProperty("text", out JsonElement txt))
                        {
                            result = GeminiClient.StripCodeFence(txt.GetString());
                            return true;
                        }
                    }
                }
            }

            error = "no tool_use or text content in Claude response";
            return false;
        }
        catch (JsonException ex)
        {
            CoreLogger.Swallowed(ex);
            error = "response is not valid JSON";
            return false;
        }
    }

    public static AiProviderException Classify(int status, string? body, string? apiKey, string model, TimeSpan? retryAfterHeader = null)
    {
        string anthropicType = string.Empty, anthropicMsg = string.Empty;
        try
        {
            if (!string.IsNullOrWhiteSpace(body))
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out JsonElement err) && err.ValueKind == JsonValueKind.Object)
                {
                    if (err.TryGetProperty("type", out JsonElement t) && t.ValueKind == JsonValueKind.String) anthropicType = t.GetString() ?? "";
                    if (err.TryGetProperty("message", out JsonElement m) && m.ValueKind == JsonValueKind.String) anthropicMsg = m.GetString() ?? "";
                }
            }
        }
        catch (JsonException ex)
        {
            CoreLogger.Swallowed(ex);
        }

        string safeMsg = GeminiClient.Truncate(GeminiClient.Redact(anthropicMsg, apiKey), 300);
        string detail = GeminiClient.Truncate(GeminiClient.Redact($"HTTP {status} {anthropicType}: {anthropicMsg}", apiKey), 600);

        if (status == 401 || anthropicType == "authentication_error")
        {
            return new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.InvalidKey,
                "Anthropic rejected your API key. Check it in Settings or create a new key in the Anthropic Console.",
                detail, status);
        }

        if (status is 400 or 402 or 403 && AiAnswerGuard.LooksLikeBilling(anthropicType, anthropicMsg))
        {
            return new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.QuotaExhausted,
                "Your Anthropic account has no credit left. Add credit at console.anthropic.com (Billing), then try again.",
                detail, status);
        }

        if (status is 400 or 403 && AiAnswerGuard.LooksLikeRegion(anthropicType, anthropicMsg))
            return new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.PermissionDenied,
                "Anthropic's AI service is not available in your country. Choose Google or OpenAI in Settings › AI.",
                detail, status) { Problem = AiAccountProblem.RegionNotSupported };

        switch (status)
        {
            case 403:
                return new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.PermissionDenied,
                    $"Your Anthropic API key is not permitted to use '{model}'.", detail, status) { Problem = AiAccountProblem.ModelNotAllowed };
            case 404:
                return new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.ModelNotFound,
                    $"The AI model '{model}' is not available on Anthropic (it may have been retired). Choose another model in Settings › AI.", detail, status);
            case 429:
                int waitSec = (int)Math.Ceiling((retryAfterHeader ?? TimeSpan.FromSeconds(30)).TotalSeconds);
                return new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.RateLimited,
                    $"Anthropic rate limit reached. Wait about {waitSec} seconds.", detail, status, retryAfterHeader);
            case 529:
            case 500 or 502 or 503 or 504:
                return new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.Overloaded,
                    "Anthropic servers are busy right now. Please try again in a moment.", detail, status, retryAfterHeader);
            case 400:
                return new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.BadRequest,
                    safeMsg.Length > 0 ? $"Anthropic refused the request: {safeMsg}" : "Anthropic refused the request.",
                    detail, status);
            default:
                return new AiProviderException(AiVendor.Anthropic, AiProviderErrorKind.BadRequest,
                    $"Anthropic error (HTTP {status}).{(safeMsg.Length > 0 ? " " + safeMsg : "")}", detail, status);
        }
    }
}
