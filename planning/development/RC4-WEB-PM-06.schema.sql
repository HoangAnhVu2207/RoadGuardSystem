-- Apply after RC4-BE-B5.schema.sql. Safe to rerun on an upgraded database.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.NormalRepairPackages', N'U') IS NULL
    THROW 51000, 'Apply the B5 repair package schema first.', 1;

IF COL_LENGTH(N'dbo.NormalRepairPackages', N'FastTrackOnly') IS NULL
BEGIN
    ALTER TABLE dbo.NormalRepairPackages ADD FastTrackOnly bit NOT NULL
        CONSTRAINT DF_NormalRepairPackages_FastTrackOnly DEFAULT (0);
    ALTER TABLE dbo.NormalRepairPackages DROP CONSTRAINT CK_NormalRepairPackages_State;
    EXEC(N'ALTER TABLE dbo.NormalRepairPackages WITH CHECK ADD CONSTRAINT CK_NormalRepairPackages_State CHECK (
        [Version] > 0 AND (
            (State IN (''SUBMITTED'', ''WITHDRAWN'') AND TaskId IS NULL AND ClosedAt IS NULL AND ClosedBy IS NULL)
            OR (FastTrackOnly=0 AND State IN (''RETURNED'', ''APPROVED'') AND TaskId IS NULL AND ClosedAt IS NULL AND ClosedBy IS NULL)
            OR (FastTrackOnly=0 AND State=''DISPATCHED'' AND TaskId IS NOT NULL AND ClosedAt IS NULL AND ClosedBy IS NULL)
            OR (State=''CLOSED'' AND CurrentRevisionId IS NOT NULL AND ClosedAt IS NOT NULL AND ClosedBy IS NOT NULL
                AND ((FastTrackOnly=0 AND TaskId IS NOT NULL) OR (FastTrackOnly=1 AND TaskId IS NULL)))
        ));');
END;

COMMIT TRANSACTION;
