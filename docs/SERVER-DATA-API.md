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

## Not done yet (in the order they depend on each other)

| Slice | What moves to the server | Why this order |
|---|---|---|
| 4b | **Users page** (`admin/users/`) onto `/api/admin/users` (API exists and is tested; the page still manages browser-local accounts) | Task forms need the server's worker list. |
| 4c | **Permit types** and **company settings** (`admin/permit-types`, `admin/settings`) | Tasks and permits read them. The page fields (validity hours, risk-assessment flag, notifications) only partly match the `permit_types` / `organization_settings` columns, so the model needs a decision first. |
| 4d | **Tasks**: create with named workers and planned hazards, safety recommendation / return / resend / release, worker visibility (`safePermitWorkAssignments:v1`) | Rules in `AGENTS.md` ("Planned hazards on a task"); tables `tasks`, `task_workers`, `task_hazards`, `task_recommendations`. |
| 4e | **Permits**: create-only with server-issued ids, Basic Info / Risk / Checklist validation, ordered reviews, returns and resubmission (revisions, review cycles), activation, expiry job, close, cancel | The core. Today these rules live in `shared/js/data-adapter.js` and the review pages and must be re-implemented in transactions with optimistic concurrency. |
| 4f | **Safety records**: gates, isolations (LOTO), passports, SIMOPS, stop-work cases, resume requests, incidents, corrective actions, risk register | Blockers feed activation (4e). |
| 4g | **Final work report** and its review; **notifications**, **reports/audit**, **contact messages** | Depend on permits and tasks. |

Each slice follows the same pattern as 4a (controller + rules + integration tests + page switch + browser check). When 4b-4g are done: flip the default to `server`, delete the browser-local accounts and sample data (phase 5), convert the 537 browser tests to run against the server.

## Why not one big switch

The pages call synchronous browser storage in hundreds of places and the review, approval and safety rules are implemented in the browser. Moving them means rewriting those call sites as asynchronous server calls and re-implementing the rules on the server. Doing that slice by slice keeps the site working and every step verified.
