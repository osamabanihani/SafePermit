# Server data APIs (phase 4): status and roadmap

The browser-local prototype keeps every record in `localStorage`. Phase 4 replaces it with server APIs one slice at a time. A slice is done only when: the API enforces the rules, an integration test covers it, the page works against it in `Auth:Mode=server`, and a real-browser check passes. Until all slices are done the default stays `Auth:Mode=local`.

## Done

### Slice 4a: Sites and areas (2026-11-06)

| Method and path | Who | Purpose |
|---|---|---|
| `GET /api/sites?includeInactive=` | any account with a product role | Sites with their areas. Only ACTIVE ones, unless the caller is an Admin with `site.manage` and asks for `includeInactive=true`. |
| `POST /api/sites` | Admin + `site.manage` | `{ name (2-160), code (1-30), status?, description? }`. Code is stored upper-case; unique per company (`409 SITE_CODE_IN_USE`). |
| `PUT /api/sites/{id}`, `PUT /api/sites/{id}/status` | same | Edit; `ACTIVE` or `INACTIVE`. |
| `POST /api/sites/{siteId}/areas`, `PUT /api/areas/{id}`, `PUT /api/areas/{id}/status` | same | Area code is unique across the whole company (`409 AREA_CODE_IN_USE`, the rule the page always had; the database alone only enforces uniqueness per site). An area can be moved to another site. |

Page: `admin/sites-areas/` in server mode lists, adds, edits, moves and (de)activates through the API, starts empty (no sample sites), shows server errors in the form, keeps no browser copy. Verified by `SitesApiTests` and `OrganizationCreationTests` (integration) and by `tools/e2e-server-mode.cjs` (real browser, 23 checks).

Notes: the schema needs an `organizations` row; the first site creates one named "Company" (neutral, not an invented customer). Deactivating a site does not change its areas (as before). Changes are audited (`SITE_*`, `AREA_*`). Concurrent edits are detected through the row version (`409 CONCURRENT_UPDATE`).

### Slice 4b: Users page (2026-11-06)

Employee API (`/api/admin/users`, company Admin with `user.manage`):

| Method and path | Purpose |
|---|---|
| `GET ?q=&role=&status=&page=&pageSize=` | Directory (pageSize up to 500). Search covers name, email and employee ID. Each item: id, fullName, email, status (`ACTIVE`, `INACTIVE`, `BLOCKED`), mustChangePassword, lastLoginAt, roles, employeeNumber, phone, jobTitle, siteId, siteName. |
| `POST` | `{ fullName (3+), email, role, siteId?, employeeNumber?, phone?, jobTitle?, status? }`. Returns `{ user, temporaryPassword }` once. 409 `EMAIL_IN_USE`, `EMPLOYEE_NUMBER_IN_USE`; 400 `INVALID_PHONE`, `ROLE_NOT_ASSIGNABLE`, `ADMIN_NOT_SITE_SCOPED`, `SITE_NOT_AVAILABLE`. |
| `PUT /{id}` | Edits profile, role, site and status together in one transaction. The sign-in email is not editable. Role or status changes end the account sessions; a profile-only edit does not. |
| `PUT /{id}/role`, `PUT /{id}/status`, `POST /{id}/reset-password` | Finer-grained forms of the same changes. |

Mapping of the page fields to the schema (no schema change): Employee ID -> `organization_memberships.employee_number` (unique, checked by the service); Phone -> `users.phone`; Department -> `users.job_title`; Primary site -> a site-scoped `membership_roles` row (or "All Sites" = company-wide `user_roles`); the three account statuses of the page -> `users.status`. Only `ACTIVE` can sign in.

The installer administrator and the caller own account cannot be changed through this API. Because the caller is always an active Admin, the company can never be left without an active Admin through it.

Page: `admin/users/` in server mode loads the directory, adds, edits, blocks, unblocks, activates and resets passwords through the API; the add form has no password field (the server generates the temporary password, shown once in a dialog and cleared when dismissed); site options come from `/api/sites`; no sample employees; no browser copy. Verified by `UsersApiTests`, `UserProfileApiTests` (integration, 31 tests in total) and by `tools/e2e-server-mode.cjs` (33 checks).

### Slice 4c: Permit types and company settings (2026-11-06)

| Method and path | Who | Purpose |
|---|---|---|
| `GET /api/permit-types?includeInactive=` | any product role | Active types (all of them for an Admin with `settings.manage` who asks). Each: id, name, code, status, controlLevel (`STANDARD`/`HIGH`), validityHours, and the fixed rules (`safetyReview: "Required"`, checklist and risk assessment always required). |
| `POST /api/permit-types`, `PUT /{id}`, `PUT /{id}/status` | Admin + `settings.manage` | name 3-70, code 1-20 (upper-case, unique), description 10+, validity 4/8/12/24 hours, control level, status. |
| `GET /api/settings` | any product role | Company settings; defaults while nothing is saved (`isDefault: true`). |
| `PUT /api/settings`, `POST /api/settings/reset` | Admin + `settings.manage` | `{ supportEmail, defaultPermitValidity (4/8/12/24), maximumPermitDuration (8/12/24/48), notifications { reviewAssignment, returnedRejected, finalApproval, permitExpiry, expiryAlertMinutes (15/30/60/120) }, version? }`. Default may not exceed maximum; a stale `version` is a 409. |

Decisions made here (no schema surprises): the page "control level" needed a column, so `permit_types.control_level` (`STANDARD`/`HIGH`, CHECK) was added through the model and a migration (`AddPermitTypeControlLevel`, applied to `SafePermit_Dev`, verified). The maximum validity stored is `max(12, default)`. Safety review, checklist and risk assessment are fixed rules, so they are returned as constants and not stored. Settings map to `organization_settings` (task length hours, notification options JSON, alert lead minutes, support contact). Auto-expiry, decision confirmation, activation recheck and the closure note are reported as always on and never stored.

The six standard categories (electrical, hot work, height, confined space, excavation, general) are **reference data, not demo records**. They are inserted only by the installer: `dotnet run --project src/SafePermit.Web -- --seed-standard-permit-types` (idempotent by code). Without it a new installation starts with no permit types and the Admin defines its own.

Pages: `admin/permit-types/` and `admin/settings/` in server mode load, add, edit, (de)activate and save through the API; both start empty/default (no sample data), show server errors, keep no browser copy. Verified by `PermitTypesApiTests` and `SettingsApiTests` (integration, 36 tests in total) and `tools/e2e-server-mode.cjs` (42 checks).

Not yet switched: the consumers of these values (the account menu support link, task and permit forms) still read the browser-local keys; they move with slices 4d and 4e.

### Slice 4d: Tasks with planned hazards (2026-11-06)

| Method and path | Who | Purpose |
|---|---|---|
| `GET /api/tasks`, `GET /api/tasks/{id}` | worker, supervisor | A worker sees the **released** tasks they are named on; a supervisor sees their own tasks (all stages). Others get 404/403. |
| `GET /api/tasks?queue=safety` | Safety Officer | Tasks awaiting a recommendation (limited to the officer's sites if site-scoped). |
| `GET /api/tasks/workers?siteId=` | supervisor | Active workers who may work at that site. |
| `POST /api/tasks` | supervisor | `{ title<=80, description<=500, permitTypeId, siteId, areaId, plannedStartAt, plannedEndAt (ISO with offset), workerIds (1-50), hazards (1-20) }`. |
| `PUT /api/tasks/{id}` | owning supervisor | Edit scope. 409 `SCOPE_LOCKED` while a worker permit of the task is under review or approved; 409 `SCOPE_LOCKED_AFTER_RELEASE` for a change of work type, site or area after release; a recommended task whose scope changes goes back to the Safety Officer. |
| `POST /api/tasks/{id}/recommendation` `{ hazards, comment? }`, `POST /api/tasks/{id}/return` `{ comment (5+) }` | Safety Officer | From `AWAITING_SAFETY` only. A recommendation may edit the hazards (recorded as `changed`). Each answer is appended to `task_recommendations` with a snapshot. |
| `POST /api/tasks/{id}/resend` `{ hazards }`, `POST /api/tasks/{id}/release` | owning supervisor | Resend only from `RETURNED`; release only from `RECOMMENDED`. |

Stages: `AWAITING_SAFETY` then `RECOMMENDED` or `RETURNED`, `RETURNED` then `AWAITING_SAFETY` (resend), `RECOMMENDED` then `RELEASED`. Rules enforced by the server from the database: roles and their site scope (a site-limited supervisor assigns only at their site, a site-limited worker can be named only for that site), active workers/site/area/permit type, area belongs to the site, schedule (end after start, end not passed, length within the Admin maximum, default 24 h), hazard scoring (ratings 1-5, residual below 10 and below the starting score; the server computes every score). State changes are optimistic: two simultaneous decisions on one task leave exactly one winner (the other gets 409). Every change is audited.

Pages in server mode: `supervisor/assignments/` (form with work types and workers from the server, list, edit scope, release, fix and resend), the Safety Officer panel on `safety/review-queue/` (recommend or return) and `worker/tasks/` (released tasks only) run on this API through a server adapter in `shared/js/work-assignments.js` that keeps the same function names the pages use. The adapter keeps only an in-memory copy of what the server returned (nothing in `localStorage`) and sends every change to the server.

Verified by `TasksApiTests` (integration; 42 tests in total) and `tools/e2e-tasks.cjs` (13 real-browser checks across four roles: assign with hazards, a bad residual score refused, recommend, release, the named worker sees it, another worker does not).

Not on the server yet and therefore empty or inactive in server mode: the worker permit wizard that starts from a task (4e), per-worker permit status on the supervisor card (the API already returns permits by task, empty until 4e), and the notification badge counts.

## Not done yet (in the order they depend on each other)

| Slice | What moves to the server | Why this order |
|---|---|---|
| 4e | **Permits**: create-only with server-issued ids, Basic Info / Risk / Checklist validation, ordered reviews, returns and resubmission (revisions, review cycles), activation, expiry job, close, cancel | The core. Today these rules live in `shared/js/data-adapter.js` and the review pages and must be re-implemented in transactions with optimistic concurrency. |
| 4f | **Safety records**: gates, isolations (LOTO), passports, SIMOPS, stop-work cases, resume requests, incidents, corrective actions, risk register | Blockers feed activation (4e). |
| 4g | **Final work report** and its review; **notifications**, **reports/audit**, **contact messages** | Depend on permits and tasks. |

Each slice follows the same pattern as 4a (controller + rules + integration tests + page switch + browser check). When 4b-4g are done: flip the default to `server`, delete the browser-local accounts and sample data (phase 5), convert the 537 browser tests to run against the server.

## Why not one big switch

The pages call synchronous browser storage in hundreds of places and the review, approval and safety rules are implemented in the browser. Moving them means rewriting those call sites as asynchronous server calls and re-implementing the rules on the server. Doing that slice by slice keeps the site working and every step verified.
