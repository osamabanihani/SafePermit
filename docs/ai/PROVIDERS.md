# AI providers — adapters, configuration and what is still unverified

Three hosted-provider adapters exist: `OpenAiProvider`, `AnthropicProvider`, `GeminiProvider` (`src/SafePermit.Web/Ai/AiAdapters.cs`), all implementing `IAiProvider`. **No real request has ever been sent by this code.** They are tested offline against a fake HTTP handler replaying *synthetic* fixtures (see `tests/SafePermit.Web.Tests/Fixtures/ai/README.md`). A fourth name, `selfhosted`, is reserved and has no adapter. AI stays off in the UI and on the server unless every switch in [AI-FOUNDATION.md](AI-FOUNDATION.md) is set; the adapters add nothing to that.

## What every adapter does

| Requirement | Implementation |
|---|---|
| Server-side only, credentials never in the browser | the key is read from server configuration (`Ai:<Vendor>:ApiKey`, in practice an environment variable `Ai__OpenAI__ApiKey` etc. or a secret store); no key exists in any script or file; sent only in a request header; never in a URL, body, log, audit row, error message or response (tests assert this for each vendor) |
| Fixed destinations | each adapter has a constant `https` vendor URL; there is no URL setting, so configuration cannot redirect a request; the Gemini model name must be a plain token because it is part of the URL path |
| Structured output | OpenAI: `response_format` strict JSON schema; Anthropic: one (optionally strict) tool whose input is the answer, `tool_choice` auto by default (newer models reject a forced tool); Gemini: `responseMimeType` JSON plus `responseJsonSchema` (or `responseSchema`). The same schema (`AiPrompt.JsonSchema`) is used for all; the server validates the answer regardless |
| Timeouts | one overall limit (`Ai:TimeoutSeconds`) from the service; each attempt is cancelled by it; the HTTP client itself has no separate timeout |
| Bounded retries | only transient failures: 429, 408, 500, 502, 503, 504, 529, network errors, per-attempt timeouts; at most `Ai:MaxRetries` (default 2, hard cap 5); exponential back-off with jitter capped by `Ai:MaxRetryDelayMs`; a `Retry-After` is honoured but capped; 400/401/403/404/413/422 are never retried; a cancelled caller is never retried |
| Provider-specific errors | mapped to `AiFailureKind` (`Authentication`, `RateLimited`, `BadRequest`, `ContentBlocked` for refusals/safety blocks, `InvalidResponse` for truncated or unexpected shapes, `Timeout`, `Transport`); the message carries the HTTP status and the vendor's short error type only, never the vendor's text; the service turns every kind into a safe "unavailable" answer and the manual workflow continues |
| Rate limiting and cost control | per-user throttle (`Ai:RequestsPerMinute`), answer cap (`Ai:MaxOutputTokens`), installation-wide daily ceilings (`Ai:MaxRequestsPerDay`, `Ai:DailyBudgetUsd`, in memory, UTC day) enforced before a request is made, and a cost estimate per analysis from the operator's own prices and the vendor's reported tokens; the estimate is written to the audit row |
| Data minimisation | input is title, description, permit type and existing hazard names only; e-mail, phone numbers and links are redacted; no user, id or company data; OpenAI is also asked not to store the completion |
| No model-generated actions | the answer is text; the validator rejects any field that could carry a command; the service has no database or permit access |
| No calls when disabled | `Ai:Enabled` false, no evaluation reference, a provider that is not configured, or an exhausted budget all end before any HTTP request (tests count requests: zero) |

## Configuration

Settings (all optional; nothing is enabled by default). Put keys in environment variables or the host's secret store — never in `appsettings*.json` in the repository (a test fails if one appears).

| Setting | Meaning |
|---|---|
| `Ai:Provider` | `disabled` (default), `openai`, `anthropic`, `gemini`, `selfhosted` (no adapter), `mock` (Development/tests) |
| `Ai:OpenAI:ApiKey`, `Ai:Anthropic:ApiKey`, `Ai:Gemini:ApiKey` | server-side secrets |
| `Ai:OpenAI:Model`, `Ai:Anthropic:Model`, `Ai:Gemini:Model` | **required, no default**: the model chosen by the evaluation |
| `Ai:<Vendor>:InputPerMillion`, `OutputPerMillion` | your price in USD per million tokens (needed for cost estimates and for a daily budget) |
| `Ai:Anthropic:ToolChoice` (`auto`/`tool`), `Ai:Anthropic:StrictTool` (true/false), `Ai:Gemini:SchemaField` (`responseJsonSchema`/`responseSchema`) | documented alternatives to try if a vendor rejects the default form |
| `Ai:MaxOutputTokens` 1500, `Ai:MaxRetries` 2, `Ai:RetryBaseDelayMs` 500, `Ai:MaxRetryDelayMs` 5000, `Ai:MaxRequestsPerDay` 0, `Ai:DailyBudgetUsd` 0 | limits (0 = no ceiling) |
| `Ai:Enabled`, `Ai:EvaluationReference` | the master switch and the sign-off required to turn the feature on (not needed to run the offline benchmark) |

`--check-config` fails when AI is enabled without the key or model of the chosen vendor, or with a daily budget but no prices, naming the setting and never a value.

Example (PowerShell, evaluation machine only):
```powershell
$env:Ai__OpenAI__ApiKey = Read-Host "OpenAI test key"   # never written to a file
$env:Ai__OpenAI__Model = "<model chosen for the evaluation>"
```

## Unverified assumptions about the vendor APIs (check on the first live run)

I could not call any vendor, and the documentation lookups were incomplete. Each item below is a risk to confirm with one real request per vendor before trusting a benchmark; an error is reported as `BadRequest`/`Authentication`, not hidden.

| # | Assumption | If wrong |
|---|---|---|
| 1 | OpenAI Chat Completions accepts `response_format` json_schema `strict` with our schema (type arrays for nullable, every property required), `max_completion_tokens` and `store:false` | adjust the schema form or switch the adapter to the Responses API |
| 2 | Anthropic accepts `x-api-key` + `anthropic-version: 2023-06-01`; a strict tool with `type: ["string","null"]`; usage fields `input_tokens`/`output_tokens`. The reference sample I found showed a bearer header, so auth is the first thing to confirm. Forced tool choice is rejected on newer models, hence `auto` | set `StrictTool=false`; change the header; use `ToolChoice=tool` only on older models |
| 3 | Gemini accepts `x-goog-api-key`, `systemInstruction`, `responseJsonSchema` with type arrays, and reports `usageMetadata.promptTokenCount`/`candidatesTokenCount` (one page said `responseSchema` is deprecated in favour of `responseJsonSchema`) | set `SchemaField=responseSchema` or simplify nullability |
| 4 | The reported token usage matches what is billed | compare against the invoice |
| 5 | Arabic answers are well-formed in all three | this is exactly what the benchmark measures |
| 6 | Each vendor's data-retention and training terms suit this use | legal/security review per vendor before any real data; the benchmark uses non-sensitive scenarios only |

## Credentials and decisions needed from people

- A **test-only** API key per vendor (spend-limited at the vendor), supplied as a server-side secret by the owner; later, production keys separately.
- The **model name** to test for each vendor and the prices the owner pays.
- A decision on **which vendors are acceptable** after reading each one's current data-handling terms (do not assume).
- Optionally a GPU host if a self-hosted open-weight model is to be evaluated (its adapter does not exist yet).
