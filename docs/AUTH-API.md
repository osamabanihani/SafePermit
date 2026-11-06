# Server-side authentication (phases 3a and 3b)

Status: **implemented and tested; the pages use it only when `Auth:Mode=server`** (default `local`, see "Server mode" below). Everything below is enforced from SQL on each request: the browser's stored role, URL or workspace choice is never trusted.

Design follows `docs/backend-reference/AUTH-CONTRACT.md` and `SINGLE-COMPANY.ar.md` (one company per installation, Identity owns the password hash and lockout, no default account).

## Installer (console only, no public setup endpoint)

```bash
dotnet run --project src/SafePermit.Web -- --seed-reference-data     # roles, permissions and their links; idempotent
dotnet run --project src/SafePermit.Web -- --create-first-admin      # asks for email, name and a hidden password; refuses if any user exists
```

`--create-first-admin` creates exactly one ACTIVE `SYSTEM_ADMIN` (shown as "Admin") and an audit record. For an unattended install the password can come from `SAFEPERMIT_FIRST_ADMIN_PASSWORD` for that one command; clear it afterwards. The connection string is `ConnectionStrings:SafePermit` (user-secrets in development).

## Endpoints

| Method and path | Purpose |
|---|---|
| `GET /api/auth/csrf` | Sets the antiforgery cookie and returns `{ token, header: "X-CSRF-TOKEN" }`. Fetch it again **after** signing in or out (the token is bound to the signed-in identity). |
| `POST /api/auth/login` | `{ email, password, rememberMe }`. 200 returns the same body as `/me`. Wrong password, unknown email, disabled or locked account all return the same `401 INVALID_CREDENTIALS`. 5 failed attempts lock the account for 15 minutes; per-IP rate limit (`429`). |
| `POST /api/auth/logout` | 204. |
| `GET /api/auth/me` | `{ id, fullName, email, mustChangePassword, roles:[{key,label}], workspaces:["worker"\|"supervisor"\|"safety"\|"admin"] }`. Never includes a hash, stamp or token. 401 when signed out. |
| `POST /api/auth/set-initial-password` | `{ newPassword }`. First-login only: the caller just proved the temporary password; the new one must differ from it. 409 when no first-login change is pending. |
| `POST /api/auth/change-password` | `{ currentPassword, newPassword }` (8-128 characters, an uppercase letter and a digit; must differ from the current one). Clears `mustChangePassword` only after the new password is stored; old sessions are invalidated by the security stamp. |
| `GET /api/auth/workspace/{worker\|supervisor\|safety\|admin}` | The server-side replacement for the browser workspace gate. 200 allowed, 401 `SIGN_IN_REQUIRED` / `ACCOUNT_INACTIVE`, 403 `PASSWORD_CHANGE_REQUIRED` / `FORBIDDEN`. |

Every `POST` needs the `X-CSRF-TOKEN` header (otherwise 400). `/api/*` never redirects: it answers 401/403. The cookie is `safepermit.auth`, HttpOnly, SameSite=Lax, `Secure` outside development, 8 hours sliding (14 days with "remember me").

## Who can open what

| Workspace | Role keys accepted | Grant source |
|---|---|---|
| worker | `WORKER` | `user_roles`, or an active `membership_roles` row (site-scoped allowed) |
| supervisor | `SITE_SUPERVISOR` | same |
| safety | `SAFETY_MANAGER` | same |
| admin | `ORG_ADMIN`, `SYSTEM_ADMIN` | company-wide grants only; a site-limited grant never makes an Admin |

Access also requires: account `ACTIVE`, not deleted, first-login password already changed, and for membership grants an `ACTIVE` membership in an `ACTIVE` organization (and an `ACTIVE` site of that organization for site-scoped grants). Disabling a user ends the session on the next request.

## Server mode (phase 3b)

Set `Auth:Mode` to `server` (appsettings, user-secrets or `Auth__Mode` environment variable). Default is `local`, so nothing changes for the browser-local prototype until the data APIs exist (phase 4).

In server mode:

- **Pages:** `/worker/`, `/supervisor/`, `/safety/` and `/admin/` are served only to a signed-in, active account with the matching live role grant. Anonymous: redirect to `/auth/login/?reason=sign-in-required`. First-login account: redirect to the password page. Wrong role: redirect to the account's own dashboard, or 403 if it has no role. Disabled account: signed out and redirected. Without a database the workspaces answer 503 (fail closed). Public pages, `/shared`, `/assets` and `/auth` stay public.
- **Cookies:** `safepermit_mode=server` (not secret; tells the pages the server is the authority) and `safepermit_identity` (readable display copy: name, email, role labels, workspaces; no secret, decides nothing; removed on sign-out). Access is decided only by the HttpOnly `safepermit.auth` cookie and the live database.
- **Browser code:** `shared/js/account-onboarding.js` and `auth/login/demo-auth.js` switch to the API: sign-in, sign-out (`safepermit:signout` is cancelled so the logout call finishes first), first-login password (`POST /api/auth/set-initial-password`, new password only; it must differ from the temporary one), change password. Quick-role buttons and demo notes are hidden. Changing the sign-in email is not available in server mode yet. The browser-local directory (`listUsers`) is empty in server mode.
- **Sessions end immediately** when an account is disabled, its password is reset or its role is changed (the security stamp is checked on every request).

### Employee API (company Admin with `user.manage`; installer admin and own account protected)

| Method and path | Purpose |
|---|---|
| `GET /api/admin/users?q=&role=&status=&page=` | Directory, 50 per page. |
| `POST /api/admin/users` | `{ fullName, email, role, siteId? }`. Role is `WORKER`, `SITE_SUPERVISOR`, `SAFETY_MANAGER` or `ORG_ADMIN` (never `SYSTEM_ADMIN`; no company id). Optional active site gives a site-scoped role; its membership is derived from the site. Returns `{ user, temporaryPassword }` once (`Cache-Control: no-store`); the account must change it at first login. 409 for an existing email. |
| `PUT /api/admin/users/{id}/role` | Replaces the company-wide product role. |
| `PUT /api/admin/users/{id}/status` | `ACTIVE` or `DISABLED`. |
| `POST /api/admin/users/{id}/reset-password` | New one-time temporary password; first-login flag set again. |

## Not done yet (be explicit)

- **Server mode is not usable for the day-to-day workflows yet.** Tasks, permits, safety records and settings still read the browser-local data (including its local worker list), so with `Auth:Mode=server` the pages open and sign-in works, but assigning workers to tasks and the other local-data features have nothing to work with until phase 4 moves them to the server. That is why the default stays `local`.
- The Admin **Users page** (`admin/users/`) still manages browser-local accounts; its server-backed version (using the employee API above) is not written yet. The API is tested; the page is not switched.
- Login page placeholders still show demo text (`worker@demo.com`); demo cleanup is phase 5.
- Resource-level authorization (this company/site/assignment/permit) belongs to the permit services of phase 4. Policies here say which workspace an account may enter.
- The Platform Owner sign-in is a separate identity and boundary and is not part of this phase.
- The permission keys in `ReferenceDataSeeder` are a **proposed** vocabulary derived from `AGENTS.md`; review before relying on them.
- Cookie data-protection keys must be preserved across restarts and shared across instances in production. Script URLs carry `?v=13.10.0`; bump it when deploying so browsers fetch the changed files.

## Verified (2026-11-06)

- `dotnet test tests/SafePermit.Web.Tests` (25 tests): the real app against a throwaway SQL Server database created from the migrations and dropped afterwards (`SafePermit_Dev` is never touched). Covers generic credential errors, HttpOnly cookie, no secrets in responses, 401 not redirect, CSRF required, lockout, first-login flows, each role opens only its workspace, disabled account loses its session at once, site-scoped grants, idempotent seeding, the first-admin command, page protection in server mode, the employee API (temporary password, role change, status, reset, protected accounts) and the identity cookie.
- `node tools/e2e-server-mode.cjs`: a real browser against the real host, SQL Server and installer command (throwaway database `SafePermit_E2E_xxxx`, dropped at the end): 17/17 checks, including anonymous redirect, demo buttons hidden, wrong password, admin sign-in, worker creation, sign-out, first-login password page and workspace separation.
