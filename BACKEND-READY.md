# SafePermit: backend handoff package (2026-11-05)

A clean export of the committed SafePermit frontend (branch `workflow-dead-end-fixes`, commit `9f99c3a`) with everything a backend team needs and nothing generated. It is a **static HTML/CSS/vanilla JS prototype**: all data lives in the browser (`localStorage`), there is no server, database or payment gateway, and none of its role checks are real security.

Original working copy: `SafePermit-v13.9-Worksite-Prototype/SafePermit-Cinematic-Preview` (unchanged).

## Read in this order

1. `AGENTS.md`: business and safety rules, module map, storage keys. The authoritative description of what the prototype does.
2. `README.md`, `PRODUCT.md`, `DESIGN.md`: scope, product decisions, visual system.
3. `docs/database/`: interactive database documentation (`database.html`), `README.md` with ERD/schema/tables/relations, `database.sql` (SQL Server DDL for review, **never executed**), and `database-data.js` (the model all of it is generated from).
4. `docs/BACKEND-DATA-MODEL-2026-11-04.ar.md` and `docs/BACKEND-HANDOFF-2026-10-30.ar.md`: tables, state machines and the rules a server must enforce.
5. API proposals (not deployed): `docs/API-CONTRACT-v10.json` (operations), `docs/PLATFORM-OWNER-API.proposed.json` and `docs/COMMERCIAL-API.proposed.json` (Platform Owner and billing).
6. Workflow notes: `docs/WORKER-SUPERVISOR-WORKFLOW-2026-11-02.ar.md`, `docs/PLATFORM-OWNER.ar.md`, `docs/COMMERCIAL-FRONTEND.ar.md`.
7. `docs/backend-reference/`: the historical ASP.NET Core MVC / EF Core / SQL Server reference (58-table dictionary and DDL, auth and locations contracts). Reference only; its `database.sql` is the old schema and differs from `docs/database/database.sql`.

## Layout

**Since phase 1 (2026-11-06) the whole site lives in `src/SafePermit.Web/wwwroot/`**, served by the ASP.NET Core host (`dotnet run --project src/SafePermit.Web`, health check `/healthz`). Paths below are relative to that folder, except `docs/`, `tests/` and `postman/`, which stay at the repository root and are never published.

| Path | Contents |
|---|---|
| `index.html`, `landing/`, `about/`, `contact/`, `pricing/`, `request-demo/`, `errors/` | Public site |
| `auth/` | Sign-in, first-login password setup |
| `worker/`, `supervisor/`, `safety/`, `admin/` | Company role workspaces |
| `platform-owner/` | Platform Owner commercial workspace (separate from company Admin) |
| `permit-verify/`, `roles/`, `resources/` | QR verification, role overview, guidance pages |
| `shared/` | Shared JS/CSS, components, locales (`en`, `ar`), the repository boundaries a backend replaces |
| `assets/` | Bundled fonts, images, vendor files, video |
| `data/`, `postman/` | Demo data folders, Postman mock/simulation for account email |
| `archive/classic-home/` | Frozen compatibility fixture used by tests; keep |
| `tests/` | Node + headless-browser tests and helpers (`docs/qa/phase4/source-inventory.json` is a required fixture) |

## Where a backend plugs in

The frontend reaches data only through promise-based repository objects, each replaceable before its script loads:

| Boundary | File | Replace with |
|---|---|---|
| Permits and related records | `shared/js/data-adapter.js` (`SafePermitData.repository`), `shared/js/http-repository.js`, `shared/js/api-client.js` | Authenticated permit API |
| Commercial request, billing view | `shared/js/commercial-repository.js` (`SafePermitCommercialRepository`) | Server billing endpoints |
| Platform Owner operations | `platform-owner/owner-repository.js`, `owner-access.js`, `owner-contract.js` (validated snapshot) | Owner-only server operations |
| Accounts and sign-in | `shared/js/account-onboarding.js` | Identity service (ASP.NET Identity in the reference) |

Browser keys to map (see `AGENTS.md` and the data-model doc): `safePermitSubmittedPermits`, `safePermitWorkAssignments:v1`, `safepermit:safety-suite:v1:*`, `safePermitAdminSitesAreas`, `safePermitAdminSettings`, `safePermitCommercialPreview:v1`, `safePermitBusinessPreview`. Do not migrate `localStorage` wholesale; write explicit DTO mappings.

## What the server must add (not present today)

Authentication and authorization per company, site, assignment and role; transactions with optimistic concurrency for review decisions; scheduled expiry; append-only audit; secure attachments; trusted timestamps; payment verification and webhooks (hosted checkout only, no card data); and decisions listed in `docs/database/README.md` section "Open decisions" (permit status vocabulary, where commercial data is deployed).

## Run and verify

Serve the folder over HTTP (not `file://`), for example `npx serve .` or any static server, then open `index.html`. Tests need Node 22+ and Chrome or Edge:

```bash
node --test tests/*.test.cjs
```

## What was left out of this copy

See `MANIFEST.md`: Git history, generated QA screenshots and logs, tool caches and configuration, and historical audit/QA reports and brand/example pages that no code or test uses. Nothing was deleted from the original.
