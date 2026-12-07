# M1 — Account and session security: implementation contract

Scope: milestone 1 of the next release (account and session security). Keeps the existing browser architecture: ASP.NET Core Identity over
`SafePermitDbContext`, the HttpOnly `safepermit.auth` cookie, the `X-CSRF-TOKEN` antiforgery header, per-request access from SQL
(`AccessContext`). No JWT, no new store, no new infrastructure.

## Contract

1. **Second factor (TOTP, RFC 6238, SHA-1, 6 digits, 30 s).** Behind `Auth:Mfa:Enabled` (default `false`). Off, nothing changes and the
   MFA endpoints answer 404. On, it is required for the roles in `Auth:Mfa:RequiredRoles` (default `ORG_ADMIN,SYSTEM_ADMIN,PLATFORM_OWNER`)
   and for any account that has enrolled.
2. **No session before the factor.** A correct password for such an account issues only `safepermit.mfa` (5 min, HttpOnly, SameSite=Strict,
   not sliding). It is not the session cookie: every policy-protected API answers 401. `LastLoginAt` and `LOGIN_SUCCEEDED` are written only
   when the full session starts. RememberMe chosen at the password step is carried through.
3. **Enrolment proves possession.** The secret is pending (time-limited Data Protection, 15 min) until a code from it is confirmed. No silent
   enrolment: the account itself completes it at sign-in, or from a signed-in session after re-entering the password (and the current code
   if a factor exists).
4. **Codes are single-use.** The last accepted time step is advanced by one conditional SQL update; a replayed or older code is refused, the
   enrolment code included. ±1 step of clock drift.
5. **Recovery codes.** 10 per enrolment, shown once (`Cache-Control: no-store`), stored only as SHA-256(userId:code), redeemed by a single
   delete (two parallel uses: exactly one succeeds). Regeneration needs the password and the current code and replaces all old codes.
6. **Attempts are bounded.** Every wrong code counts towards the Identity lockout (5 → 15 min, configurable), counted in SQL so parallel
   guesses all count; plus a per-IP limiter `mfa` (`Auth:MfaRateLimitPerMinute`, default 10).
7. **Stamp changes end things.** A password reset, disabled account or other security-stamp change ends a waiting partial sign-in. Replacing
   the factor changes the stamp, so every other session of the account ends.
8. **Secrets.** Authenticator secrets are Data Protection–protected in `AspNetUserTokens` (existing table; no migration). No code, secret or
   hash appears in a response, log or audit record.
9. **No privilege from MFA.** The factor grants no role and bypasses no lifecycle, status or first-login rule.

Still to be specified and built in later M1 slices (not done): browser UI for both sign-in pages (EN/AR); admin reset of a lost factor;
turning MFA off; session registry on the existing `sessions` table (list and revoke, absolute lifetime); idle timeout that polling cannot
keep alive, with an expiry warning that protects typed input; wiring the existing RememberMe checkbox; recent-authentication for other
sensitive operations.

**Do not set `Auth:Mfa:Enabled=true` on any installation before the UI slice and the admin factor reset exist.** Today's sign-in pages do not
understand the `mfa` answer, and an account that loses both its phone and its recovery codes has no way back in.

## Progress

| Date | Slice | Commit | Evidence |
|---|---|---|---|
| 2026-12-07 | MFA server core (contract items 1–9; API only, switch off by default) | see `git log -- docs/security/M1-ACCOUNT-SESSION-CONTRACT.md` | Release, throwaway databases: full web project 944/944 (before the last test was added); then `TotpTests`, `MfaTests`, `MfaSwitchedOffTests` 22/22 in two rounds, including parallel use of one code and one recovery code, and parallel wrong codes |

Residual risks recorded for this slice:
- The password step still uses Identity's own failure counter (read-modify-write); parallel wrong passwords may be under-counted. Pre-existing; the per-IP login limiter still applies.
- A password reset clears the shared lockout counter, so it also clears second-factor failures. Accepted: reset mails are limited to 3 per hour per account.
- The per-IP `mfa` limiter is configured but not exercised by a test (the tests raise it).
- Audit records of enrolment, factor replacement and regenerated codes are written after the factor change commits, not in the same transaction; if that write fails the change stands without its record (the client sees 500 and, for enrolment, has not seen the recovery codes; it can regenerate them after signing in).
- Recovery codes are hashed with SHA-256 over user id and code (about 50 bits of entropy), not with a keyed hash; whoever holds a copy of the database could guess them offline. Identity's own store keeps them in plain text; a keyed hash is a possible later improvement.
- An ambiguous commit during enrolment (committed, but reported as failed and retried) leaves the factor enrolled while the request answers 401; the next sign-in asks for a code.
- A used code or recovery code stays used if the session cannot then be created (fails safe, costs the user one code).
