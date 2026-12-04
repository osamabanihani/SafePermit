# 74 — Slice G (retention guard): authorization package

Status (2026-12-04): sections 1–8 were written as a **review only** package. Slice G engineering was then authorized with the conditions of section 9. Read at HEAD `490640c21883cdf7a1f55e3afbbc28749ca36205`. No database was accessed. One check generated a rollback script of existing migrations to a scratch file (`dotnet ef migrations script`, no connection). Builds on document 72, sections 1–3; where this document differs, it says so.

Evidence: **[V]** read in source or generated output; **[C]** expected, to be confirmed by a named test; **[P]** proposal.

## 1. Current state [V]

* Migration #10 `20261202214849_AddIsolationPlanRevisions`: `Down` drops `isolation_plan_points`, then `isolation_plan_revisions`, with no check.
* Plan data is two tables only. Drafts, recorded and discarded revisions are rows of `isolation_plan_revisions` told apart by `status`; points are in `isolation_plan_points`.
* The availability probe (`StructuredIsolationInfrastructure`) requires the tables, columns, unique indexes and the #10 history row.
* The generated rollback script wraps **each migration in its own transaction** (`BEGIN TRANSACTION … COMMIT; GO`). Whether `database update` and `IMigrator` in EF 10.0.14 do the same is **[C]**.

## 2. Proposed objects [P]

One forward, hand-written migration #11 `<timestamp>_AddIsolationPlanRetentionGuard`. No model or snapshot change beyond tooling output. #1–#10 are not edited.

| Object | Created by | Behaviour |
|---|---|---|
| Database DDL trigger `TR_isolation_plan_retention` (`FOR DROP_TABLE`) | `Up` | For `dbo.isolation_plan_revisions` or `dbo.isolation_plan_points`: rolls back and throws **51030**, empty or not. Other tables unaffected |
| DML trigger `TR_isolation_plan_revisions_sealed` (`AFTER INSERT` on revisions) | `Down`, only after the emptiness check passes | Throws **51031**. Dropped together with the table by #10 `Down`. **Addition to document 72** (section 4) |

`Up` must be re-runnable (`CREATE OR ALTER`, `ENABLE TRIGGER`, remove any seal), created through `EXEC` so the idempotent script works, with `QUOTED_IDENTIFIER ON` because the trigger reads `EVENTDATA()` [C].

`Down`, with `SET XACT_ABORT ON`, in order: lock revisions then points (`TABLOCKX, HOLDLOCK`); if either holds any row throw 51030; create the seal; drop the DDL trigger.

## 3. Behaviour

| Situation | Result |
|---|---|
| Any row of any status, or any point; target ≤ #10 | #11 `Down` throws 51030; trigger, tables, rows and history stay [C] |
| Drafts only, or discarded revisions only | Same refusal. Drafts, recorded revisions, discarded revisions and points are all protected **against table removal** |
| Row edits or deletes | **Not protected** (decision R-4). The application's own draft editing is unaffected |
| Empty tables, target ≤ #9 | #11 `Down` seals and removes the guard; #10 `Down` drops the empty tables; reinstall works |
| Empty tables, target exactly #10 | Guard gone, tables sealed, #11 row gone, feature unavailable. Applying #11 again restores it |
| Empty tables, manual `DROP TABLE` or rollback from a checkout without #11 | Refused: the DDL trigger does not count rows |
| `database update AddEmailOutbox` or S5 target with plan data | Refused at the first step (#11), so M2, S4 and S5 are not reverted [C] |

### 3.1 `Down` ordering

EF reverts newest first, so #11 `Down` runs **before** #10 `Down` and necessarily removes the guard before the tables are dropped. Therefore:

1. #11 `Down` itself refuses while any row exists; the guard is never removed from a populated installation by this path.
2. With separate transactions, a row written between the two commits would be destroyed by #10. Document 72 did not cover this window. The seal closes it without editing #10. Requiring the #11 row (decision R-3) and stopping the application are not enough alone: a request already past the probe could still write.
3. A future migration #12+ is reverted before #11 refuses; those earlier reverts may persist [C]. Not covered by a test in this slice, because no #12 exists.

### 3.2 Bypasses and privileges

| Bypass (stays possible) | Needs |
|---|---|
| Disable or drop either trigger, then remove | `ALTER ANY DATABASE DDL TRIGGER` / `ALTER` on the table |
| `sp_rename` a plan table, then drop it under the new name [C] | DDL rights |
| `DELETE` or `UPDATE` of rows | **The runtime login**, which has `db_datawriter` [V `deploy/sql/least-privilege-login.sql`] |
| `TRUNCATE` of points; `ALTER TABLE … DROP COLUMN` | `ALTER` on the table |
| `database drop`, `DROP DATABASE`, restore of an older backup, storage loss | Server or database administration |
| Rollback script run without stop-on-error: data should survive, but later batches may delete history rows [C] | Operator error |

Installing needs `ALTER ANY DATABASE DDL TRIGGER` besides table DDL; the template migration login (`db_owner`) covers it, the runtime template has no DDL rights. **No existing login or permission was inspected.** The recovery tool's schema manifest reads `sys.triggers` (presence and disabled state) but, from its queries, appears not to capture a database trigger's text [V query; C].

### 3.3 Missing guard

The probe additionally requires the #11 history row (decision R-3).

| Switch | #11 row | Result |
|---|---|---|
| Off | any | `DISABLED`; no probe query |
| On | missing | `SCHEMA_MISSING`: structured reads say unavailable (reason only to the Safety Officer and company administrators), writes answer 503 `STRUCTURED_LOTO_UNAVAILABLE`, evidence shows the reason to the same roles only |
| On | present | Available, **even if the trigger was later disabled**; the trigger is an operator check, not a runtime check |

LEGACY isolation list, verify, release, gates and permits do not depend on the probe and stay as they are. A database holding #10 data without #11 would hide that data in the feature until #11 is applied; it is not deleted.

### 3.4 Compatibility

* **Release A (#1–#6):** `database update` would install #7–#11, all five. Slice G adds no standalone path (slice S, decision R-2). `tools/demo-setup.cjs` still targets `AddEmailOutbox`; its excluded-migration list must name #11 [V `demo-lib/target.cjs`, `tests/demo-setup.test.cjs`; **missing from document 72 section 5**].
* **Durable M2:** #11 has no schema dependency on M2. Because history is linear, an **EF rollback of M2, S4 or S5 would be refused whenever plan data exists**. M2's switch-off and its standalone rollback script (document 68) remain; the script must be shown to still work beside the DDL trigger [C]. M2 tables get **no** protection from this guard.
* **Standalone-installed M2 on #1–#6:** `database update` applies #7, #8, #10, #11.
* **Deployment check:** `--verify-deployment` reports #11 as pending until applied.

### 3.5 Soft rollback and identity visibility

Switch off and restart; keep tables, rows, history and audit rows. Switching on shows the same data.

| Rollback | Plan recorder and creator names | Legacy isolation list verifier names |
|---|---|---|
| Current build, switch off | Not shown (structured reads unavailable) | **Restriction stays**: administrators and the site's Safety Officer only. The code does not depend on the switch [V `SafetyController`] |
| Older build `9f219a21` | Not shown (no feature) | **Shown to Workers and Supervisors again** [V diff] |

Gate and Stop Work decider names are unchanged either way. The evidence pack's isolation items carry no names [V]. Slice G does **not** choose a supported older build (decision R-6).

## 4. Smallest coherent implementation [P]

| File | Change |
|---|---|
| `src/SafePermit.Data/Migrations/<ts>_AddIsolationPlanRetentionGuard.cs` + designer | Section 2 |
| `src/SafePermit.Web/Permits/StructuredIsolationInfrastructure.cs` | Require the #11 history row |
| `tools/demo-lib/target.cjs`; `tests/demo-setup.test.cjs` message | Name #11 as excluded |
| `tests/SafePermit.Web.Tests/StructuredIsolationRetentionTests.cs` (new) | Section 5 |
| `PtwReadinessMigrationTests.cs`, `SimopsDurableInstallationTests.cs`, `tests/server/ptw-readiness.test.cjs` | Newest-migration, pending-list and count expectations (10→11; pending +1). Any further one found by the run is reported |
| `README.md`, `AGENTS.md`, `docs/SERVER-DATA-API.md`, `docs/deployment/DEPLOYMENT-GUIDE.md` | Targeted update is a rollback; soft rollback; guard, bypasses, required permission. Correct the stale migration counts (README "eight", AGENTS "nine") |
| Documents 60, 72, 74 | Result and limits |

Not included: row-level triggers, force flag or override, standalone scripts, a synthetic #12, starting an older build.

## 5. Deterministic tests (disposable databases only)

T2 is written first and must fail on current source. Every refusal compares a before/after manifest: history rows, plan schema, triggers with enabled state, row counts, revision ids/statuses/`content_hash`, point rows, plan audit rows.

| Id | Case | Pass |
|---|---|---|
| T1 | Empty database to head | Guard present and enabled, no seal; probe available |
| T2 | Only recorded; only draft; only discarded; with points; target M2 | 51030; manifest identical |
| T3 | Populated; targets S5 and `AddEmailOutbox` | 51030; nothing reverted |
| T4 | Empty; target M2; reinstall | Tables and triggers gone, then restored |
| T5 | Empty; target exactly #10 (the between-migrations window) | Insert fails 51031; probe `SCHEMA_MISSING`; reapplying #11 removes the seal |
| T6 | #10 `Down` SQL or manual `DROP TABLE` while guarded, empty and populated | 51030 |
| T7 | Unrelated table drops; document 68 rollback script with plan data | Succeed; plan manifest identical |
| T8 | Uncommitted insert held open while `Down` starts; wait until it is observed blocked; commit | `Down` refuses; row kept. No sleep-based timing |
| T9 | Generated rollback script with and without stop-on-error | Rows survive; history outcome recorded; recovery by reapplying shown or reported as manual |
| T10 | Idempotent forward script through `sqlcmd`, with and without `-I`; run twice | Guard works, or the required option is documented. (#10's filtered indexes may already require `-I` [C]) |
| T11 | #11 row missing, switch on and off | Section 3.3; LEGACY contract equals the golden baseline |
| T12 | Soft rollback: store plans, switch off, legacy verify/release, switch on | Plan manifest identical; name visibility as section 3.5 |
| T13 | Bypasses: disable trigger, rename then drop, `TRUNCATE` points, `DELETE` | Demonstrated and recorded as unprotected |

Then two sequential acceptance rounds on frozen committed code per `AGENTS.md`, with the tested commit and host records; failures preserved and investigated; no weakened assertion or raised timeout; documentation committed separately.

## 6. Decisions

Case ids in document 72 section 3 also start with "R-"; below, R-n means a **decision** of section 7.3.

| Decision | Blocks G? | What is asked now |
|---|---|---|
| **R-1** guard as forward #11 with DDL trigger | **Yes** | Owner approval to author and test on disposable databases, including the seal. Document 72 names Owner + DBA: DBA acceptance is proposed as a condition of any existing database, not of authoring. The owner must accept that split or obtain DBA approval first |
| **R-3** unavailable without the #11 row | **Yes** | Owner: yes or no |
| **R-5** no force flag or override | **Yes** (fixes `Down`) | Owner: yes for G. DBA concurrence stays open before installation |
| R-2 Release A path | No (slice S) | Nothing |
| R-4 row-level protection | No | Nothing; stays unprotected |
| R-6 supported rollback build | No | Nothing |
| R-7 backup, retention, export | No | Nothing; needed before real data |
| R-8 runtime login without DDL | No | Nothing; needed before installation |

## 7. Three separate things

**A. Can be authorized now (engineering, disposable databases):** sections 2, 4 and 5.

**B. Needs a separate approval (any existing database):** named instance and database (`SafePermit_Dev` stays untouched); exact migration list or script hash; DBA approval including the database-level trigger and permission; R-8; backup and rehearsed restore; maintenance window with the application stopped; before/after manifests and stop conditions. Activation, application rollback and data destruction are each separate again (document 72, section 7).

**C. HSE:** **no HSE decision blocks authoring or testing G.** The guard protects stored data; it defines no isolation rule, gate, verification or work permission. HSE becomes relevant for how long recorded plans must be kept and who may approve destroying them (part of R-7), and for any later activation or rule that makes a plan affect work (document 72, section 7.1). Passing G is not HSE approval.

## 8. Authorization text

> I authorize slice G only, as defined in document 74, sections 2, 4 and 5. I approve R-1 (forward migration #11 with the DDL trigger and the `Down` seal, for authoring and testing on disposable databases; DBA acceptance required before any existing database), R-3 (feature unavailable without the #11 row) and R-5 (no force or override). Historical migrations are not edited. Apply migrations only to disposable databases created and dropped by the guarded harnesses. Run targeted tests, then two sequential acceptance rounds on frozen source, record the tested commit, keep failed evidence, update documents 60, 72 and 74, and commit locally. Do not implement S, access `SafePermit_Dev` or any existing database, activate features, start M3-b2 or M4, push or deploy. Stop after G.

## 9. Authorization and acceptance conditions (2026-12-04)

The owner authorized slice G **engineering implementation and disposable-harness testing only**: R-1 (additive forward migration, no historical edit), R-3 (unavailable when the protection is absent **or cannot be verified**) and R-5 (no application-level force or override). DBA acceptance is still required before installation on any existing database; the authorization is not independent DBA approval. The following conditions were added before implementation and override sections 2–5 where they are stricter.

### 9.1 Actual protection is verified

* A history row alone is insufficient. The probe must read the guard itself: database-level trigger present, enabled, bound to `DROP_TABLE` only, and its stored definition equal to the expected version (whitespace and line endings normalised); no seal present.
* A missing, disabled, altered or unverifiable guard, or a present seal, is never healthy. The probe reports which.
* The privileges needed to see the guard, and what the check cannot establish, are documented. No privilege is granted and no account is changed on the existing SQL instance.
* LEGACY operations do not depend on the result.

### 9.2 The seal is a design to validate

* Rollback is exercised through the actual `dotnet ef database update` path and through a generated script, on disposable databases.
* A concurrent writer is placed before the empty check, between the check and the end of the guard removal, and between guard removal and table removal, using observed lock blocking. A sleep is never the proof.
* Pass: no insert that reported success is later removed by the rollback.

### 9.3 Data and scope

* Any plan revision or point (draft, recorded, discarded) refuses removal.
* Covered: empty rollback, reinstall, a failed transaction and a partly executed rollback. The seal must not persist unreported in a supported state or block recovery without a stated condition. **If these cannot be met, stop and report the blocker; do not weaken the protection.**
* Not in scope: row-level `DELETE`/`UPDATE` protection, M2 tables, any guarantee against privileged administrators.

