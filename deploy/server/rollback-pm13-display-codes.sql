SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @table sysname, @sql nvarchar(max);
DECLARE display_code_tables CURSOR LOCAL FAST_FORWARD FOR
 SELECT name FROM (VALUES (N'CrewTasks'),(N'CrewTaskResults'),(N'Defects'),
    (N'NormalRepairPackages'),(N'DroneMissions'),(N'IncidentCases'),(N'Reports')) AS tables(name);
OPEN display_code_tables;
FETCH NEXT FROM display_code_tables INTO @table;
WHILE @@FETCH_STATUS=0
BEGIN
 IF OBJECT_ID(N'dbo.TR_DisplayCode_'+@table,N'TR') IS NOT NULL
 BEGIN
  SET @sql=N'DISABLE TRIGGER dbo.'+QUOTENAME(N'TR_DisplayCode_'+@table)+N' ON dbo.'+QUOTENAME(@table);
  EXEC sys.sp_executesql @sql;
 END;
 FETCH NEXT FROM display_code_tables INTO @table;
END;
CLOSE display_code_tables;
DEALLOCATE display_code_tables;
COMMIT TRANSACTION;
