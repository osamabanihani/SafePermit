# SafePermit academic version: delivery package (2026-12-06)

Supersedes `ACADEMIC-HANDOVER-2026-12-02.md` (kept unchanged as history). Local source only: branch `main`, not pushed, not deployed. The exact tested commit, the release-freeze acceptance and the package checksums are recorded in section 6 after the run.

This is an **academic hand-over** of the current local build. It is **not** A6 sign-off (that is the owner's decision and is not granted here), **not** HSE approval, **not** DBA approval, **not** production readiness and **not** an installation or activation of anything. No existing database, including `SafePermit_Dev` and the owner's demonstration database, was opened, inspected, migrated or changed to prepare it.

## 1. Implemented and tested code (in the source; tested on disposable databases only)

| Area | What | Main evidence |
|---|---|---|
| LEGACY permit lifecycle | Tasks, safety recommendation, release, one permit per worker, three reviews, approval separate from activation, Stop Work and controlled resume, final report, acknowledgement, closure, signed QR, platform owner, notifications, reports, audit | Reports 56 and 59; every acceptance since |
| Lists and stale views | Paged permit API (`GET /api/permits/page`); worker, supervisor, safety, admin and dashboard lists show bounded pages on the client; newest-request-wins list refresh; employee directory and report filters read every page | Document 60, sections 1 and 4 |
| Accessibility and sign-out | Shared skip link; a request in flight at sign-out cannot restore the session | Document 60 |
| Interim policy rules chosen by the owner (G02, G03, G04) | A mandatory NA needs a written reason; a 1 to 1 residual risk is accepted when the start is already 1 (permit hazards only); a permit type flagged `requiresGasTest` (admin, audited, default off) needs a verified safety gate before the Safety stage | Document 60, section 3. Owner choices, **not** HSE approval |
| Closed-permit report history (R1) | The worker sees the stored final report and its earlier versions read-only | Document 60 |
| SIMOPS advisory M0/M1 | Read-only advisory overlap evaluation for Safety and Admin; no writes, scan and blockers unchanged | Documents 60, 65 |
| LOTO honesty (M3-a) and isolation verify/release (M3-b0) | The evidence panel states what is and is not recorded; verify/release require the expected record version and commit with their audit row | Documents 60, 70 |
| Durable SIMOPS notices (M2) | Background evaluator and stored per-recipient notices; migration #9 `AddSimopsAdvisoryNotices` | Documents 68, 69 |
| Structured isolation plan (M3-b1) | Draft, record and read revisions, earlier revisions, LEGACY response contract, retention guard; migrations #10 and #11 | Documents 70, 72, 74, 76 |
| Installer and runtime verification (slice S) | `tools/SafePermit.Install`: plan, artifact, inspect, apply, verify, five-block `verify-runtime` (explicit `--r8`, operator-supplied `--service-report`), snapshot, soft-rollback check; S5-1 and S8-1 | Documents 77 (section 8.6), 78 |
| Test infrastructure | Fail-closed application host for the harness; acceptance runner with lock and source-drift check | Document 72, section 9; `TESTING-POLICY.md` |

## 2. Needs migrations or configuration; not verified on the existing installation

The chain has eleven migrations: #1 to #6 are LEGACY; #7 `AddInertPtwPolicies` (S4), #8 `AddPtwReadinessFoundation` (S5), #9 durable M2, #10 and #11 the structured isolation plan and its retention guard. According to the earlier reading in report 50 the owner's database held the six LEGACY migrations only; that was **not re-checked** for this hand-over, so nothing here states its current state.

| Feature | Requires | State |
|---|---|---|
| S4 / S5 policy and readiness foundation | #7, #8 | Not installed anywhere outside disposable databases |
| Durable SIMOPS notices (M2) | #9 | **`SimopsAdvisory:Durable:Enabled` defaults to `true`.** Without the tables the page reports the capability as not installed; once the tables exist the first start can begin processing. Set it to `false` before any installation; install and activate only under separate approval (documents 68, 69) |
| Structured isolation plan (M3-b1) | #10, #11, `Safety:StructuredIsolation:Enabled` (default `false`) | Installation only by the verified tool after the approvals of document 77, section 7; activation needs `verify-runtime` to reach `RUNTIME_CHECKS_COMPLETE` for a really separate service identity under the DBA's R-8 decision. Never reached here |

Nothing in this package installs, migrates or activates any of these. **M2 and M3-b1 are not installed or activated anywhere.**

## 3. Available for the committee demonstration

On a database that holds the six LEGACY migrations, with the default configuration: everything in section 1 that needs no later migration, that is the LEGACY lifecycle and its pages, the list and stale-view fixes, the skip link and sign-out fix, the G02/G03/G04 interim rules (the gas-test flag is off until an admin sets it on a permit type), R1, the read-only SIMOPS advisory panel, and the M3-a and M3-b0 behaviour. The durable notices page and the structured isolation plan report themselves as unavailable there; the LEGACY isolation contract is unchanged (S5-1). The test suites exercise this behaviour on disposable databases, including a disposable database held at earlier migrations; **it was not run against the owner's existing database for this hand-over.** A presenter demo on a new `SafePermit_Demo_*` database is described in `DEMO-SETUP.md` and needs its own approval.

## 4. Owner decisions and unresolved release requirements

| Item | Status (unchanged by this hand-over) |
|---|---|
| A6 sign-off | **Not granted.** Owner's decision; a release requirement, not an optional item |
| Screen-reader pass; independent Arabic review | Deferred by the owner's decision (document 60, V1; `FINAL-HANDOFF.ar.md` section 9). The owner accepted the current wording for the local demonstration only; texts added since (G02 prompt, SIMOPS, M3-a, M3-b1, installer) are not independently reviewed |
| Phone camera QR scan and printing; Firefox and Safari; a real 8-hour session lapse | **Not done**; recorded as unverified, not as passed |
| HSE decisions G02 (who may allow NA), G03 (task hazards), G04 (readings, limits), G05, G06 | Open; interim owner rules are not HSE approval |
| DBA R-8 decision; real service identity; S5-2, S8-2, S8-3; approvals of document 77, section 7 | Open; deferred industrial work |

## 5. Known limitations

* Operational AI is disabled; no live Stripe, Zoom or email calls were made.
* A 409 after a lost commit acknowledgement on isolation verify/release does not prove the operation failed; the user must reread the record. Gate verification may share the pattern (unconfirmed).
* An omitted `expectedVersion` on isolation verify/release is a 400 (contract change).
* Server-side paging of the full permit list at page load, and a few small lists (G07-c), remain open.
* Attachments are metadata only (L1). D2 is an isolated prototype; D3 transitions are not built.
* Gates and Stop Work lists still return decider names to workers and supervisors.
* No real-device, phone-camera or screen-reader evidence. No industrial certification, DBA or HSE approval.
* Earlier disposable test databases on the development instance, including `SafePermit_Test_4c1d3c58`, were not examined or removed (needs approval).
* A full acceptance takes about 3.5 hours for two rounds; a sleep, lid closure or reboot interrupts it (`acceptance-04` of slice S).

## 6. Final acceptance and package

*Recorded after the release-freeze run on the candidate commit that contains this file.*

## Run it

Prerequisites: Windows, .NET 10 SDK, Node.js 22+, a local SQL Server instance, Windows PowerShell 5.1, Chrome or Edge. The SQL connection string and `Qr:SigningKey` are kept outside the repository and are not in the package.

```powershell
dotnet tool restore
dotnet restore SafePermit.slnx
dotnet build SafePermit.slnx -c Release --no-restore
```

Acceptance uses only guarded disposable databases that it creates and drops: `node tools/test-acceptance.cjs --out <new folder> --concurrency 1,1` (`docs/deployment/TESTING-POLICY.md`, level R). Do not run setup, `database update`, seed or the installer against an existing database. Presenter material: `COMMITTEE-GUIDE.ar.md`, `FINAL-HANDOFF.ar.md`, `COMMITTEE-PRESENTATION.ar.md`.
