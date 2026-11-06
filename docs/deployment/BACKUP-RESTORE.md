# SafePermit — backup, restore and rollback

## What to protect
The SQL Server database `SafePermit` holds everything (permits, safety records, audit, accounts, commercial records). The application folder is reproducible from the repository; the secrets are in your secret store (back that up separately: **losing `Qr__SigningKey` invalidates printed QR codes**).

## Backups
- `deploy/sql/backup.sql`: full compressed backup with `CHECKSUM` and `RESTORE VERIFYONLY`. Schedule daily (SQL Agent, or Task Scheduler with `sqlcmd -b`). Copy off the server.
- For point-in-time recovery set `RECOVERY FULL` and schedule log backups (commented in the script).
- Always take one immediately before applying a migration or deploying a new version that includes one.
- Suggested retention: 14 daily, 8 weekly, 12 monthly. Encrypt backups at rest and restrict access: they contain personal and safety data.

## Restore verification (do this regularly; it never touches the live database)
```bash
sqlcmd -S <server> -E -C -b -i restore-verify.sql -v BackupFile="D:\Backups\SafePermit\SafePermit_<timestamp>.bak" -v DataDir="D:\SQLData"
```
(Paths with spaces: put `:setvar BackupFile "…"` and `:setvar DataDir "…"` lines at the top of a copy of the script instead of `-v`.)
The script restores into `SafePermit_RestoreCheck`, runs `DBCC CHECKDB`, checks 79 tables, at least 6 applied migrations and 6 roles, prints `Restore verification PASSED`, and drops the check database. A non-zero exit code or a missing PASSED line is a failure. Update the expected counts in the script when a migration adds tables. Record date, backup file and result.

**Verified on 2026-11-06** against a throwaway local database (backup, VERIFYONLY, restore, CHECKDB, structure checks, drop): PASSED. This proves the scripts, not your production backups: run it on a real backup in your environment. **PENDING (needs infrastructure).**

## Restore to production (disaster recovery)
1. Stop the application (so nothing writes).
2. Restore the chosen backup over `SafePermit` (`RESTORE DATABASE … WITH REPLACE, RECOVERY`), optionally to a point in time with log backups.
3. If the backup is older than the deployed code, apply the missing migrations (section 5 of the deployment guide) or deploy the matching older version.
4. `--verify-deployment`, start the application, sign in, spot-check recent permits.
5. Data written after the backup is lost: tell the users which period must be re-entered.

## Rollback of a release
| Situation | Action |
|---|---|
| New code, no migration applied | redeploy the previous publish folder |
| New code and a migration applied, problem found | restore the pre-migration backup, then redeploy the previous folder (migrations are forward-only; `Down` is not used in production) |
| Migration failed half-way | the script runs inside EF transactions per migration; restore the pre-migration backup if the schema is inconsistent; `--verify-deployment` reports unapplied migrations |
| Bad configuration | fix the environment file; the host refuses to start with invalid settings |

## Migration safety rules
1. Backup first, verify it. 2. Review `dotnet ef migrations script --idempotent`. 3. Apply with the migration login, not the application login. 4. Run `--verify-deployment`. 5. Disable the migration login. Never run `dotnet ef database drop` or `migrations remove` against a real database. The current migrations (`InitialCreate`, `AddPermitTypeControlLevel`, `AddCompletionReportNotes`, `AddOnlinePayments`, `AddTaskMeetings`, `AddEmailOutbox`) only add structure; the only `Drop*` calls are in their `Down` methods.
