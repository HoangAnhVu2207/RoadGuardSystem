-- Revert allocation only. Never shrink or discard issued codes. Keep dual-length readers.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DROP TRIGGER IF EXISTS dbo.TR_DisplayCode_ROUTE;
DROP TRIGGER IF EXISTS dbo.TR_DisplayCode_LEG;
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
COMMIT TRANSACTION;
