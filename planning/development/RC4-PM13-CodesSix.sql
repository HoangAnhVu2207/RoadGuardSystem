-- Apply after RC4-PM13-Codes.sql and the B2/B6 schemas. Keep all existing assignments.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.DisplayCodes',N'U') IS NULL OR OBJECT_ID(N'dbo.AssignDisplayCode',N'P') IS NULL
 THROW 51003,'Install PM13 display codes first',1;
IF COL_LENGTH('dbo.DisplayCodes','Code')=5
BEGIN
 ALTER TABLE dbo.DisplayCodes DROP CONSTRAINT CK_DisplayCodes, UQ_DisplayCodes;
 ALTER TABLE dbo.DisplayCodes ALTER COLUMN Code varchar(6) COLLATE Latin1_General_100_BIN2 NOT NULL;
 ALTER TABLE dbo.DisplayCodes ADD CONSTRAINT UQ_DisplayCodes UNIQUE(Kind,ProjectId,Code),
  CONSTRAINT CK_DisplayCodes CHECK(DATALENGTH(Code) IN (5,6) AND Code NOT LIKE '%[^ABCDEFGHJKLMNPQRSTUVWXYZ23456789]%');
END;
IF COL_LENGTH('dbo.DisplayCodes','Code')<>6 THROW 51004,'Unexpected display code schema',1;
EXEC(N'CREATE OR ALTER PROCEDURE dbo.AssignDisplayCode
 @kind varchar(12), @id uniqueidentifier, @project uniqueidentifier
AS
BEGIN
 SET NOCOUNT ON;
 DECLARE @resource nvarchar(255)=CONCAT(''DisplayCode:'',@kind,'':'',@project), @lock int;
 EXEC @lock=sys.sp_getapplock @Resource=@resource,@LockMode=''Exclusive'',@LockOwner=''Transaction'',@LockTimeout=15000;
 IF @lock<0 THROW 51001,''Display code lock failed'',1;
 IF EXISTS(SELECT 1 FROM dbo.DisplayCodes WHERE Kind=@kind AND ObjectId=@id) RETURN;
 DECLARE @alphabet varchar(32)=''ABCDEFGHJKLMNPQRSTUVWXYZ23456789'',@n int,@code varchar(6),@attempt int=0;
 WHILE @attempt<256
 BEGIN
  SET @attempt+=1;
  SET @n=CONVERT(int,CRYPT_GEN_RANDOM(4)) & 1073741823;
  SET @code='''';
  WHILE LEN(@code)<6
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

-- Both route IDs and client-supplied leg IDs are local to a parent. Use the first
-- 16 SHA-256 bytes of its binary GUID pair, as in DisplayCodes.ChildKey.
DECLARE @kind varchar(12), @table sysname, @source nvarchar(max), @body nvarchar(max), @sql nvarchar(max);
DECLARE sources CURSOR LOCAL FAST_FORWARD FOR SELECT * FROM (VALUES
 ('ROUTE','CrewTaskRoutes',N'SELECT ProjectId, ProjectId AS ParentId, Id AS ChildId FROM #source#'),
 ('LEG','DroneMissions',N'SELECT m.ProjectId, m.Id, l.legId FROM #source# m
  CROSS APPLY OPENJSON(m.Snapshot, ''$.legs'') WITH (legId uniqueidentifier ''$.legId'') l WHERE l.legId IS NOT NULL')
) AS types(k,t,s);
OPEN sources;
FETCH NEXT FROM sources INTO @kind,@table,@source;
WHILE @@FETCH_STATUS=0
BEGIN
 IF OBJECT_ID('dbo.'+@table,'U') IS NOT NULL
 BEGIN
  SET @body=N'DECLARE @id uniqueidentifier,@project uniqueidentifier;
   DECLARE children CURSOR LOCAL FAST_FORWARD FOR
    SELECT DISTINCT k.Id, x.ProjectId FROM ('+@source+') x(ProjectId,ParentId,ChildId)
    CROSS APPLY (SELECT CONVERT(uniqueidentifier,SUBSTRING(HASHBYTES(''SHA2_256'',
      CONVERT(binary(16),x.ParentId)+CONVERT(binary(16),x.ChildId)),1,16))) k(Id)
    WHERE NOT EXISTS(SELECT 1 FROM dbo.DisplayCodes d WHERE d.Kind='+QUOTENAME(@kind,CHAR(39))+' AND d.ObjectId=k.Id)
    ORDER BY 2,1;
   OPEN children;
   FETCH NEXT FROM children INTO @id,@project;
   WHILE @@FETCH_STATUS=0
   BEGIN
    EXEC dbo.AssignDisplayCode '+QUOTENAME(@kind,CHAR(39))+',@id,@project;
    FETCH NEXT FROM children INTO @id,@project;
   END;
   CLOSE children;
   DEALLOCATE children;';
  SET @sql=N'CREATE OR ALTER TRIGGER dbo.'+QUOTENAME('TR_DisplayCode_'+@kind)+' ON dbo.'+QUOTENAME(@table)+
   ' AFTER INSERT'+CASE WHEN @kind='LEG' THEN ', UPDATE AS BEGIN SET NOCOUNT ON; IF NOT UPDATE(Snapshot) RETURN; '
                         ELSE ' AS BEGIN SET NOCOUNT ON; ' END+REPLACE(@body,'#source#','inserted')+' END;';
  EXEC sys.sp_executesql @sql;
  SET @sql=REPLACE(@body,'#source#','dbo.'+QUOTENAME(@table));
  EXEC sys.sp_executesql @sql;
 END;
 FETCH NEXT FROM sources INTO @kind,@table,@source;
END;
CLOSE sources;
DEALLOCATE sources;
COMMIT TRANSACTION;
