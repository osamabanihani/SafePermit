# 69 — Durable M2: migration, deployment review and rollback plan (for separate approval; NOT executed)

Status: **prepared 2026-12-01, not approved, not executed.** No migration has been applied to any existing database (not `SafePermit_Dev`, not a demo database). The migration was installed only on throwaway `SafePermit_Test_*` / `SafePermit_T_*` databases created and dropped by the test harnesses. Design and behavior are in [68](68-simops-advisory-m2.md).

## 1. What would be installed
Migration `20261201113604_AddSimopsAdvisoryNotices` (EF Core, additive). Reviewed SQL: [68-simops-advisory-m2-durable.sql](68-simops-advisory-m2-durable.sql); rollback SQL: [68-simops-advisory-m2-durable-rollback.sql](68-simops-advisory-m2-durable-rollback.sql).
- Creates `simops_advisory_notices` and `simops_advisory_scope_state` with their primary keys, two foreign keys each to existing tables (`organizations`, and `users` for notices), two check constraints, three indexes (one unique: `UX_simops_advisory_notices_recipient_pair`).
- Does **not** alter, rewrite, backfill or lock any existing table; inserts no rows (no seed, no permission, no role link). No existing module reads the new tables.
- Release A (the six LEGACY migrations through `AddEmailOutbox`) is unaffected: it does not receive this migration, and the application keeps running without it (the durable capability reports `SCHEMA_MISSING`; see 68 section 7). `tools/demo-lib/target.cjs` now lists `AddSimopsAdvisoryNotices` as excluded from the demo target.

## 2. Deployment review checklist (each step needs its own approval)
1. Name the exact SQL Server instance and database to receive it, and confirm it is **not** `SafePermit_Dev` and not a database whose data must be preserved without a restorable backup.
2. A current backup of that database exists and its restore has been rehearsed by the owner (backup/restore are not performed by this work).
3. Read the SQL file above; confirm it matches `dotnet ef migrations script 20261108192251_AddPtwReadinessFoundation 20261201113604_AddSimopsAdvisoryNotices` (generation does not connect to a database).
4. Apply the migration with the approved method (`dotnet ef database update` with `SAFEPERMIT_CONNECTION` set for that one command, or the SQL script) **before** starting the new application version. The application does not create schema at runtime.
5. Start the new version. The worker (`SimopsAdvisory:Durable:IntervalSeconds`, default 15) finds the tables and performs the **first activation**: it records the activation moment and stores every pair that already exists as a read `BASELINE` notice (nobody is flooded). Only pairs that appear after that are announced.
6. Verify: `GET api/safety/simops/notices` as a Safety Officer reports `status.code` `CURRENT`; one system audit entry `SIMOPS_ADVISORY_NOTICES_UPDATED` exists; a new overlapping pair produces a notice within about one interval.
7. Choose per environment: `SimopsAdvisory:Durable:Enabled=false` keeps the code but switches the capability off (the page then shows a clearly labelled live check that is not saved).

## 3. Rollback plan
- **Soft (preferred, no schema change):** set `SimopsAdvisory:Durable:Enabled=false` (or `IntervalSeconds=0` to stop only the worker) and restart. Stored notices stop being created and read; everything else is unchanged. Nothing is lost.
- **Hard (drop the tables):** run the rollback SQL, which removes only `simops_advisory_notices` and `simops_advisory_scope_state` and their `__EFMigrationsHistory` row. This **destroys the stored notices and read marks**; they are derived data and are rebuilt from live permits (as a new baseline) the next time the migration is applied. It touches no permit, conflict, approval, gate, isolation or audit data. Audit entries already written (`SIMOPS_ADVISORY_NOTICES_UPDATED`) stay (audit is append-only by policy).
- If the application version is rolled back to one that does not know the tables, the extra tables are inert; no code reads them.
- The EF `Down` method does the same drop; it was exercised on a disposable database by the tests (migrate down to `AddEmailOutbox` and back up).

## 4. Risks and how they are handled
| Risk | Handling |
|---|---|
| Worker runs in every application instance | A short lease (`lease_owner`/`lease_until`) plus an optimistic-concurrency `version`; tests cover two competing workers, a stale worker that lost its lease, and a crashed worker. |
| Duplicate notices | Unique index `(recipient_id, pair_fingerprint)`; duplicate delivery tested. |
| Evaluator stops | `checked_at` heartbeat: the page reports `UNAVAILABLE` (not running) or `FAILING` (last pass failed, back-off up to 5 minutes) instead of showing a list as current. |
| Large data | Same bounds as the on-demand advisory (1000 live permits, 200 pairs). When coverage is limited the evaluator does not mark a pair as ended just because it is missing from a partial list, and the page states that coverage is limited. |
| Recipients | Active accounts holding the Safety Officer role only (company-wide or site-scoped; site scope is checked again when notices are read). Admin, System Admin, Platform Owner, supervisors and workers receive nothing. |
| Safety boundary | The pass never creates or changes a `SimopsConflict`, permit, approval, gate, isolation or stop-work/resume; it writes only the two new tables and one system audit entry per pass that changed something. |

## 5. Not covered
Installation on any existing database; production-like load; multi-instance deployment beyond the disposable-harness races; screen-reader and physical-device checks; the Arabic wording (unreviewed). Approving this document approves only the review steps in section 2, not any change to safety policy.
