# M1 — Session management: design and open decisions

Status: **design. No session-management code exists yet.** Values marked *Decision* need the owner's answer before they are fixed in
code. Until then the proposals are the defaults implementation will use, behind configuration (`Auth:Session:*`), so an answer changes
a setting, not the design.

## Facts today (from the code, 2026-12-08)

- **Session cookie.** `safepermit.auth`: HttpOnly, SameSite Lax, Secure outside Development. 8 hours, sliding. The security stamp is
  checked on every request, so disabling an account, resetting a password, changing a role or replacing the second factor ends every
  session of the account. This is all-or-nothing: one session cannot be ended on its own.
- **RememberMe.** A persistent cookie, `ExpiresUtc` = sign-in + 14 days. How the cookie handler's sliding renewal treats that explicit
  expiry has not been measured. Whether a remembered session can outlive 14 days while in use must be tested, not assumed.
- **No absolute lifetime.** Sliding renewal runs on any authenticated request.
- **No idle timeout that background activity cannot defeat.** Open pages make requests without the user doing anything:
  - the platform owner pages recheck every 30 s (`owner.js`);
  - SIMOPS advisory notices poll (`simops-advisory-notices.js`).
  Each such request can renew the cookie, so an unattended open tab keeps its session alive.
- **The `sessions` table is unused.** It exists in the initial migration with `Id, UserId, TokenHash, CreatedAt, ExpiresAt, RevokedAt,
  IpAddress, UserAgent`, and no code reads or writes it. It has no last-activity column.
- **No expiry warning.** A form left open past the session's end loses its typed content when the next request answers 401.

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

1. Measure today's RememberMe and sliding behaviour with a test, without changing it.
2. Session rows, absolute lifetime and revocation (server). This needs the additive `LastActivityAt` migration, used from step 3.
3. Background header and idle timeout, with the poller inventory test.
4. Expiry warning.
5. List and revoke on the profile page.
6. Recent authentication, once decision E is answered.
