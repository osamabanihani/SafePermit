# Server-side authentication (phase 3a)

Status: **implemented and tested on the server; the static pages do not use it yet** (the browser-local sign-in in `shared/js/account-onboarding.js` and `auth/login/demo-auth.js` is still what the pages call; switching them is phase 3b). Everything below is enforced from SQL on each request: the browser's stored role, URL or workspace choice is never trusted.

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

## Not done yet (be explicit)

- **Phase 3b:** the pages still sign in with `localStorage`; switching `auth/login`, the account guard and the admin Users page to these endpoints, and deleting the browser accounts and quick-role login, is the next step. Until then the site is **not** protected by this server code.
- Employee management API (create employee with a one-time temporary password, change role, disable) is not written yet.
- Resource-level authorization (this company/site/assignment/permit) belongs to the permit services of phase 4. Policies here only say which workspace an account may enter.
- The Platform Owner sign-in is a separate identity and boundary and is not part of this phase.
- The permission keys in `ReferenceDataSeeder` are a **proposed** vocabulary derived from `AGENTS.md`; review before relying on them.
- Cookie data-protection keys must be preserved across restarts and shared across instances in production.

## Verified (2026-11-06)

`dotnet test tests/SafePermit.Web.Tests` runs the real app against a throwaway SQL Server database created from the migrations and dropped afterwards (`SafePermit_Dev` is never touched): generic credential errors, HttpOnly cookie, no secrets in responses, 401 not redirect, CSRF required, lockout, first-login password flow, each role opens only its workspace, no-role account opens nothing, disabled account loses its session, site-scoped grants (inactive site or membership refused, site-only admin refused), idempotent seeding, first-admin command (creates one admin; refused when users exist). 12 tests pass.
