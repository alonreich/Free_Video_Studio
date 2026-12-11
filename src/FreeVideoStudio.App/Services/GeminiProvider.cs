using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.App.Services;

public sealed class GeminiProvider : IAiVisionProvider
{
    private readonly GeminiClient _client;

    public GeminiProvider(GeminiClient? client = null)
    {
        _client = client ?? GeminiClient.Shared;
    }

    public AiVendor Vendor => AiVendor.Google;

    public string DefaultModel => GeminiClient.DefaultModel;

    public Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct = default)
        => AiCliBridge.IsMarker(apiKey) ? AiCliBridge.ListModelsAsync(AiVendor.Google, ct) : _client.ListModelsAsync(apiKey, ct);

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
        if (AiCliBridge.IsMarker(apiKey)) return await AiCliBridge.GenerateJsonAsync(AiVendor.Google, model, prompt, images, video, jsonSchema, options, userLog, ct).ConfigureAwait(false);
        options ??= GeminiCallOptions.Tracking;
        using var calibration = AiThinkingCalibration.Use(reasoning, ReferenceEquals(_client, GeminiClient.Shared));
        string configured = GeminiClient.ResolveModel(model);
        string geminiSchema = AiJsonSchema.ToGeminiDialect(jsonSchema);

        string resolvedModel = AiVisionProviders.EffectiveModel(AiVendor.Google, configured, apiKey);
        try
        {
            return await GenerateWithFpsFallbackAsync(apiKey, resolvedModel, prompt, images, video, geminiSchema, reasoning, options, userLog, ct).ConfigureAwait(false);
        }
        catch (GeminiException ex) when (ex.Kind == GeminiErrorKind.ModelNotFound)
        {
            string? live = await AiVisionProviders.FindLiveReplacementAsync(this, apiKey, resolvedModel, userLog, ct).ConfigureAwait(false);
            if (live == null) throw;
            return await GenerateWithFpsFallbackAsync(apiKey, live, prompt, images, video, geminiSchema, reasoning, options, userLog, ct).ConfigureAwait(false);
        }
        catch (GeminiException ex) when (ex.Kind == GeminiErrorKind.Overloaded && BusyFallbackModel(resolvedModel) is { } lighter)
        {
            string line = $"Google's '{resolvedModel}' is too busy right now — trying the lighter '{lighter}' once for this request.";
            userLog?.Invoke(line);
            CoreLogger.Info("AI", line);
            return await GenerateWithFpsFallbackAsync(apiKey, lighter, prompt, images, video, geminiSchema, reasoning, options, userLog, ct).ConfigureAwait(false);
        }
    }

    internal const string BusyFallbackTag = "AIBUSYFALLBACK_01";
    internal static readonly string[] BusyFallbacks = { "gemini-3.6-flash", "gemini-3.5-flash-lite" };

    internal static string? BusyFallbackModel(string current)
    {
        foreach (string m in BusyFallbacks)
            if (!string.Equals(m, current?.Trim(), StringComparison.OrdinalIgnoreCase)
                && !AiVisionProviders.IsRetiredModel(AiVendor.Google, m)) return m;
        return null;
    }

    private async Task<string> GenerateWithFpsFallbackAsync(
        string apiKey, string model, string prompt, IReadOnlyList<AiImageInput> images, AiVideoInput? video,
        string jsonSchema, AiReasoningConfig? reasoning, GeminiCallOptions options, Action<string>? userLog, CancellationToken ct)
    {
        double? temperature = options.Temperature ?? (GeminiClient.PrefersDefaultTemperature(model) ? null : 0);
        bool includeFps = true;
        AiReasoningConfig? effectiveReasoning = AiReasoningPolicy.IsRejectedBy(AiVendor.Google, model) ? null : reasoning;
        for (int pass = 0; ; pass++)
        {
            byte[] requestBody = BuildGeminiRequestBody(prompt, images, video, jsonSchema, effectiveReasoning, includeFps, temperature, model);
            try
            {
                return await _client.GenerateAsync(apiKey, model, requestBody, options, userLog, ct).ConfigureAwait(false);
            }
            catch (GeminiException ex) when (pass < 2 && effectiveReasoning != null && AiAnswerGuard.IsReasoningRejection(ex))
            {
                AiReasoningPolicy.MarkRejected(AiVendor.Google, model);
                effectiveReasoning = null;
                CoreLogger.Info("GEMINI", $"Model '{model}' refused the thinking setting; retrying with its default.");
            }
            catch (GeminiException ex) when (pass < 2 && video is { AllowFpsFallback: true } && includeFps && AiAnswerGuard.IsFpsRejection(ex))
            {
                userLog?.Invoke($"Google Gemini ({model}) rejected custom FPS metadata — retrying clip with default sampling…");
                CoreLogger.Info("GEMINI", "Retrying generateContent without videoMetadata.fps...");
                includeFps = false;
            }
        }
    }

    internal static byte[] BuildGeminiRequestBody(
        string prompt,
        IReadOnlyList<AiImageInput> images,
        AiVideoInput? video,
        string jsonSchema,
        AiReasoningConfig? reasoning,
        bool includeVideoFps,
        double? temperature = null,
        string? model = null)
    {
        int estimatedSize = 4096 + prompt.Length * 2;
        if (video != null) estimatedSize += video.Data.Length * 4 / 3 + 128;
        foreach (var img in images) estimatedSize += img.Data.Length * 4 / 3 + 128;

        var buffer = new ArrayBufferWriter<byte>(estimatedSize);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();

            w.WriteStartArray("contents");
            w.WriteStartObject();
            w.WriteStartArray("parts");

            w.WriteStartObject();
            w.WriteString("text", prompt);
            w.WriteEndObject();

            if (video != null)
            {
                w.WriteStartObject();
                w.WriteStartObject("inlineData");
                w.WriteString("mimeType", video.MimeType);
                w.WriteBase64String("data", video.Data);
                w.WriteEndObject();

                if (includeVideoFps && video.Fps > 0)
                {
                    w.WriteStartObject("videoMetadata");
                    w.WriteNumber("fps", video.Fps);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }

            foreach (var img in images)
            {
                if (!string.IsNullOrEmpty(img.Label))
                {
                    w.WriteStartObject();
                    w.WriteString("text", img.Label);
                    w.WriteEndObject();
                }

                w.WriteStartObject();
                w.WriteStartObject("inlineData");
                w.WriteString("mimeType", img.MimeType);
                w.WriteBase64String("data", img.Data);
                w.WriteEndObject();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();

            w.WriteStartObject("generationConfig");
            if (temperature is double t) w.WriteNumber("temperature", Math.Clamp(t, 0, 2));
            w.WriteString("responseMimeType", "application/json");
            if (video?.MediaResolution is { Length: > 0 } mediaResolution) w.WriteString("mediaResolution", mediaResolution);

            if (!string.IsNullOrWhiteSpace(jsonSchema))
            {
                w.WritePropertyName("responseSchema");
                try
                {
                    using var schemaDoc = JsonDocument.Parse(jsonSchema);
                    schemaDoc.RootElement.WriteTo(w);
                }
                catch (JsonException ex)
                {
                    CoreLogger.Swallowed(ex);
                    w.WriteStartObject();
                    w.WriteString("type", "OBJECT");
                    w.WriteEndObject();
                }
            }

            if (reasoning != null)
            {
                if (reasoning.BudgetTokens.HasValue)
                {
                    w.WriteStartObject("thinkingConfig");
                    w.WriteNumber("thinkingBudget", reasoning.BudgetTokens.Value);
                    w.WriteEndObject();
                }
                else if (reasoning.Level == AiReasoningLevel.Off)
                {
                    w.WriteStartObject("thinkingConfig");
                    w.WriteNumber("thinkingBudget", 0);
                    w.WriteEndObject();
                }
                else if (reasoning.Level == AiReasoningLevel.Low)
                {
                    w.WriteStartObject("thinkingConfig");
                    if (GeminiClient.PrefersDefaultTemperature(model)) w.WriteString("thinkingLevel", "low");
                    else w.WriteNumber("thinkingBudget", 512);
                    w.WriteEndObject();
                }
            }

            w.WriteEndObject();

            w.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
