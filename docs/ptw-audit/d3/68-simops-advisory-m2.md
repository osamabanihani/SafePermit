# 68 — Plan 62 / M2: advisory re-evaluation and in-application notices

Status: **implemented in part and tested locally (2026-12-01); the durable background part is blocked on a schema decision and was deliberately not built.** No full two-round acceptance was run on this code; the acceptance evidence on `edcc8aa` predates R1, M1 and M2. New Arabic wording is **unreviewed**. Everything here is advisory: no operational record, permit state, gate, isolation, approval or conflict is created or changed.

## 1. Verified starting state
- HEAD `9cb2818`; M1 is commit `610d0b2` (endpoint `GET api/safety/simops/advisory`, `SimopsAdvisory.cs`, `simops-advisory-ui.js`, 10 backend tests + 8 browser tests). M1 stayed read-only and unchanged in behavior.
- Background infrastructure: the only hosted service is `PermitExpiryService` (a timer that expires permits). There is no event bus or job queue.
- Notification infrastructure: `EmailNotifier` writes to `EmailQueue` / `EmailOutbox` (an external channel, not used here). The `notifications` table and `Notification` entity exist, but nothing reads or writes them: no API, no UI consumer. The existing notification pages build their items in the browser from permit data and keep read marks in `localStorage`.
- `Notification` has `PermitId` (one), `Type`, `Title`, `Message`, `ReadAt`; it has **no** pair key, fingerprint, rule version, dedupe key or supersede marker.

## 2. Schema gate (decision)
Durable M2 behavior means: an evaluator that runs after committed changes, remembers what it last evaluated per scope, and creates one notification per recipient per pair identity that survives restarts and is never duplicated. That needs storage the schema does not have. Hiding a pair key inside `Type` or `Message` of the unused `notifications` table would reuse unrelated fields to avoid modeling, so it was **not done**. In-memory deduplication would not survive a restart and is not described as durable.

**Proposed delta (documented only; no migration was created or applied):**
- `simops_advisory_notices`: `id`, `organization_id`, `recipient_id`, `pair_key`, `pair_fingerprint`, `rule_version`, `permit_a_id`, `permit_b_id`, `created_at`, `read_at`, `superseded_at`; unique index `(recipient_id, pair_fingerprint)`.
- `simops_advisory_scope_state`: `organization_id`, `scope_key`, `last_fingerprint`, `evaluated_at`, `version` (optimistic concurrency, so an older evaluation cannot overwrite a newer one).
- Additive only, no change to existing tables; rollback is dropping both tables because no existing module reads them.
- Then: a `BackgroundService` modeled on `PermitExpiryService` (bounded, coalescing, cancellation-aware, restart-safe through the stored fingerprint), recipient scoping through the same rules as M1, and in-app delivery through a new read API.
- **Approval needed to continue:** the owner's go-ahead to create and review that migration (and later apply it to a disposable test database). Nothing else blocks it.

## 3. What M2 delivers without a migration
Re-evaluation and notices are **pull-based and derived from authoritative backend data on every read**, so they cannot be wrong after a restart and cannot be rolled-back-data artefacts.

### Event and freshness model
No event is listened to; instead every relevant fact is part of the fingerprint the backend computes from committed rows:
- a live permit's id, version, status, work area, task, planned start and end (creation, schedule change, area change, status change, entering or leaving the live set);
- an existing SimopsConflict's id, version and status (shown as context, never changed).
`inputFingerprint` covers the whole scoped result; the new `pairFingerprint` covers one pair, so a pair whose either permit changed gets a new identity and inherits no earlier notice or interpretation. Rule version `simops-overlap/1` is part of both. The operational predicate, live-status set and same-task exception are unchanged (shared `SafetyService.OverlappingPairs`).

### Contracts (additive)
- `GET api/safety/simops/advisory` — unchanged, plus per pair: `pairKey` (`<idA>+<idB>`, A is the smaller id) and `pairFingerprint`.
- `GET api/safety/simops/advisory/freshness?fingerprint=<held>` → `{ ruleVersion, checkedAt, currentFingerprint, outdated }`. `outdated` is true only when a fingerprint (≤64 chars) was sent and differs. Same authorization, scope, bounds, `Cache-Control: no-store` and 403/401/503 (`SIMOPS_ADVISORY_DISABLED`, `SIMOPS_ADVISORY_UNAVAILABLE`) as the evaluation. Read-only: no rows written.

### Panel (Safety Risk Command Center, `#conflicts`)
While a result is shown, the panel checks freshness every 30 s while visible. On a change signal (`safepermit:safety-updated`, the operational scan finishing, a freshness check saying outdated) it shows the old result **only marked outdated** with "Re-evaluating…", disables the button, and runs **one** coalesced re-evaluation (800 ms debounce). A failed re-evaluation drops the old result and shows the error with retry. Only the newest response is used (sequence guard) for manual and automatic runs. "Data checked and unchanged" shows the last confirmation. The button stays the manual path.

### Notices (Safety notifications page)
A separate section `#simops-notices` (its own list; the existing notification counts, filters and read marks are untouched) shows one notice per current pair: the permits, site and area, overlap interval, why, a link to the current advisory (`../risk-command-center/#conflicts`) and, for each pair, New or Already seen. The identity is the `pairFingerprint`: an unchanged pair is not announced again; a changed pair or a new pair is New. A pair that is no longer listed disappears without any statement that the work is safe. A role the server refuses sees nothing; a failure shows no notice and a retry. The list refreshes through the freshness check every 60 s.

## 4. Safety boundaries (verified by tests)
No write on any GET (state snapshot of permits, conflicts, gates, isolations, approvals and audit rows before and after); the scan and blockers are unchanged; PLATFORM_OWNER, workers, supervisors and anonymous callers are refused for both endpoints; a site-scoped officer is unaffected by changes outside their sites; the client cannot widen scope; no result is ever labelled safe, approved or authorized; no external provider (email, SMS) is called; no AI.

## 5. Tests
Results are in section 6. Backend (`PermitsTests.SimopsAdvisoryM2.cs`): pair identity changes with either side and not otherwise; freshness unchanged / changed on either side / no-fingerprint / oversized / consistent with the evaluation digest / writes nothing; rolled-back change leaves it fresh; other-site change leaves it fresh; roles refused; switched-off gives 503. Real browser (`ui-simops-advisory-m2.test.cjs`, plus the M1 file whose scan test now expects the automatic re-evaluation): pending/outdated state with the old result retained only marked; disabled button and `aria-busy`; burst coalescing (one call for six signals); freshness unchanged triggers nothing and a new live permit triggers exactly one evaluation; failure then retry; an older automatic response dropped; notices explained, new then seen, persistence across reload, no duplicates, new pairs announced; refused role hidden; failure and retry; Arabic RTL, dark, phone without horizontal overflow; keyboard focus ring; other roles refused.

## 6. Results
One sequential chain on this working tree (2026-12-01, `Configuration=Release`, concurrency 1, logs in `docs/qa/simops-m2/`):
- Backend `dotnet test`: **748 passed, 0 failed, 0 skipped** (744 earlier + 4 new M2 tests).
- Frontend `tests/*.test.cjs`: **570 passed, 0 failed**.
- Server UI `tests/server/*.test.cjs`: **302 passed, 0 failed** (includes the 11 new M2 browser tests and the revised M1 scan test).
- `tools/e2e-permits.cjs`: **40/40 checks passed**.
This is a regression run on uncommitted-then-committed M2 code, not a two-round acceptance run.

## 7. Limits (stated plainly)
- **No durable server-side notifications and no background evaluator:** nobody is notified unless they open the Safety workspace pages; the schema decision in section 2 is required.
- "Seen" marks live in the browser (`localStorage`), so another browser or cleared storage shows the same pairs as New again. They are a reading convenience, not authoritative state.
- Admin can read the API but has no page for it: admin pages cannot open the safety workspace, so notices exist only on the Safety notifications page.
- Freshness is checked every 30 s (panel) and 60 s (notices) while the page is visible; a change can wait up to that interval, plus the 800 ms debounce.
- Coverage limits from M1 stand (1000 live permits, 200 pairs, declared via `coverage.limited`).
- "Changed pair" is covered at the identity level (backend tests); the browser tests announce new pairs through new permits, not through editing one permit of an existing pair.
- No screen-reader or physical-device testing was done; `aria-live` regions, focus order and roles were verified only through DOM checks. Arabic is unreviewed. No full acceptance run on this code.
