# M1 — Session management: design and open decisions

Status: **design. No session-management code exists yet.** Values marked *Decision* need the owner's answer before they are fixed in
code. Until then the proposals are the defaults implementation will use, behind configuration (`Auth:Session:*`), so an answer changes
a setting, not the design.

## Measured behaviour (step 1, 2026-12-08)

Measured on throwaway databases with the unchanged code. The test host has the second factor off, as on every existing installation;
the MFA case uses the MFA test host. Times are moved with a test clock given to the cookie handler; production uses the system clock.
Each session ticket was decoded with the application's own ticket format, so issue and expiry times are measured, not inferred. The
facts are pinned as assertions in `tests/SafePermit.Web.Tests/SessionBehaviourTests.cs` (6 tests) plus one replay check in `MfaTests`,
so a later policy change has to change them on purpose. Evidence: `%LOCALAPPDATA%\Temp\claude\m1-evidence\session-measure\` (tables and trx).

| Question | Ordinary sign-in | RememberMe |
|---|---|---|
| Browser cookie | No `expires`: a browser-session cookie, gone when the browser session ends (browsers that restore sessions may keep it) | `expires` = ticket expiry: survives a browser restart; the attribute moves forward on every renewal |
| Ticket lifetime at sign-in | 8 h | 14 days |
| Request at 3h59 / 4h01 (ordinary); 6d23h / 7d01h (RememberMe) | not renewed / renewed | not renewed / renewed |
| When renewal happens | A request after **more than half** of the ticket's lifetime has passed. Earlier requests do not renew. | Same rule. The renewed ticket keeps the full 14-day span. |
| One request just before the end | At 7h59 it restarts a full 8 h | At 13d23h it restarts a full 14 days |
| First request just after the end | 8h01: 401 | 14d+1m: 401 |
| Background polling, no user action | Every 30 min for 48 h: never refused, 12 renewals | Every 6 h for 60 days: never refused, 8 renewals |
| Absolute limit | None | None |

Which requests renew, measured at 4h01:
- **Renew:** signed-in API (`/api/auth/me`), the anonymous `/api/auth/csrf`, a 403 answer (worker on `/api/admin/users`, SIMOPS
  notices), and a workspace page. Every request that reaches the authentication middleware renews past half-life, whatever its answer.
- **Do not renew:** static files (`/index.html`), which are served before authentication.

The two real pollers:
- **Platform owner pages:** `GET /api/owner/session` every 30 s, and **also in a hidden tab**. Hidden-tab timers are throttled by
  the browser, but not stopped.
- **SIMOPS notices:** `GET /api/safety/simops/notices` every 30 s, only while the tab is visible.

An open owner tab therefore keeps a session alive indefinitely. A visible SIMOPS tab does too.

What ends a session (immediately, measured):

| Event | That session | Other sessions of the account | Copy of the old cookie |
|---|---|---|---|
| Logout | Ended in that browser (cookie deleted) | Unaffected | **Still accepted (200).** Logout does not revoke anything on the server; a copied cookie stays valid until it expires and can keep renewing. |
| Own password change | Continues (re-issued) | 401 | 401 |
| Admin password reset | 401 | 401 | 401 |
| Admin role change | 401 | 401 | 401 |
| Admin status INACTIVE | 401 | 401 | 401 |
| Second-factor replacement | Continues (re-issued) | 401 | 401 |

Account-level changes work because the security stamp is checked on every request. The gap is logout of a single session: nothing
records it on the server.

## Decision table for the owner (proposals, not approved defaults)

| # | Decision | Recommended | Main trade-off |
|---|---|---|---|
| A | Absolute lifetime | 12 h ordinary; 14 days RememberMe, never extended by activity | A long shift needs one new sign-in per 12 h; a remembered device repeats the full sign-in (with second factor) every 14 days |
| B | Idle timeout (user activity only) | 30 min ordinary; RememberMe not exempt: 8 h | Shorter is safer on shared site tablets but interrupts form filling; the expiry warning (design item 4) softens this |
| B2 | Background requests renew sessions | No: pollers send `X-SafePermit-Background: 1` and neither renew nor count as activity | Every poller must be marked; an inventory test enforces it |
| F | Logout revokes on the server | Yes: session rows (design step 2), checked on each request | One indexed lookup per request; closes the measured copied-cookie gap |
| G | RememberMe for privileged roles (ORG_ADMIN, SYSTEM_ADMIN, PLATFORM_OWNER) | Not offered: the box is ignored for these roles | Admins sign in more often; their sessions never outlive A's 12 h |
| C | Store IP and user agent for the session list | Truncated IP (/24, /48) and browser/OS name only. Retention to be decided; no cleanup is built until it is | Helps users spot a foreign session; it is personal data |
| D | Admin power over another user's sessions | None beyond today's disable / password reset (which end all sessions) | Waits for the admin recovery policy's authority model |
| E | Extra operations needing recent reauthentication | Owner to choose from: role changes, admin password reset, permit-type configuration, billing | Each one adds a password (and code) prompt to that task |

Nothing in this table is implemented. Lifetimes and idle limits stay as measured above until the owner approves values.

## Proposed design

1. **One row per session.** Created at full sign-in: password, or password plus second factor. The cookie carries the session id as a
   claim. `TokenHash` stores a SHA-256 of a random per-session value that is also in the ticket, so a database copy cannot be turned
   into a cookie. Every authenticated request checks the row (`RevokedAt` null, not past `ExpiresAt`) in the same place as the
   security-stamp check. Signing out sets `RevokedAt`.
2. **Absolute lifetime.** `ExpiresAt` is fixed at sign-in and never extended. Sliding renewal can only move the cookie's own expiry up to
   that point. *Decision A:* the absolute lifetime. Proposal: 12 hours for a normal session, which covers one long shift, and 14 days for
   RememberMe, after which a full sign-in, including the second factor, is needed.
3. **Idle timeout measured on user activity, not on requests.**
   - Background requests (pollers, rechecks, freshness ticks) send a header, `X-SafePermit-Background: 1`. They neither renew the cookie
     nor count as activity.
   - Activity is recorded at most once a minute, in a new `LastActivityAt` column. This needs an **additive migration**, tested only on
     throwaway databases.
   - A session idle longer than the limit is refused like a revoked one.
   - Not using the header (a forgotten poller) only makes the idle timeout longer, never shorter. A test lists every timer in `wwwroot`
     that calls the API and requires the header.
   - *Decision B:* the idle limit. Proposal: 30 minutes for normal sessions. Whether RememberMe sessions are exempt is part of B; the
     proposal is that they are not exempt, with 8 hours.
4. **Expiry warning that protects input.**
   - Two minutes before the idle limit, the page shows a dialog (EN/AR, keyboard-reachable, announced) with "Stay signed in". That
     button is a real activity request.
   - If the session ends anyway, the page keeps typed form content in memory (never in storage) and offers to sign in in a new tab,
     after which "Continue" re-sends nothing automatically. The user resubmits.
   - Passwords, codes and secrets are never kept.
5. **List and revoke one's own sessions.**
   - The profile page (next to Two-step sign-in) lists the account's active sessions: started, last active, "this device", and a coarse
     device description.
   - The user can end any single one, or all others. Ending one revokes its row only; "all others" also works without changing the
     security stamp.
   - Both actions need the CSRF token and are audited (`SESSION_REVOKED`, `SESSIONS_REVOKED_OTHERS`).
   - Cross-account access is impossible by construction: the endpoints work only on the signed-in account, and an id belonging to
     another account answers 404.
   - *Decision C (privacy):* whether to store and show the IP address and user agent. Proposal: store a truncated IP (/24, /48) and a
     parsed browser and OS name only, keep rows 30 days after they end, then delete. This is personal data, and the retention period is
     the owner's call.
6. **Administrators.** This design gives no one the power to see or end another user's sessions. Today, disabling an account or resetting
   a password already ends all its sessions. Any narrower admin power (list or revoke one session of another user) would follow the same
   authority model as the admin factor reset and waits for that policy (`M1-MFA-ADMIN-RECOVERY-POLICY.md`). *Decision D.*
7. **Recent authentication for sensitive operations.**
   - Sensitive operations already reauthenticate per request with the password, plus a code when a factor exists: factor changes,
     recovery codes, password and email change.
   - The proposal adds none silently. *Decision E:* which further operations need it, for example user role changes, admin password
     resets, permit-type configuration or billing.
   - That is an authorization and HSE-adjacent choice, so the list comes from the owner. The mechanism (a `ReauthenticatedAt` claim,
     valid for 5 minutes) is built once the list exists.

## Tests the implementation must carry

- Server, throwaway databases:
  - a revoked or expired row refuses the cookie at once;
  - the absolute lifetime is not extended by activity;
  - background requests neither renew the cookie nor reset idle;
  - idle sessions end;
  - RememberMe follows decisions A and B;
  - list and revoke work only on one's own sessions (a wrong account gets 404, a visitor 401, a missing CSRF token 400);
  - revoking one session leaves the others;
  - audit rows are written;
  - sign-out revokes the row;
  - the existing stamp behaviour is unchanged.
- Browser: the warning dialog in EN/AR, light/dark, keyboard and phone width; typed input survives an expired session; "Stay signed in"
  extends; nothing typed is written to storage.
- Inventory test: every `setInterval` or `setTimeout` API caller in `wwwroot` sends the background header.

## Order of work

1. ~~Measure today's RememberMe and sliding behaviour with a test, without changing it.~~ Done (above).
2. Session rows, absolute lifetime and revocation (server). This needs the additive `LastActivityAt` migration, used from step 3.
3. Background header and idle timeout, with the poller inventory test.
4. Expiry warning.
5. List and revoke on the profile page.
6. Recent authentication, once decision E is answered.
