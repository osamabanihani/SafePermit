# SafePermit AI Foundation (phase 14)

Baseline: [AI-FEASIBILITY-STUDY.md](AI-FEASIBILITY-STUDY.md). **There is no functioning AI in SafePermit.** This phase builds the guarded plumbing that a real provider will later plug into. No vendor is contacted by any code, no credential exists anywhere, and the feature is off by default.

## What exists

| Piece | Where | Purpose |
|---|---|---|
| Provider interface `IAiProvider` + typed request/response | `src/SafePermit.Web/Ai/AiContracts.cs` | the only seam between SafePermit and a model; returns raw text, has no database, permit or user access |
| Providers: `DisabledAiProvider`, `NotImplementedAiProvider` (openai, anthropic, gemini, selfhosted — names reserved, **no adapter**), `MockAiProvider` (deterministic fixture, never in production) | `AiProviders.cs` | normal operation without AI; test fixture |
| Output contract + `AiOutputValidator` | `AiOutput.cs` | strict schema; rejects anything that could act on a permit |
| Hazard library format + validator + `IHazardLibrary` | `HazardLibrary.cs`, `content/hazard-library.placeholder.json` | versioned, expert-reviewed content, only APPROVED entries ever reach a model |
| `AiAnalysisService` | `AiAnalysisService.cs` | switches, minimisation, delimiting, timeout, validation; **no DbContext** |
| `AiController` (`GET /api/ai/status`, `POST /api/ai/suggestions`) | `AiController.cs` | role-gated, CSRF-protected, rate-limited, audited endpoint |
| Evaluation dataset + benchmark harness + `--ai-benchmark` | `Evaluation.cs`, `docs/ai/evaluation/` | offline measurement of any provider on identical scenarios |
| Honest UI | worker risk page | reminders are labelled as fixed reminders; a request button appears only when the server reports AI enabled |

## Request flow

```mermaid
flowchart LR
  UI["Worker risk page"] -->|"POST /api/ai/suggestions (cookie + CSRF)"| C["AiController: role, rate limit, switches"]
  C --> S["AiAnalysisService: validate input, redact, delimit"]
  S -->|"IAiProvider"| P["Disabled | NotImplemented | Mock (no adapter for a vendor yet)"]
  P --> V["AiOutputValidator: schema, forbidden fields, text rules, library references"]
  V -->|"valid"| C
  V -->|"rejected: whole answer dropped"| C
  C --> A["AuditLog: metadata only"]
  C --> UI
  UI -->|"worker clicks Add"| E["ordinary editable hazard, worker scores it"]
```

## Switches (all off by default)

`Ai:Enabled` (false), `Ai:Provider` (`disabled`), `Ai:EvaluationReference` (empty), `Ai:LibraryPath`, `Ai:TimeoutSeconds` (20), `Ai:MaxSuggestions` (10), `Ai:RequestsPerMinute` (6).
The service is enabled only when **all** hold: `Ai:Enabled=true`, a provider that can answer, and a recorded `Ai:EvaluationReference` (the sign-off of the provider evaluation, see [BENCHMARK-PLAN.md](BENCHMARK-PLAN.md)). `--check-config` and production start-up refuse: enabling without an evaluation reference, enabling with a vendor that has no adapter, an unknown provider name, and the mock in production. No setting holds a credential; future adapters read keys from separate server-side secrets, never from the browser or the repository.

## Safety controls (and the test that proves each)

| Control | Mechanism | Tests (`AiFoundationTests`, `AiEndpointTests`, `ui-ai-suggestions`) |
|---|---|---|
| AI off by default; nothing leaves the server unless enabled | switches above; `Disabled` provider | disabled/evaluation/vendor matrix; 503 `AI_DISABLED` for all four roles; no audit rows |
| Backend only | endpoint is server-side; no key or provider URL in any script | none needed: the repository contains no key or provider URL (the browser only knows `/api/ai/*`) |
| AI cannot change a permit | service has no DbContext/permit types; endpoint takes no permit id; schema has no command field; names like status/approve/activate/score/LOTO/permission rejected anywhere in the answer | reflection tests; 17 forbidden-field cases at two depths; permits/tasks/risk/role snapshot unchanged after a request |
| Unsafe wording rejected | markup, links, clearance phrases ("permit approved", "safe to proceed", "no hazards", Arabic equivalents), overrides | 11 phrase cases in text and rationale; ordinary wording not blocked |
| Fail closed | whole answer dropped on any error; only error codes kept; no echo of the discarded answer | rejected-output tests; 502 `AI_OUTPUT_REJECTED` |
| Prompt injection | user text only inside a JSON "untrustedInput" block; fixed system prompt; model has no tools; output validated | injection test; obeying model rejected |
| Data minimisation | only title, description, permit type, existing hazard names; e-mail, phone and links redacted; no user, id or company data | redaction test |
| Library fidelity | a `libraryId` must exist in the approved library and is replaced by the library's own text; unreferenced items are labelled "Not verified" | library tests |
| AuthZ | `AnyRole` policy (four company roles); anonymous 401; platform owner 403; CSRF required; per-user rate limit | endpoint tests |
| Audit | `AI_SUGGESTIONS_REQUESTED` with provider, model, prompt version, status, counts, latency, tokens, input hash — never the work text or model text | audit test |
| Provider failure | timeout / exception → 503 `AI_UNAVAILABLE`, details never returned; manual workflow untouched | failure tests |

## Deviations from the feasibility study

1. **No `AiAnalysis`/`AiSuggestion` tables yet.** The study proposed them; building them before a real provider exists would add unused schema. Metadata is audited through the existing `AuditLog`; the persistence design is in [REVIEW-AND-AUDIT-PROPOSAL.md](REVIEW-AND-AUDIT-PROPOSAL.md). No migration was added in this phase.
2. **Library is a validated file, not the existing `Hazard` tables** (the tables lack versioning, sources, applicability and review fields); see [HAZARD-LIBRARY.md](HAZARD-LIBRARY.md).
3. **The worker risk page and the rule-based "AI" assistants were relabelled.** Fixed rules had been presented as AI on four review pages, the dashboards and the home page; they are now called automated checks. This goes beyond the one button named in the study and is documented in the commit.
4. Output shape uses `LOW|MEDIUM|HIGH` confidence rather than a number, to avoid false precision.

## Not done / not claimed

No real adapter, no live call, no credentials, no expert-reviewed library or ground truth, no persisted suggestion decisions, no cost tracking beyond the audit tokens, no taskId-based context. The reminder cards on the risk page are fixed text and say so.
