# SafePermit — configuration reference

Every setting can be an environment variable: replace `:` with `__` (for example `Payments:Stripe:SecretKey` → `Payments__Stripe__SecretKey`). Templates: `deploy/safepermit.env.template`, `deploy/appsettings.Production.template.json`. `dotnet SafePermit.Web.dll --check-config` validates them.

| Setting | Required in production | Meaning / rule |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | yes | `Production` (turns on HSTS, HTTPS redirect, safe error pages, startup validation) |
| `ConnectionStrings:SafePermit` | yes | SQL Server. Least-privilege login, `Encrypt=True`; `sa` is refused; `TrustServerCertificate=True` warns |
| `PublicBaseUrl` | yes | `https://` origin without path; used in QR links and payment return links |
| `AllowedHosts` | yes | semicolon-separated host names; `*` is refused |
| `Security:TrustedProxies` / `Security:TrustedNetworks` | when behind a proxy | IPs / CIDR ranges whose `X-Forwarded-*` headers are trusted; empty = ignored. `Security:ForwardLimit` (default 1) |
| `Security:HstsDays` (365), `Security:HstsIncludeSubDomains` (false) | no | HSTS policy |
| `Security:CspReportOnly` (false) | no | report CSP violations without blocking (staging aid; warns when on in production) |
| `Auth:Mode` | no | leave unset (server). `local` is refused in production |
| `Auth:LoginRateLimitPerMinute` (10), `Auth:ContactRateLimitPerMinute` (5), `Auth:VerifyRateLimitPerMinute` (60), `Auth:MaxFailedAccessAttempts` (5), `Auth:LockoutMinutes` (15) | no | per-address limits and account lockout |
| `Qr:SigningKey` | for QR | random, at least 32 characters; unset = QR off; shorter = error |
| `Payments:Stripe:SecretKey`, `Payments:Stripe:WebhookSecret` | for online payment | both or neither. `sk_live_…` refused unless `Payments:AllowLiveKeys=true`. Optional: `Payments:Stripe:ToleranceSeconds` (300), `Payments:OnlineCurrencies` (`USD`) |
| `Payments:ReconcileIntervalSeconds` (300; 0 = off), `Payments:ReconcileAfterMinutes` (10), `Payments:Stripe:TimeoutSeconds` (20) | no | payment reconciliation timer for missed or delayed webhooks, and the provider call timeout |
| `Zoom:AccountId`, `Zoom:ClientId`, `Zoom:ClientSecret` | for meetings | all or none. Optional `Zoom:UserId` (`me`), `Zoom:AllowedJoinHosts` (`zoom.us,zoomgov.com`), `Zoom:TimeoutSeconds` (20) |
| `Email:Smtp:Host`, `Email:FromAddress` | for email | both or neither (neither = email off). Optional `Email:FromName` (`SafePermit`), `Email:Smtp:Port` (587), `Email:Smtp:Security` (`starttls`; `none` refused in production), `Email:Smtp:Username` + `Email:Smtp:Password` (secret, set together), `Email:Smtp:TimeoutSeconds` (20) |
| `Email:DispatchIntervalSeconds` (15; 0 = off), `Email:DispatchBatch` (25) | no | how often and how many queued emails are sent per round |
| `DataProtection:KeysPath` | recommended with email | persistent protected folder for the key ring that signs password-reset links (warns in production when unset) |
| `Auth:ResetTokenMinutes` (30), `Auth:RecoveryRateLimitPerMinute` (5) | no | reset link lifetime; per-address limit on reset requests and uses |
| `Reports:MaxExportRows` (20000, minimum 100) | no | largest CSV export; a bigger one is refused (413) and the user narrows the filters |
| `Permits:ExpiryCheckSeconds` (60) | no | how often overdue permits are expired |
| `SAFEPERMIT_FIRST_ADMIN_PASSWORD`, `SAFEPERMIT_PLATFORM_OWNER_PASSWORD` | installer only | read by the installer commands only; unset them afterwards |
| `SAFEPERMIT_CONNECTION` | migration tooling only | connection string for `dotnet ef`; never set on the running service |

Never in the repository: connection string password, QR key, Stripe and Zoom secrets, installer passwords. `.gitignore` excludes `appsettings.Production.json`, `deploy/*.env` and `*.bak`.

## AI foundation (off by default)

| Setting | Default | Meaning |
|---|---|---|
| `Ai:Enabled` | `false` | master switch; the feature also needs a provider that can answer and `Ai:EvaluationReference` |
| `Ai:Provider` | `disabled` | `disabled`, `mock` (Development and tests only), `openai`, `anthropic`, `gemini` (adapters exist, never exercised live, idle without key and model) or `selfhosted` (no adapter) |
| `Ai:OpenAI:*`, `Ai:Anthropic:*`, `Ai:Gemini:*` | empty | `ApiKey` (server-side secret), `Model` (no default), `InputPerMillion`/`OutputPerMillion` (your price, USD), and the vendor-specific switches described in docs/ai/PROVIDERS.md |
| `Ai:OpenAI:Api`, `Ai:Anthropic:StructuredMode`, `Ai:Anthropic:ApiVersion`, `Ai:Gemini:SchemaField` | `responses`, `output_config`, `2026-10-21`, `responseJsonSchema` | documented alternatives per vendor (docs/ai/PROVIDER-CONTRACTS.md) |
| `Ai:MaxOutputTokens`, `Ai:MaxRetries`, `Ai:RetryBaseDelayMs`, `Ai:MaxRetryDelayMs`, `Ai:MaxRequestsPerDay`, `Ai:DailyBudgetUsd` | 1500, 2, 500, 5000, 0, 0 | answer cap, bounded retries, installation-wide daily ceilings (0 = none) |
| `Ai:EvaluationReference` | empty | identifier of the signed-off provider evaluation (docs/ai/BENCHMARK-PLAN.md); required to enable |
| `Ai:LibraryPath` | `content/hazard-library.json` | expert-reviewed hazard library; missing file = nothing offered to a model |
| `Ai:TimeoutSeconds`, `Ai:MaxSuggestions`, `Ai:RequestsPerMinute` | 20, 10, 6 | provider timeout, answer size limit, per-user throttle |

`--check-config` fails when AI is enabled without an evaluation reference, without the chosen vendor's key and model, with `selfhosted`, or with a daily budget but no prices; when the provider name is unknown; and when the mock runs in production. Never put a key in a file that is committed; use an environment variable such as `Ai__OpenAI__ApiKey`.

