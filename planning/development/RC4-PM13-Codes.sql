SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.DisplayCodes',N'U') IS NULL
 CREATE TABLE dbo.DisplayCodes(
  Kind varchar(12) NOT NULL,ObjectId uniqueidentifier NOT NULL,ProjectId uniqueidentifier NULL,
  Code varchar(5) COLLATE Latin1_General_100_BIN2 NOT NULL,
  CONSTRAINT PK_DisplayCodes PRIMARY KEY(Kind,ObjectId),
  CONSTRAINT UQ_DisplayCodes UNIQUE(Kind,ProjectId,Code),
  CONSTRAINT CK_DisplayCodes CHECK(DATALENGTH(Code)=5 AND Code NOT LIKE '%[^ABCDEFGHJKLMNPQRSTUVWXYZ23456789]%'));
EXEC(N'CREATE OR ALTER PROCEDURE dbo.AssignDisplayCode
 @kind varchar(12), @id uniqueidentifier, @project uniqueidentifier
AS
BEGIN
 SET NOCOUNT ON;
 DECLARE @resource nvarchar(255)=CONCAT(''DisplayCode:'',@kind,'':'',@project), @lock int;
 EXEC @lock=sys.sp_getapplock @Resource=@resource,@LockMode=''Exclusive'',@LockOwner=''Transaction'',@LockTimeout=15000;
 IF @lock<0 THROW 51001,''Display code lock failed'',1;
 IF EXISTS(SELECT 1 FROM dbo.DisplayCodes WHERE Kind=@kind AND ObjectId=@id) RETURN;
 DECLARE @alphabet varchar(32)=''ABCDEFGHJKLMNPQRSTUVWXYZ23456789'',@n int,@code varchar(5),@attempt int=0;
 WHILE @attempt<256
 BEGIN
  SET @attempt+=1;
  SET @n=CONVERT(int,CRYPT_GEN_RANDOM(4)) & 33554431;
  SET @code='''';
  WHILE LEN(@code)<5
  BEGIN
   SET @code+=SUBSTRING(@alphabet,1+@n%32,1);
   SET @n=@n/32;
  END;
  IF NOT EXISTS(SELECT 1 FROM dbo.DisplayCodes WITH(UPDLOCK,HOLDLOCK) WHERE Kind=@kind AND
    (ProjectId=@project OR (ProjectId IS NULL AND @project IS NULL)) AND Code=@code)
  BEGIN
   INSERT dbo.DisplayCodes(Kind,ObjectId,ProjectId,Code) VALUES(@kind,@id,@project,@code);
   RETURN;
  END;
 END;
 THROW 51002,''Display code allocation exhausted'',1;
END');
DECLARE @kind varchar(12),@tbl sysname,@scope bit,@body nvarchar(max),@sql nvarchar(max);
DECLARE objects_cursor CURSOR LOCAL FAST_FORWARD FOR
 SELECT * FROM (VALUES ('TASK','CrewTasks',1),('RESULT','CrewTaskResults',1),('DEFECT','Defects',1),
 ('PACKAGE','NormalRepairPackages',1),('MISSION','DroneMissions',1),('CASE','IncidentCases',0),('REPORT','Reports',0)) AS types(k,t,s);
OPEN objects_cursor;
FETCH NEXT FROM objects_cursor INTO @kind,@tbl,@scope;
WHILE @@FETCH_STATUS=0
BEGIN
 IF OBJECT_ID('dbo.'+@tbl,'U') IS NOT NULL
 BEGIN
  SET @body=N'DECLARE @id uniqueidentifier,@project uniqueidentifier;
   DECLARE code_rows CURSOR LOCAL FAST_FORWARD FOR SELECT x.Id,'+CASE WHEN @scope=1 THEN 'x.ProjectId' ELSE 'NULL' END+
   ' FROM #source# x WHERE NOT EXISTS(SELECT 1 FROM dbo.DisplayCodes d WHERE d.Kind=' + QUOTENAME(@kind,CHAR(39))+' AND d.ObjectId=x.Id) ORDER BY 2,1;
   OPEN code_rows;
   FETCH NEXT FROM code_rows INTO @id,@project;
   WHILE @@FETCH_STATUS=0
   BEGIN
    EXEC dbo.AssignDisplayCode '+QUOTENAME(@kind,CHAR(39))+',@id,@project;
    FETCH NEXT FROM code_rows INTO @id,@project;
   END;
   CLOSE code_rows;
   DEALLOCATE code_rows;';
  SET @sql=N'CREATE OR ALTER TRIGGER dbo.'+QUOTENAME('TR_DisplayCode_'+@tbl)+' ON dbo.'+QUOTENAME(@tbl)+
   ' AFTER INSERT AS BEGIN SET NOCOUNT ON; '+REPLACE(@body,'#source#','inserted')+' END;';
  EXEC sys.sp_executesql @sql;
  SET @sql=N'ENABLE TRIGGER dbo.'+QUOTENAME('TR_DisplayCode_'+@tbl)+' ON dbo.'+QUOTENAME(@tbl);
  EXEC sys.sp_executesql @sql;
  SET @sql=REPLACE(@body,'#source#','dbo.'+QUOTENAME(@tbl));
  EXEC sys.sp_executesql @sql;
 END;
 FETCH NEXT FROM objects_cursor INTO @kind,@tbl,@scope;
END;
CLOSE objects_cursor;
DEALLOCATE objects_cursor;
COMMIT TRANSACTION;
