# PM13 six-character display codes

Apply only in an approved database maintenance window. Deploy readers supporting both lengths first. Keep UUIDs for all requests and associations. Codes are unique within the existing (Kind, ProjectId) scope. CASE and REPORT each use a null project. The allocator keeps the PM13 alphabet and retries collisions under the existing transactional lock.

The migration preserves issued codes. It allocates six characters to new objects and backfills previously uncoded routes and legs. A route belongs to its project and a leg belongs to its mission. Both use a derived catalog key to avoid collisions from reused child IDs. W39, route lists, M15, M16 and Web mission operations expose routeCode. M15 and M16 include legs[].legCode. Fields may be absent or null until the upgrade is installed.

## Preflight and backup

Run from the repository root using an approved SQL identity. Set SqlInstance and Database to the intended SQL Server and database. Set BackupFile to a **new** absolute file path on the database host. Ensure the database service account can write to that location. Verify the B2 routes, B6 missions, and original PM13 scripts are already installed, including their triggers. Stop on missing objects or unexpected lengths. Pause writes during the change.

```powershell
$target = @('-S', $SqlInstance, '-d', $Database, '-E', '-b')
sqlcmd @target -Q "SELECT DB_NAME(), OBJECT_ID('dbo.CrewTaskRoutes'), OBJECT_ID('dbo.DroneMissions'), OBJECT_ID('dbo.AssignDisplayCode'); SELECT Kind,DATALENGTH(Code),COUNT_BIG(*) FROM dbo.DisplayCodes GROUP BY Kind,DATALENGTH(Code); SELECT name,is_disabled FROM sys.triggers WHERE name LIKE 'TR_DisplayCode_%';"
if ($LASTEXITCODE) { throw 'Preflight failed' }
sqlcmd @target -v "BackupFile=$BackupFile" -Q 'DECLARE @name sysname = DB_NAME(); BACKUP DATABASE @name TO DISK = N''$(BackupFile)'' WITH COPY_ONLY, CHECKSUM; RESTORE VERIFYONLY FROM DISK = N''$(BackupFile)'' WITH CHECKSUM;'
if ($LASTEXITCODE) { throw 'Backup or verification failed' }
```

## Upgrade

```powershell
sqlcmd @target -i planning/development/RC4-PM13-CodesSix.sql
if ($LASTEXITCODE) { throw 'Upgrade failed' }
sqlcmd @target -Q "SELECT Kind,DATALENGTH(Code),COUNT_BIG(*) FROM dbo.DisplayCodes GROUP BY Kind,DATALENGTH(Code); SELECT Kind,ProjectId,Code FROM dbo.DisplayCodes GROUP BY Kind,ProjectId,Code HAVING COUNT_BIG(*)>1;"
```

Check unchanged counts for existing five-character codes and zero duplicates. Check new allocations and both lookup lengths on isolated test data. Reapplying the six-character migration retains all mappings. Do not rerun the original PM13 installer alone after upgrading because it reinstalls the five-character generator.

## Roll back allocation

```powershell
sqlcmd @target -i planning/development/RC4-PM13-CodesSix.rollback.sql
if ($LASTEXITCODE) { throw 'Allocation rollback failed' }
```

Keep the wider column and dual-length readers. Rollback stops automatic route and leg allocation and resumes five-character generation for the original kinds. Reapply the upgrade to backfill missing routes and legs. For full recovery, restore the verified backup to an isolated database first and reconcile any later writes before a separately approved cutover.
