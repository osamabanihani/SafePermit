-- Repeatable restore verification. Restores a backup into a THROWAWAY database (never over the live one), checks it, then drops it.
-- Run: sqlcmd -S <server> -E -i restore-verify.sql -v BackupFile="D:\Backups\SafePermit\SafePermit_20260101_020000.bak" -v DataDir="D:\SQLData"
-- sqlcmd must be run with -b so that any error stops the run with a non-zero exit code (a script that printed errors but exit code 0 is NOT a pass).
-- If a path contains spaces put it in a :setvar line at the top of a copy of this file instead of using -v.
-- A passing run proves the backup can be restored and contains the expected structure and data. Record the date and result.

SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @db sysname = N'SafePermit_RestoreCheck';
DECLARE @file nvarchar(400) = N'$(BackupFile)';

IF DB_ID(@db) IS NOT NULL BEGIN EXEC(N'ALTER DATABASE [' + @db + N'] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [' + @db + N']'); END

RESTORE VERIFYONLY FROM DISK = @file WITH CHECKSUM;

-- Logical file names differ between servers; read them from the backup instead of assuming.
DECLARE @files TABLE (LogicalName nvarchar(128), PhysicalName nvarchar(260), Type char(1), FileGroupName nvarchar(128), Size numeric(20,0), MaxSize numeric(20,0), FileId bigint, CreateLSN numeric(25,0), DropLSN numeric(25,0), UniqueId uniqueidentifier, ReadOnlyLSN numeric(25,0), ReadWriteLSN numeric(25,0), BackupSizeInBytes bigint, SourceBlockSize int, FileGroupId int, LogGroupGUID uniqueidentifier, DifferentialBaseLSN numeric(25,0), DifferentialBaseGUID uniqueidentifier, IsReadOnly bit, IsPresent bit, TDEThumbprint varbinary(32), SnapshotUrl nvarchar(360));
INSERT @files EXEC(N'RESTORE FILELISTONLY FROM DISK = N''' + @file + N'''');
DECLARE @move nvarchar(max) = N'';
SELECT @move += N', MOVE N''' + LogicalName + N''' TO N''$(DataDir)\' + @db + N'_' + CAST(FileId AS nvarchar(10)) + CASE WHEN Type = 'L' THEN N'.ldf''' ELSE N'.mdf''' END FROM @files;
EXEC(N'RESTORE DATABASE [' + @db + N'] FROM DISK = N''' + @file + N''' WITH RECOVERY, CHECKSUM' + @move);

EXEC(N'DBCC CHECKDB ([' + @db + N']) WITH NO_INFOMSGS, ALL_ERRORMSGS');

-- Structure and data checks (expected values come from the current migration set; adjust the table count when a migration adds tables).
DECLARE @tables int, @migrations int, @roles int;
EXEC sp_executesql N'SELECT @t = COUNT(*) FROM [SafePermit_RestoreCheck].sys.tables WHERE name <> N''__EFMigrationsHistory''', N'@t int OUTPUT', @t = @tables OUTPUT;
EXEC sp_executesql N'SELECT @m = COUNT(*) FROM [SafePermit_RestoreCheck].dbo.__EFMigrationsHistory', N'@m int OUTPUT', @m = @migrations OUTPUT;
EXEC sp_executesql N'SELECT @r = COUNT(*) FROM [SafePermit_RestoreCheck].dbo.roles', N'@r int OUTPUT', @r = @roles OUTPUT;
PRINT 'Tables: ' + CAST(@tables AS varchar(10)) + ' (expect 79 on the current model)';
PRINT 'Applied migrations: ' + CAST(@migrations AS varchar(10)) + ' (expect 6)';
PRINT 'Roles: ' + CAST(@roles AS varchar(10)) + ' (expect 6)';
IF ISNULL(@tables, -1) <> 79 OR ISNULL(@migrations, -1) < 6 OR ISNULL(@roles, -1) <> 6 THROW 50001, 'Restore verification FAILED: structure or reference data is not what the current version expects.', 1;
PRINT 'Restore verification PASSED.';

EXEC(N'ALTER DATABASE [' + @db + N'] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [' + @db + N']');
