using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace SafePermit.Web.Ai;

/// <summary>
/// Shared plumbing of the hosted-provider adapters: fixed vendor host (no configurable URL, so no request can be redirected elsewhere), per-attempt cancellation, bounded
/// retries with back-off for transient failures only, a response size cap, and vendor-neutral error mapping. Nothing here logs, returns or stores the API key, the prompt
/// or the model's text; failures carry the HTTP status and the vendor's short error type only. An adapter returns raw text: validation is not its job and nothing it
/// returns has any effect until <see cref="AiOutputValidator"/> has accepted it.
/// </summary>
public abstract partial class HttpAiProvider : IAiProvider
{
    protected const int MaxBodyBytes = 256 * 1024;
    protected static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly HttpClient _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Random _random;
    protected AiOptions Options { get; }
    protected ProviderCredentials Settings { get; }

    protected HttpAiProvider(HttpClient http, AiOptions options, ProviderCredentials settings, string evidenceLevel = "LIVE", Func<TimeSpan, CancellationToken, Task>? delay = null, Random? random = null)
    {
        _http = http; Options = options; Settings = settings; EvidenceLevel = evidenceLevel;
        _delay = delay ?? ((span, token) => Task.Delay(span, token));
        _random = random ?? Random.Shared;
    }

    public abstract string Name { get; }
    public string EvidenceLevel { get; }
    public virtual bool IsOperational => !string.IsNullOrWhiteSpace(Settings.ApiKey) && !string.IsNullOrWhiteSpace(Settings.Model);

    protected abstract HttpRequestMessage BuildRequest(AiProviderRequest request);
    protected abstract Answer Parse(JsonElement root);
    protected abstract string? ErrorType(JsonElement root);
    protected sealed record Answer(string RawJson, int? InputTokens, int? OutputTokens, string? Model);

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,50}$")] private static partial Regex SafeToken();

    public async Task<AiProviderResponse> CompleteAsync(AiProviderRequest request, CancellationToken cancel)
    {
        if (!IsOperational) throw new AiProviderException(AiFailureKind.Disabled, $"{Name} is not configured.");
        var attempts = Math.Clamp(Options.MaxRetries, 0, 5) + 1;
        for (var attempt = 1; ; attempt++)
        {
            TimeSpan wait;
            try
            {
                using var message = BuildRequest(request);
                using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);
                var (body, tooLarge) = await ReadBodyAsync(response, cancel);
                if (tooLarge) throw new AiProviderException(AiFailureKind.InvalidResponse, $"{Name} answered with an oversized body.");
                var root = TryParse(body, out var doc) ? doc!.RootElement : default;
                try
                {
                    if (response.IsSuccessStatusCode)
                    {
                        if (doc is null) throw new AiProviderException(AiFailureKind.InvalidResponse, $"{Name} answered with a body that is not JSON.");
                        var answer = Parse(root);
                        return new AiProviderResponse(Name, answer.Model ?? Settings.Model!, answer.RawJson, answer.InputTokens, answer.OutputTokens);
                    }
                    var (kind, retryable) = Classify(response.StatusCode);
                    var type = doc is not null && root.ValueKind == JsonValueKind.Object ? ErrorType(root) : null;
                    var failure = new AiProviderException(kind, $"{Name} answered HTTP {(int)response.StatusCode}" + (type is not null && SafeToken().IsMatch(type) ? $" ({type})" : ""));
                    if (!retryable || attempt >= attempts) throw failure;
                    wait = RetryDelay(response.Headers.RetryAfter, attempt);
                }
                finally { doc?.Dispose(); }
            }
            catch (HttpRequestException)
            {
                if (attempt >= attempts) throw new AiProviderException(AiFailureKind.Transport, $"{Name} could not be reached.");
                wait = RetryDelay(null, attempt);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                if (attempt >= attempts) throw new AiProviderException(AiFailureKind.Timeout, $"{Name} did not answer in time.");
                wait = RetryDelay(null, attempt);
            }
            await _delay(wait, cancel);
        }
    }

    private static (AiFailureKind Kind, bool Retryable) Classify(HttpStatusCode status) => (int)status switch
    {
        401 or 403 => (AiFailureKind.Authentication, false),
        400 or 404 or 413 or 422 => (AiFailureKind.BadRequest, false),
        429 => (AiFailureKind.RateLimited, true),
        408 => (AiFailureKind.Timeout, true),
        500 or 502 or 503 or 504 or 529 => (AiFailureKind.Transport, true),
        _ => (AiFailureKind.Refused, false),
    };

    private TimeSpan RetryDelay(RetryConditionHeaderValue? retryAfter, int attempt)
    {
        var cap = TimeSpan.FromMilliseconds(Math.Clamp(Options.MaxRetryDelayMs, 0, 60_000));
        TimeSpan? asked = retryAfter?.Delta ?? (retryAfter?.Date is { } at ? at - DateTimeOffset.UtcNow : null);
        if (asked is { } a && a > TimeSpan.Zero) return a < cap ? a : cap;
        var baseMs = Math.Clamp(Options.RetryBaseDelayMs, 0, 10_000);
        var ms = Math.Min(cap.TotalMilliseconds, baseMs * Math.Pow(2, attempt - 1)) + _random.Next(0, Math.Max(1, baseMs / 2));
        return TimeSpan.FromMilliseconds(Math.Min(ms, cap.TotalMilliseconds));
    }

    private static async Task<(string Body, bool TooLarge)> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024]; int read;
        while ((read = await stream.ReadAsync(chunk, cancel)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBodyBytes) return ("", true);
        }
        return (Encoding.UTF8.GetString(buffer.ToArray()), false);
    }

    private static bool TryParse(string body, out JsonDocument? doc)
    {
        try { doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 }); return true; }
        catch (JsonException) { doc = null; return false; }
    }

    /// <summary>The one message every adapter sends as the user turn: the language, the approved library excerpt and, under "untrustedInput", the user's text as data.</summary>
    protected static string UserMessage(AiProviderRequest r) => new JsonObject
    {
        ["language"] = r.Language,
        ["library"] = JsonNode.Parse(r.LibraryJson),
        ["untrustedInput"] = JsonNode.Parse(r.UntrustedInputJson),
    }.ToJsonString(Compact);

    protected static JsonNode Schema() => JsonNode.Parse(AiPrompt.JsonSchema)!;
    protected static int? Int(JsonElement parent, string name) => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v) ? v : null;
    protected static string? Text(JsonElement parent, string name) => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    protected static JsonElement Prop(JsonElement parent, string name) => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var p) ? p : default;
    protected AiProviderException Invalid(string what) => new(AiFailureKind.InvalidResponse, $"{Name} answered with an unexpected shape ({what}).");
    protected HttpRequestMessage Post(string url, object body, params (string Name, string Value)[] headers)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(JsonSerializer.Serialize(body, Compact), Encoding.UTF8, "application/json") };
        foreach (var (n, v) in headers) message.Headers.TryAddWithoutValidation(n, v);
        return message;
    }
}

/// <summary>OpenAI Chat Completions with strict JSON-schema structured output. Not yet exercised against the live service (see docs/ai/PROVIDERS.md).</summary>
public sealed class OpenAiProvider(HttpClient http, AiOptions options, string evidenceLevel = "LIVE", Func<TimeSpan, CancellationToken, Task>? delay = null, Random? random = null)
    : HttpAiProvider(http, options, options.OpenAI, evidenceLevel, delay, random)
{
    public const string Endpoint = "https://api.openai.com/v1/chat/completions";
    public override string Name => "openai";

    protected override HttpRequestMessage BuildRequest(AiProviderRequest r) => Post(Endpoint, new JsonObject
    {
        ["model"] = Settings.Model,
        ["max_completion_tokens"] = Options.MaxOutputTokens,
        ["store"] = false,
        ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = r.SystemPrompt }, new JsonObject { ["role"] = "user", ["content"] = UserMessage(r) }),
        ["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "safepermit_hazard_suggestions", ["strict"] = true, ["schema"] = Schema() } },
    }, ("Authorization", "Bearer " + Settings.ApiKey));

    protected override Answer Parse(JsonElement root)
    {
        var choices = Prop(root, "choices");
        if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0) throw Invalid("no choices");
        var choice = choices[0];
        var message = Prop(choice, "message");
        if (!string.IsNullOrWhiteSpace(Text(message, "refusal"))) throw new AiProviderException(AiFailureKind.ContentBlocked, "openai refused to answer.");
        switch (Text(choice, "finish_reason"))
        {
            case "content_filter": throw new AiProviderException(AiFailureKind.ContentBlocked, "openai filtered the answer.");
            case "length": throw Invalid("answer cut off");
        }
        var content = Text(message, "content");
        if (string.IsNullOrWhiteSpace(content)) throw Invalid("no content");
        var usage = Prop(root, "usage");
        return new Answer(content, Int(usage, "prompt_tokens"), Int(usage, "completion_tokens"), Text(root, "model"));
    }

    protected override string? ErrorType(JsonElement root) => Text(Prop(root, "error"), "type") ?? Text(Prop(root, "error"), "code");
}

/// <summary>Anthropic Messages API with a single (optionally strict) tool whose input is the answer. Not yet exercised against the live service (see docs/ai/PROVIDERS.md).</summary>
public sealed class AnthropicProvider(HttpClient http, AiOptions options, string evidenceLevel = "LIVE", Func<TimeSpan, CancellationToken, Task>? delay = null, Random? random = null)
    : HttpAiProvider(http, options, options.Anthropic, evidenceLevel, delay, random)
{
    public const string Endpoint = "https://api.anthropic.com/v1/messages";
    public const string ToolName = "submit_hazard_suggestions";
    public override string Name => "anthropic";

    protected override HttpRequestMessage BuildRequest(AiProviderRequest r)
    {
        var tool = new JsonObject { ["name"] = ToolName, ["description"] = "Submit the proposed hazards and controls for human review. This does not approve or change anything.", ["input_schema"] = Schema() };
        if (Settings.StrictTool != false) tool["strict"] = true;
        var forced = string.Equals(Settings.ToolChoice, "tool", StringComparison.OrdinalIgnoreCase);
        return Post(Endpoint, new JsonObject
        {
            ["model"] = Settings.Model,
            ["max_tokens"] = Options.MaxOutputTokens,
            ["system"] = r.SystemPrompt,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = UserMessage(r) }),
            ["tools"] = new JsonArray(tool),
            ["tool_choice"] = forced ? new JsonObject { ["type"] = "tool", ["name"] = ToolName } : new JsonObject { ["type"] = "auto" },
        }, ("x-api-key", Settings.ApiKey!), ("anthropic-version", "2023-06-01"));
    }

    protected override Answer Parse(JsonElement root)
    {
        switch (Text(root, "stop_reason"))
        {
            case "refusal": throw new AiProviderException(AiFailureKind.ContentBlocked, "anthropic refused to answer.");
            case "max_tokens": throw Invalid("answer cut off");
        }
        var blocks = Prop(root, "content");
        if (blocks.ValueKind != JsonValueKind.Array) throw Invalid("no content");
        string? raw = null; var text = new StringBuilder();
        foreach (var block in blocks.EnumerateArray())
        {
            var type = Text(block, "type");
            if (type == "tool_use" && Text(block, "name") == ToolName && Prop(block, "input") is { ValueKind: JsonValueKind.Object } input) raw = input.GetRawText();
            else if (type == "text" && Text(block, "text") is { } t) text.Append(t);
        }
        raw ??= text.Length > 0 ? text.ToString() : null; // a model that answers in plain JSON text is still validated like everything else
        if (raw is null) throw Invalid("no tool result");
        var usage = Prop(root, "usage");
        return new Answer(raw, Int(usage, "input_tokens"), Int(usage, "output_tokens"), Text(root, "model"));
    }

    protected override string? ErrorType(JsonElement root) => Text(Prop(root, "error"), "type");
}

/// <summary>Google Gemini generateContent with a JSON response schema. Not yet exercised against the live service (see docs/ai/PROVIDERS.md).</summary>
public sealed partial class GeminiProvider(HttpClient http, AiOptions options, string evidenceLevel = "LIVE", Func<TimeSpan, CancellationToken, Task>? delay = null, Random? random = null)
    : HttpAiProvider(http, options, options.Gemini, evidenceLevel, delay, random)
{
    public const string Host = "https://generativelanguage.googleapis.com/v1beta/models/";
    public override string Name => "gemini";
    [GeneratedRegex("^[A-Za-z0-9._-]{1,80}$")] private static partial Regex ModelName();
    public override bool IsOperational => base.IsOperational && ModelName().IsMatch(Settings.Model!); // the model name is part of the URL path, so it must be a plain token

    protected override HttpRequestMessage BuildRequest(AiProviderRequest r)
    {
        var field = string.Equals(Settings.SchemaField, "responseSchema", StringComparison.OrdinalIgnoreCase) ? "responseSchema" : "responseJsonSchema";
        return Post(Host + Settings.Model + ":generateContent", new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = r.SystemPrompt }) },
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = new JsonArray(new JsonObject { ["text"] = UserMessage(r) }) }),
            ["generationConfig"] = new JsonObject { ["responseMimeType"] = "application/json", [field] = Schema(), ["maxOutputTokens"] = Options.MaxOutputTokens },
        }, ("x-goog-api-key", Settings.ApiKey!));
    }

    protected override Answer Parse(JsonElement root)
    {
        if (!string.IsNullOrEmpty(Text(Prop(root, "promptFeedback"), "blockReason"))) throw new AiProviderException(AiFailureKind.ContentBlocked, "gemini blocked the request.");
        var candidates = Prop(root, "candidates");
        if (candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() == 0) throw Invalid("no candidates");
        var candidate = candidates[0];
        switch (Text(candidate, "finishReason"))
        {
            case "SAFETY" or "RECITATION" or "BLOCKLIST" or "PROHIBITED_CONTENT" or "SPII": throw new AiProviderException(AiFailureKind.ContentBlocked, "gemini blocked the answer.");
            case "MAX_TOKENS": throw Invalid("answer cut off");
        }
        var parts = Prop(Prop(candidate, "content"), "parts");
        if (parts.ValueKind != JsonValueKind.Array) throw Invalid("no parts");
        var text = new StringBuilder();
        foreach (var part in parts.EnumerateArray()) if (Text(part, "text") is { } t) text.Append(t);
        if (text.Length == 0) throw Invalid("no text");
        var usage = Prop(root, "usageMetadata");
        return new Answer(text.ToString(), Int(usage, "promptTokenCount"), Int(usage, "candidatesTokenCount"), Text(root, "modelVersion"));
    }

    protected override string? ErrorType(JsonElement root) => Text(Prop(root, "error"), "status");
}

/// <summary>Daily request and cost ceilings for the whole installation (in memory, UTC day). Cost is an estimate from the operator's own prices and the token counts the provider reports.</summary>
public sealed class AiUsageMeter(IOptions<AiOptions>? options = null, TimeProvider? clock = null)
{
    private readonly object _gate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DateOnly _day;
    private int _requests;
    private decimal _cost;
    private AiOptions Options => options?.Value ?? new AiOptions();

    private void Roll() { var today = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime); if (today != _day) { _day = today; _requests = 0; _cost = 0; } }

    /// <summary>Counts a request against today's ceilings; false means today's allowance is used up.</summary>
    public bool TryReserve()
    {
        lock (_gate)
        {
            Roll();
            if (Options.MaxRequestsPerDay > 0 && _requests >= Options.MaxRequestsPerDay) return false;
            if (Options.DailyBudgetUsd > 0 && _cost >= Options.DailyBudgetUsd) return false;
            _requests++;
            return true;
        }
    }

    /// <summary>Adds the estimated cost of one answer and returns it (null when the provider reported no tokens or no price is configured).</summary>
    public decimal? Record(string provider, int? inputTokens, int? outputTokens)
    {
        var price = provider switch { "openai" => Options.OpenAI, "anthropic" => Options.Anthropic, "gemini" => Options.Gemini, _ => null };
        if (price?.InputPerMillion is not { } pin || price.OutputPerMillion is not { } pout || inputTokens is null || outputTokens is null) return null;
        var cost = (inputTokens.Value * pin + outputTokens.Value * pout) / 1_000_000m;
        lock (_gate) { Roll(); _cost += cost; }
        return cost;
    }

    public (int Requests, decimal CostUsd) Today() { lock (_gate) { Roll(); return (_requests, _cost); } }
}
