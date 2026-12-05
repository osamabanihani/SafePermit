# 76 — Rollback seal correction: design

Status (2026-12-05): **design only.** No code, migration or test changed, no database accessed, nothing committed to an existing installation. Implementation is **not authorized**.

Evidence: **[T]** shown by a committed test; **[R]** read in source; **[E]** expected from SQL Server behaviour, **not tested**; **[P]** proposal.

## 1. Defect

Document 75, section 2.2. `Down` of #11 seals the empty plan tables with `sealed_by_rollback int NOT NULL` [R]. A writer that names the column and supplies a number is expected to succeed [E], and `Down` of #10 then drops that row with the table. It needs only `INSERT`. So "no insert that reported success is later removed by the rollback" (document 74, section 9.2) does not hold for such a writer.

## 2. Required property

From the commit of #11 `Down` until the table is dropped or #11 `Up` runs again: **no statement that only needs data permissions can add a row to either plan table**, whatever columns it names, however it loads, and whatever session settings it uses. Actions that need `ALTER` or higher stay outside the claim.

## 3. Proposed correction [P]

Replace the plain column with a **persisted computed column whose expression fails for every row**, on both tables:

```sql
ALTER TABLE dbo.isolation_plan_revisions
    ADD sealed_by_rollback AS (CONVERT(int, 'sealed_by_rollback:' + id)) PERSISTED NOT NULL;
-- and the same on dbo.isolation_plan_points
```

| Expectation | Basis |
|---|---|
| Adding it to an empty table succeeds, because there is no row to compute; the expression references `id`, so it should not be folded as a constant | [E], **first thing to prove** |
| An insert that omits the column must compute it and fails (conversion error, expected 245) | [E] |
| An insert or bulk load that names it is refused, because a computed column cannot be written (expected 271 for `INSERT`) | [E] |
| A conversion failure is not turned into `NULL` by `ARITHABORT` or `ANSI_WARNINGS` settings; this is why a division by zero is **not** used | [E] |
| `Up` removes it with the existing `DROP COLUMN IF EXISTS`; `DropTable` in #10 is unaffected | [E] |
| The probe is unchanged: it counts columns named `sealed_by_rollback` | [R] |
| The application cannot write while sealed, as today; it does not map the column | [R] |

An insert that selects no rows still succeeds and adds nothing.

### 3.1 Why not the alternatives

| Alternative | Reason not chosen |
|---|---|
| Keep the column, add a `CHECK` or an `AFTER INSERT` trigger | A bulk load that maps the column can skip both by default |
| `DENY INSERT` | Changes permissions; does not bind owners; must be undone reliably |
| Rename the tables during `Down` | #10 `Down` drops by name and is not to be edited |
| Hold locks across both migrations | Each migration commits separately [T] |
| Disable the clustered primary key (blocks all access) | Strong, but also disables other indexes and foreign keys, which `Up` would have to rebuild and re-validate, and makes the sealed tables unreadable to backup verification. **Fallback only**, needing its own design |

If section 3 fails any test of section 5, **stop and report**; do not fall back or weaken a check without a new decision.

## 4. How it is delivered

**Edit `Down` of migration #11 in place** [P]. A later migration cannot do it: it would be reverted before #11 and cannot change what #11 `Down` then does.

* This edits a committed migration. The slice G authorization covered adding it; **editing it needs explicit approval.** #1–#10 stay byte-identical.
* Only `Down` changes. The migration id, `Up`, the guard text, the model snapshot and the designer stay. A database that already has #11 needs no change: `Down` runs from the build in use.
* #11 is known to have been applied only to disposable test databases; the repository has no remote and nothing here installed it elsewhere. No existing database was inspected to confirm it. If it was applied anywhere else, say so before approving.
* A checkout of `3b5f3e0`, and any rollback script generated from it, keeps the old seal. Slice S must name a commit that contains the correction.

Files: the migration; `StructuredIsolationRetentionTests.cs`; wording in documents 60, 72, 74, 75, 76 and the deployment guide if needed. No application, probe, permission or tool change is expected; if one proves necessary, report it first.

## 5. Tests (disposable databases only)

| Id | Case | Pass |
|---|---|---|
| C1 | **Red first, on unchanged source:** at #10, insert naming the column; then finish the rollback | Shows the insert succeeding and the row lost. If it does not, the defect statement is wrong: stop |
| C2 | Empty rollback to #10 with the correction | The seal is added to both tables without error |
| C3 | On each sealed table: insert omitting the column; naming it with a value; `DEFAULT VALUES`; `INSERT … SELECT`; `MERGE` | Every row-producing statement fails; row count stays 0; the error names the column |
| C4 | `SqlBulkCopy`: default mapping, explicit mapping without and with the column, `KeepNulls`, `TableLock`, with and without trigger and constraint options | All fail; row count 0 |
| C5 | Sessions with `ARITHABORT`, `ANSI_WARNINGS`, `QUOTED_IDENTIFIER` off | All fail; no `NULL` is stored |
| C6 | Concurrency as T8, plus a point writer in the first two windows and a value-supplying writer in each window | No insert reports success after the rollback has passed its count; a writer before it makes the rollback refuse |
| C7 | T4, T5, T9, T10 again: reinstall, stop at #10, recovery both ways, generated rollback script with plan data and empty, interrupted script on empty tables, reinstall by script | States and reports as document 75, section 2.3 |
| C8 | Privileged bypass: drop the seal column, then insert | Succeeds; recorded as outside the claim |

Expected error numbers in the existing seal tests change from 515 to the measured number, and are asserted exactly together with the column name. This follows the changed mechanism; it is to be listed in the report, not hidden.

Then: targeted backend tests, two sequential acceptance rounds on frozen committed code, tested commit recorded, failed evidence kept, documents updated and committed locally.

## 6. What stays unchanged

No protection against `DELETE`, `UPDATE`, `TRUNCATE`, renaming or altering tables, disabling triggers, or dropping or restoring the database. No force option. Application writers other than those listed in section 5 are covered only by the argument that a persisted computed value must be computed for every stored row [E]. Permissions, older builds, later migrations and installation remain as document 75. DBA acceptance is still required; slice S stays unauthorized.

## 7. Authorization text

> I authorize the rollback seal correction of document 76: edit only `Down` of migration #11 as in section 3, with the tests of section 5 on disposable databases through the existing guarded harnesses. Write C1 first. If any test of section 5 fails because of the design, stop and report. Run targeted tests, then two sequential acceptance rounds on frozen source, record the tested commit, keep failed evidence, update the documents and commit locally. No existing database, installation, permission change on the existing instance, activation, slice S, M3-b2/M4, push or deployment. Stop afterwards.
