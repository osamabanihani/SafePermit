# 77 — Slice S: installing the structured isolation plan schema

Status (2026-12-06): **engineering and disposable-database testing only**, under the owner's authorization. No existing database was accessed. Nothing is installed or activated anywhere. This document is not DBA or HSE approval, independent review or production readiness. Verification results are in section 8.

It replaces, for slice S, the standalone-script idea of document 72 (sections 1.3 and 5). The design it implements is document 75, section 4, with the corrected seal of document 76.

## 1. What was built

| Item | Content |
|---|---|
| `tools/SafePermit.Install` | Console tool. Commands: `plan`, `artifact`, `inspect`, `apply`, `verify`, `verify-runtime`, `snapshot`, `soft-rollback-check` |
| Application | One read-only check mode, `--check-installation-switches` |
| Migrations | **None changed.** The tool installs the existing chain up to #11 from the idempotent script |

The tool has no rollback, force, repair, clean-up, database-creation, permission or activation command. It does not install a subset of the chain and has no standalone SQL.

## 2. Target and artifact

**Target.** `--server` and `--database` are required; neither has a default. `SafePermit_Dev`, `master`, `model`, `msdb`, `tempdb` and names outside letters, digits and underscore are refused before any connection. The database reached must report the requested name. Authentication is Windows authentication of the identity running the tool; SQL authentication for the installer is not supported.

**Artifact.** `artifact` requires a clean checkout (`src`, `tools`) whose commit equals the one embedded in the build, and writes the forward script and `manifest.json` (commit, migration list, SHA-256 of the script and of the two application assemblies).

**The forward script alone does not identify the correction.** Migration #11 of `3b5f3e0` and the corrected one have the same identifier and the same forward script; only `Down` differs, and `Down` runs from the build in use. Provenance therefore rests on all of:

* the build's generated forward script **and** its #11-to-#10 rollback step matching content hashes pinned in the tool; a rollback step containing the plain `int NOT NULL` seal is refused as `UNCORRECTED_SEAL`;
* one commit in the approval, the manifest and the build;
* the script file matching the approved SHA-256 and the pinned content;
* the application assemblies matching the approved SHA-256. Before any application check mode is started, both assemblies must carry the tool's commit.

The tool cannot recognise a build that was altered and whose hashes were then approved, other than through these pins; the approver is responsible for the commit.

## 3. Starting states

| Observed | `apply` |
|---|---|
| No objects and no history table | Installs #1–#11 |
| History exactly #1–#6, #1–#7, #1–#8 or #1–#9, schema as this build creates it | Installs the remainder, which the approval must list one by one |
| #1–#11, schema and guard as expected | Verification only; no script is run |
| #1–#10, no seal (failed installation) | Only with `"recovery": "UNSEALED_10"` and no plan rows |
| #1–#10, corrected seal on both tables (interrupted empty rollback) | Only with `"recovery": "CORRECTED_SEAL_10"` and no plan rows |
| #1–#10 with any other seal, including the plain column of `3b5f3e0` | Refused (`UNRECOGNIZED_SEAL`); nothing is repaired |
| #1–#10 with plan rows | Refused (`PLAN_ROWS_AT_10`); **no policy exists for this** |
| Fewer than six migrations, gaps, unknown or later identifiers, objects without history, unexpected database triggers or seals, a schema that differs in any catalogued object | Refused |
| Not SQL Server major version 17 with compatibility level 170, read-only database, other sessions, or an installer that cannot create tables, manage database triggers, read definitions or see sessions | Refused |

An extra index or column added by anyone makes the schema differ and is refused.

## 4. Procedure

Every step on a real database needs its own approval (section 7). The database must already exist.

```powershell
dotnet build SafePermit.slnx -c Release
```

```powershell
dotnet run --project tools/SafePermit.Install -c Release --no-build -- artifact --repository . --app src/SafePermit.Web/bin/Release/net10.0 --out <new folder>
```

```powershell
dotnet run --project tools/SafePermit.Install -c Release --no-build -- inspect --server <server> --database <database>
```

The approval is a JSON file written by the operator from the `inspect` output and the manifest. Unknown fields are refused.

```json
{
  "server": "", "database": "", "serverName": "", "machineName": "", "productVersion": "", "edition": "",
  "databaseCreated": "", "recoveryModel": "", "startingHistory": [], "migrationsToApply": [],
  "commit": "", "scriptSha256": "", "webAssemblySha256": "", "dataAssemblySha256": "",
  "appEnvironment": "", "backupReference": "", "restoreRehearsal": "", "approvedBy": "", "recovery": null
}
```

`backupReference`, `restoreRehearsal` and `approvedBy` are **recorded statements; the tool verifies none of them**.

Before `apply`: stop the application and every other client, and set both switches **explicitly** to `false` in the configuration the application reads: `Safety:StructuredIsolation:Enabled` and `SimopsAdvisory:Durable:Enabled` (the second is on by default).

```powershell
dotnet run --project tools/SafePermit.Install -c Release --no-build -- apply --server <server> --database <database> --approval <file> --artifact <folder> --app <app folder> --evidence <new folder> --confirm <database>
```

`apply` verifies the artifact, the switches and the database, saves the facts and one hash per existing row, copies the verified script bytes into the evidence folder and runs them with `sqlcmd -b -I -X -x`. It then judges the database, whatever the exit code: full history, schema hash (which includes the guard's text, state and event), no seal, every earlier row unchanged, no rows beyond the S5 reference rows, and the application's `--verify-deployment` reporting all migrations applied and the guard verified. Anything else gives `FAILED`; nothing is rolled back, repaired or retried.

```powershell
$env:SAFEPERMIT_RUNTIME_CONNECTION = '<connection the service will use>'; dotnet run --project tools/SafePermit.Install -c Release --no-build -- verify-runtime --server <server> --database <database> --receipt <evidence>\receipt.json --app <app folder> --app-environment <name>
```

`verify-runtime` is a verification of the service only when run so that the connection signs in as the service's identity. The same identity as the installer gives `NOT_A_SEPARATE_IDENTITY`.

**Activation** is not part of this procedure and needs a separate approval.

## 5. Failure, rerun and soft rollback

* A failure at migration #k leaves #1…#k−1 applied. Keep the switches off, remove the cause, run `inspect`, and write a **new** approval from the observed history, with a new evidence folder. At #10 this is a recovery (section 3).
* A completed database can be approved again; it is only verified.
* **The only supported rollback is soft:** take `snapshot`, set `Safety:StructuredIsolation:Enabled=false`, restart the same build, then run `soft-rollback-check`. It confirms the switch, the unchanged schema, history and guard, and that the plan and durable-advisory tables hold exactly the snapshotted rows; other changed tables are listed. It changes nothing. Schema rollback and application binary rollback are not offered.
* Restoring a backup is outside the tool and needs its own approval.

## 6. Limitations

* Every database test ran under one integrated login that creates, owns and drops disposable databases. **No restricted installer or runtime principal was exercised.** Missing permissions are tested only as constructed facts; that SQL Server reports them so for a real principal is not shown.
* The switch check reads the application's configuration **as the process started by the tool sees it** (the files in the application folder and the operator's environment). Settings that only the real service receives are not seen.
* Other sessions are checked before execution; nothing prevents a connection arriving afterwards.
* The new-database path was tested on databases created empty by EF. A database created by other means may differ in database options, which are neither compared nor set.
* Users, permissions, collation and database options are not part of the schema hash.
* One local SQL Server 17.0.1000.7 on Windows.
* SQL Server can still count a session for a moment after its client has closed it. `apply` then refuses with `OTHER_SESSIONS` before executing anything, and `inspect` reports it. The tool does not wait or retry; run it again once every client is gone (section 8.2).
* The limits of the guard and seal stand (documents 74 and 76): no protection against `DELETE`, `UPDATE`, `TRUNCATE` or anyone able to alter, disable, drop or restore. The original seal defect was reproduced under the harness identity, not an `INSERT`-only principal. Refusals of bulk files lacking a seal field are format failures and are **not** evidence of bulk-load protection.
* Evidence folders hold server and login names and row hashes; protect them.

## 7. Approvals still required for a real installation

| # | Approval or decision | Who |
|---|---|---|
| 1 | Access to one named server and database, read only (`inspect`) | Owner + DBA |
| 2 | For that database: full chain or no installation (R-2), naming the effects of S4 (#7), S5 (#8, ungranted reference permissions and lifecycle rows) and durable M2 (#9) | Owner + DBA |
| 3 | DBA review of the exact script hash, the database-level DDL trigger and the installer's rights, including `ALTER ANY DATABASE DDL TRIGGER` and the server-level right to see sessions | DBA |
| 4 | Backup and restore rehearsal, including that the DDL trigger is restored | Owner + DBA |
| 5 | The installation itself: window, operator, application stopped, stop authority | Owner + DBA |
| 6 | Runtime identity: no DDL rights (R-8), and the grant that lets it read the guard (expected `VIEW DEFINITION` on the database; untested) | DBA |
| 7 | Retention, export and destruction rules for plan and audit history (R-7); row-level protection (R-4) | Owner + DBA + HSE |
| 8 | Supported previous application build (R-6) | Owner |
| 9 | Activation, only after a separate-identity `RUNTIME_VERIFIED` result | Owner + HSE |

**Undecided, so the tool refuses or does not offer them:** plan rows at an unguarded #10; SQL authentication for the installer; other database-level DDL triggers; other SQL Server versions or compatibility levels.

### 7.1 Proposed least-privilege testing — not authorized, not done

Scope proposed, **inside one harness-created `SafePermit_Test_*` database only, dropped with it**:

| Principal (`CREATE USER … WITHOUT LOGIN`) | Rights inside that database | Question |
|---|---|---|
| `sp_t_runtime` | `db_datareader`, `db_datawriter` | Does the guard read as `UNVERIFIABLE`? Can it write plan tables and not remove the guard? |
| `sp_t_runtime_view` | the same plus `GRANT VIEW DEFINITION` | Is that grant sufficient? |
| `sp_t_runtime_deny` | the data roles plus `DENY VIEW DEFINITION` | Still unverifiable? |
| `sp_t_ddl` | `db_ddladmin` | What do the installer facts report without the trigger permission? |
| `sp_t_insert` | `INSERT` on the two plan tables only | Is a sealed table refused for an `INSERT`-only principal, including a bulk load that maps the columns? |

They would be exercised with `EXECUTE AS USER` in the test's own connection. No server login, server permission, instance setting or object outside that database. **Not covered by this scope:** the application, `sqlcmd` or the tool actually signing in as a restricted identity; the server-level right to see sessions. Those need a server login or Windows account, which changes the existing instance and is not proposed here.

## 8. Verification

All runs used this machine and harness-created databases. Evidence is under `docs/qa/slice-s/` (not tracked by git).

### 8.1 Accepted revision

`f8e907efab55c4f4cfa598de064dd8f75e2434c9`: the implementation of `1db7e73926983975d4ee3ed1881776c96de812c2` plus a test-only change (two files under `tests/`). Frozen source, same commit and clean tree at start and end, build exit 0, runner exit 0, no automatic retry, browser concurrency 1. 2026-12-05 21:29:26 to 2026-12-06 00:44:04.

| Group | Round 1 | Round 2 |
|---|---|---|
| Frontend | 588 | 588 |
| Server browser | 365 | 365 |
| Backend | 903 | 903 |
| Recovery | 126 | 126 |
| E2E tasks / permits / server mode | 13 / 40 / 42 | 13 / 40 / 42 |

All 14 steps exit 0; no failure, cancellation or skip reported. 60 of the backend tests are new in this slice.

| Evidence file | SHA-256 |
|---|---|
| `acceptance-02/results.json` | `cf5ddc543fe44deccf4b0e4974f3a479b5ec56860949129cfebbe5d76c52ef3e` |
| `runner-02.meta` | `9da622d930774e24dc35a80f2604e0b19ceb104348c0ea350013ba715ee643d4` |

### 8.2 The failed first acceptance

The acceptance of `1db7e73` **failed** (`runner_exit=1`). Round 1 passed (588 / 365 / 902 / 126 / 13, 40, 42). In round 2 frontend 588 and server browser 365 passed, backend was 901 of 902, and the runner stopped; recovery and E2E did not run in that round. The failed test was the partial execution at #8. The runner's log did not keep its message.

| Diagnosis on the unchanged `1db7e73` | Result |
|---|---|
| The five partial-execution cases alone, 15 times | All passed |
| The whole backend suite, repeated | Runs 1 and 2: 902 passed. Run 3: 2 failed, the same partial-execution case and the pinned-schema test, both `OTHER_SESSIONS` where the test read the database straight after its own SQL |
| Count taken on an already open connection just after another client closed | 186 of 2000 idle and 156 of 500 under CPU load still counted it; it drained within 20 ms. 0 of 300 after an exited `sqlcmd` |
| The installer's own opening and read after the test's SQL, in isolation | Not reproduced (0 of 11044 idle, 0 of 78 under load) |

Conclusion: the repeated failures show the message and its place. That the unrecorded first failure had the same cause is an **inference** from the same test failing. The counted session is taken to be the test's own just-closed connection; its identity was not captured.

Change: the test helper now waits, from outside the database, until no session is counted before it judges a database, and fails if one stays for 30 seconds. One new test shows that the installer itself still reports a held session at once and that the helper waits for it. No assertion, installer check or existing timeout was changed. A first version of the new test passed without the fix and was discarded.

| Evidence file | SHA-256 |
|---|---|
| `acceptance-01/results.json` (failed) | `9f651d09669f48158a736430eea6c09a8bf8b06fc9b182c7feafec7fe9b2a96d` |
| `runner-01.meta` | `f8135bc02ce83342107a992dbd832b44f27576e9e18c14f785af2a0b89f296f7` |
| `diag-backend-3.log` | `6667c8fa28c969b4380da6474e3d7a8c06a8ac15d8dc252f107f0acb2edd2f3c` |
| `diag-summary.log` | `d1d362ace3b951d434eb13dd34809dc544bd2be5a94d6c4b426a48c3abd56f16` |
| `session-probe-results.txt` | `b0ccf0403dd1a76b401791666aa71cfb9b6bcd1e9a12e7fb7d2e9fea735ceff9` |
| `session-probe-sequence.txt` | `8ead03f20047ef2b596d00df749cb82364e1e6a3a9ec37e29df719600e82a600` |
| `session-probe-sequence-2.txt` | `5ad6141a2a8e6dec9949d832a8b133b1798cacbea67df29ca1b66afdf888e98b` |

The probe tests were temporary and are not committed. One probe run was stopped by a time limit and its test host aborted; by creation time it left the disposable database `SafePermit_Test_4c1d3c58`. It was **not** dropped: removing leftover test databases needs separate approval.

### 8.3 Targeted runs before acceptance

| Log | Result | Cause and correction |
|---|---|---|
| `targeted-1.log` | 55 of 57 | A defect in the tool: verifying after a failure at #8 queried a conflicting table and threw instead of writing a `FAILED` receipt; corrected. A test user that had to change its password; corrected |
| `targeted-2.log` | 7 of 8 | The same test user setting |
| `targeted-3.log` | 57 of 57 | |
| `targeted-4.log` | 59 of 59 | After adding the other-build and command-line tests |
| `targeted-5-1.log` | 76 of 76 | After the helper change; the filter also takes other tests whose names match |

The first measurement of the schema pins failed on a collation conflict in the catalog query, which was corrected; that failed log was overwritten by the successful one (`pin-measurement.log`).

### 8.4 Coverage against document 75, section 4.6

| Id | State |
|---|---|
| S1 | Covered: empty and #6–#9 with synthetic LEGACY data, through `sqlcmd`; rerun changes nothing |
| S2 | Covered: injected failure in each of #7–#11 from #6, then completion |
| S3 | **Not done** with a restricted principal. A blocking trigger stands in for the missing permission at #11 |
| S4 | **Not done** (needs the scope of section 7.1) |
| S5 | Partly: after installation from #6 the application serves the isolation and permit lists with both switches off and writes no feature rows. The golden contract comparison was not repeated against that database |
| S6 | Covered for the refused states listed in the tests |
| S7 | **Not done** for a second identity |
| S8 | Not repeated on a script-installed database. The script has no rollback; the installed schema and guard are required to match the pins taken from EF-built ones |
