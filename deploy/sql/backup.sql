-- Full backup of SafePermit with checksums and verification. Schedule it (SQL Agent job or Windows Task Scheduler + sqlcmd) at least daily.
-- Run: sqlcmd -S <server> -E -i backup.sql -v BackupDir="D:\Backups\SafePermit"
-- Keep copies off the database server, and test a restore regularly (see restore-verify.sql and docs/deployment/BACKUP-RESTORE.md).

DECLARE @file nvarchar(400) = N'$(BackupDir)\SafePermit_' + FORMAT(SYSUTCDATETIME(), 'yyyyMMdd_HHmmss') + N'.bak';

BACKUP DATABASE [SafePermit]
  TO DISK = @file
  WITH FORMAT, INIT, COMPRESSION, CHECKSUM, STATS = 10, NAME = N'SafePermit full backup';

RESTORE VERIFYONLY FROM DISK = @file WITH CHECKSUM;
PRINT 'Backup written and verified: ' + @file;

-- For point-in-time recovery run the database in FULL recovery model and schedule log backups too:
--   ALTER DATABASE [SafePermit] SET RECOVERY FULL;
--   BACKUP LOG [SafePermit] TO DISK = N'D:\Backups\SafePermit\SafePermit_log_<timestamp>.trn' WITH COMPRESSION, CHECKSUM;
