# 34 — Defect A2-Q1: Signed-out public QR verification shows a permit-loading error beside the result

- **Status:** OPEN. Correction design APPROVED by the demo owner on 2026-11-11 (section 8). **Not
  implemented and not yet authorised for implementation.** Nothing in QR authorization, signing, server
  verification or permit-list permissions was changed.
- **Found during:** A2 verification (report 32, section 6). **Not caused by A2.**
- **Date:** 2026-11-11. Baseline `cfefc6d` plus the uncommitted A2 working tree.

## 1. What happens

A visitor who is not signed in scans a genuine permit QR code and opens `/permit-verify/?t=<token>`. The
page shows, at the top of the content:

> Permit statuses could not be loaded from the server. Retry before taking action. [Retry]

and, below it, the correct server answer ("Verified by the server", status, validity window, work type,
location). The Arabic page shows the Arabic form of the same message. Pressing Retry repeats the failure.

The verification result itself is correct. The defect is the contradictory error above it.

## 2. Evidence

A probe on two throwaway harness hosts (synthetic data, `SafePermit_T_*` databases), with a real signed
token for an Active permit and a browser that had never signed in:

| Host | Error banner | `GET /api/permits` | `GET /api/verify/permit` |
|---|---|---|---|
| Demonstration mode off | shown | 401 | 200 |
| Demonstration mode on | shown | 401 | 200 |

The same two requests made directly without a session returned the same status codes. The probe script
was a temporary file outside the repository and is not kept.

Not observed, inferred from the code:

- The banner does not depend on the token, so a forged or missing token should show it too.
- A signed-in visitor with a role gets 200 from `/api/permits` and should see no banner.
- The page loaded the same script at `cfefc6d` and before A2. Which earlier commit introduced it was not
  traced.

## 3. Root cause

1. `permit-verify/index.html` loads `shared/js/data-adapter.js`. The page needs it only for the legacy
   local test mode, where `permit-verify.js` reads permits from browser storage through `SafePermitData`.
2. The host sets the `safepermit_mode=server` cookie for every visitor, signed in or not. In that mode
   `data-adapter.js` builds its server bindings and, as it loads, calls `syncLoad()`
   (`data-adapter.js:635`): a synchronous `GET /api/permits`.
3. `/api/permits` requires a signed-in account with a role, so an anonymous visitor correctly gets 401.
4. The adapter treats any non-200 as a read failure, stores it, and `showReadError()`
   (`data-adapter.js:485`) puts the `#permitReadError` alert at the top of `<main>` when the page is ready.
5. In server mode `permit-verify.js` never uses `SafePermitData`. It calls `/api/verify/permit` on its
   own and returns before the local-mode code. The permit list it failed to load was never needed.

So a public page asks for a private list it has no use for, is correctly refused, and reports the refusal
as if it mattered to the visitor.

## 4. Authorization boundaries today

These are correct and are not part of the defect.

| Endpoint | Access | What it returns |
|---|---|---|
| `GET /api/verify/permit?t=` (`Permits/PermitQr.cs`) | Anonymous by design; rate-limited (`Auth:VerifyRateLimitPerMinute`, default 60); `no-store` | Only permit number, status, authorized flag, validity window, work type, site, area, check time. No names, no free text. A forged token and a deleted permit get the same 404. Read from the database at scan time. |
| `GET /api/permits` (`Permits/PermitsController.cs`) | Signed-in account with a role (`Policies.AnyRole`), then filtered by role and site scope | The permits that account may see |
| QR token | HMAC-SHA256 over the permit id with the server key `Qr:SigningKey`; compared in constant time | Nothing sensitive inside the code |

No data is exposed by the defect: the 401 carries no permit data. The side effects are the false error on
screen, one blocking request per anonymous scan to an endpoint that will always refuse it, and a 401 in
the server's request log for each scan.

## 5. Impact

- A guard, contractor or visitor checking a genuine permit sees an error telling them not to act, above a
  result that says the permit is authorized (or not). On a safety page that is confusing in both
  directions: it can make a valid result look unreliable, and it trains people to ignore a warning.
- It will be visible in any demonstration that scans a QR code on a phone that is not signed in, which is
  the normal case for a public scan.
- No incorrect authorization result is shown, and no access rule is weakened.

## 6. Recommended narrow correction

Let the QR page say that it does not need the permit list, and have the adapter respect that.

1. In `permit-verify/index.html`, mark the adapter's script tag, for example
   `<script src="../shared/js/data-adapter.js?v=13.10.0" data-permit-list="off">`.
2. In `data-adapter.js` `serverBindings()` (which already reads `document.currentScript`), when that mark
   is present: do not call `syncLoad()` and do not register `showReadError`.

Why this one:

- Browser-side only, about three lines. No server, authorization, signing, verification or permission
  code changes. Both endpoints keep exactly their current access.
- The anonymous request to `/api/permits` stops being made, so the cause is removed, not hidden.
- Local test mode is untouched: the mark is read only inside the server-mode branch.
- Every other page keeps its read-error alert, which is correct there.

Alternatives considered and not recommended:

| Alternative | Why not |
|---|---|
| Allow anonymous access to `/api/permits`, or return an empty list | Weakens a private boundary to silence a message. Excluded by the ticket. |
| Remove the adapter script from the QR page | Breaks the legacy local-mode QR tests, which read through `SafePermitData`. |
| Have `permit-verify.js` delete the alert after it appears | Hides the symptom; the refused request is still made, and the alert can flash. |
| Suppress the alert in the adapter whenever the response is 401 | Changes behaviour on signed-in pages where an expired session should still be reported. |

## 7. Verification a fix would need

- New server/browser test: signed-out browser, real token and forged token, English and Arabic. Assert no
  `#permitReadError`, no request to `/api/permits`, and the verification result unchanged.
- Signed-in scan still shows the correct result.
- Existing QR tests unchanged and passing (`p9b-qr-accessibility`, `lists-reviews-notifications`,
  `post-s3-remediation`, `status-compatibility`, `v12_9_7-safety-regression`, the A2 QR subtest).
- The existing read-error test on a signed-in page (`status-compatibility`) still passes, proving other
  pages keep the alert.
- Because it is a code change, a full acceptance run, with approval.

## 8. Decisions (2026-11-11)

| # | Decision |
|---|---|
| Q1 | The narrow correction in section 6 is approved as a design: stop the unnecessary private permit-list request on the public QR verification page in server mode. |
| Q2 | Anonymous signed verification is preserved. |
| Q3 | The 401 protection on `/api/permits` is preserved. |
| Q4 | Local-mode QR behaviour is preserved. |
| Q5 | Genuine read errors on other pages are not suppressed. |
| Q6 | A2-Q1 is a separate implementation and a separate commit, after A2 has been finalised and committed. None of its code goes into the uncommitted A2 working tree. |
| Q7 | Implementation needs its own authorisation. Approving the design is not that authorisation. |

Not to be done under A2-Q1: weakening any security assertion, or changing QR signing, authorization,
verification or backend policy. No `SafePermit_Dev` access, migrations, infrastructure changes, external
providers, push or deployment.

## 9. Acceptance requirements for the future implementation

Set by the demo owner. Section 7 lists the tests that would prove them.

| # | Requirement |
|---|---|
| 1 | Anonymous verification with a valid token returns the correct live status. |
| 2 | Forged, unknown and missing-token cases keep their existing security behaviour. |
| 3 | The page makes no unnecessary `/api/permits` request in server mode. |
| 4 | No false permit-list loading error is displayed. |
| 5 | Signed-in verification remains correct. |
| 6 | Local test mode remains functional. |
| 7 | Other authenticated pages keep their existing read-error handling. |
| 8 | Existing QR tests and the complete regression suites pass. |

Two of these rest on things this report inferred from the code and did not observe (section 2): the
forged-token and signed-in cases. The implementation's tests must observe both.
