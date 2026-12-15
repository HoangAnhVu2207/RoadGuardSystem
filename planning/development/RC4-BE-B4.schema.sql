-- B4 | Apply after the RoadGuard baseline. No automatic execution at application startup.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.ReporterVerificationPoints', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ReporterVerificationPoints(
        Id uniqueidentifier PRIMARY KEY, CaseId uniqueidentifier NOT NULL REFERENCES dbo.IncidentCases(Id),
        ProjectId uniqueidentifier NOT NULL REFERENCES dbo.Projects(Id),
        ReportId uniqueidentifier NOT NULL REFERENCES dbo.Reports(Id),
        RoadSectionVersionId uniqueidentifier NOT NULL REFERENCES dbo.RoadSectionVersions(Id),
        EvidenceId uniqueidentifier NOT NULL, ReportVersion nvarchar(512) NOT NULL,
        Latitude decimal(10,7) NOT NULL, Longitude decimal(10,7) NOT NULL, AccuracyMeters decimal(10,3) NOT NULL,
        CreatedAt datetimeoffset NOT NULL, UNIQUE(CaseId, ReportId, EvidenceId),
        CHECK (Latitude BETWEEN -90 AND 90 AND Longitude BETWEEN -180 AND 180 AND AccuracyMeters BETWEEN 0 AND 60));
    CREATE INDEX IX_ReporterVerificationPoints_Project ON dbo.ReporterVerificationPoints(ProjectId,Id);
END
IF OBJECT_ID(N'dbo.ReporterFieldSources', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ReporterFieldSources(
        Id uniqueidentifier PRIMARY KEY, PointId uniqueidentifier NOT NULL REFERENCES dbo.ReporterVerificationPoints(Id),
        RouteId uniqueidentifier NOT NULL, TaskId uniqueidentifier NOT NULL, AssignmentId uniqueidentifier NOT NULL,
        Round int NOT NULL, ResultId uniqueidentifier NULL, Outcome nvarchar(32) NULL, Reason nvarchar(1000) NULL,
        State nvarchar(32) NOT NULL, EvidenceJson nvarchar(max) NOT NULL, Kind nvarchar(32) NOT NULL,
        Revision bigint IDENTITY NOT NULL, RowVersion rowversion NOT NULL,
        UNIQUE(PointId,TaskId,AssignmentId,Round), CHECK(ISJSON(EvidenceJson)=1));
    CREATE UNIQUE INDEX UX_ReporterFieldSources_Result ON dbo.ReporterFieldSources(ResultId) WHERE ResultId IS NOT NULL;
END
IF OBJECT_ID(N'dbo.CaseFieldConclusionEvidence', N'U') IS NULL
    CREATE TABLE dbo.CaseFieldConclusionEvidence(
        ConclusionId uniqueidentifier NOT NULL REFERENCES dbo.CaseConclusions(Id), EvidenceId uniqueidentifier NOT NULL,
        SourceId uniqueidentifier NOT NULL REFERENCES dbo.ReporterFieldSources(Id), FileId uniqueidentifier NOT NULL REFERENCES dbo.Files(Id),
        PRIMARY KEY(ConclusionId,EvidenceId));

IF OBJECT_ID(N'dbo.PointDefectLinks', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PointDefectLinks(
        Id uniqueidentifier PRIMARY KEY, ProjectId uniqueidentifier NOT NULL REFERENCES dbo.Projects(Id),
        RouteId uniqueidentifier NOT NULL, PointId uniqueidentifier NOT NULL REFERENCES dbo.ReporterVerificationPoints(Id),
        CaseId uniqueidentifier NOT NULL REFERENCES dbo.IncidentCases(Id),
        ReportId uniqueidentifier NOT NULL REFERENCES dbo.Reports(Id), ResultId uniqueidentifier NOT NULL,
        DefectId uniqueidentifier NOT NULL REFERENCES dbo.Defects(Id), ActorId uniqueidentifier NOT NULL REFERENCES dbo.Users(Id),
        SourceVersion nvarchar(256) NOT NULL, Action nvarchar(16) NOT NULL CONSTRAINT CK_PointDefectLinks_Action CHECK (Action IN ('CREATE','LINK','SPLIT')),
        Reason nvarchar(1000) NOT NULL, EvidenceFileIdsJson nvarchar(max) NOT NULL CONSTRAINT CK_PointDefectLinks_Evidence CHECK (ISJSON(EvidenceFileIdsJson)=1),
        CreatedAt datetimeoffset NOT NULL, EndedAt datetimeoffset NULL, RowVersion rowversion NOT NULL,
        CONSTRAINT CK_PointDefectLinks_Period CHECK (EndedAt IS NULL OR EndedAt >= CreatedAt)
    );
    CREATE UNIQUE INDEX UX_PointDefectLinks_Active ON dbo.PointDefectLinks(PointId) WHERE EndedAt IS NULL;
    CREATE INDEX IX_PointDefectLinks_Route ON dbo.PointDefectLinks(ProjectId, RouteId, DefectId);
END

IF OBJECT_ID(N'dbo.ReporterSupplementRequests', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ReporterSupplementRequests (
        Id uniqueidentifier NOT NULL PRIMARY KEY,
        CaseId uniqueidentifier NOT NULL REFERENCES dbo.IncidentCases(Id),
        ReportId uniqueidentifier NOT NULL REFERENCES dbo.Reports(Id),
        ActorId uniqueidentifier NOT NULL REFERENCES dbo.Users(Id),
        ReasonCode nvarchar(100) NOT NULL,
        Message nvarchar(1000) NOT NULL,
        RequestedAt datetimeoffset NOT NULL,
        FulfilledAt datetimeoffset NULL,
        SupplementId uniqueidentifier NULL,
        FOREIGN KEY (SupplementId, ReportId) REFERENCES dbo.ReportSupplements(Id, ReportId),
        CHECK ((FulfilledAt IS NULL AND SupplementId IS NULL) OR
               (FulfilledAt IS NOT NULL AND SupplementId IS NOT NULL))
    );
    CREATE UNIQUE INDEX UX_ReporterSupplementRequests_Open ON dbo.ReporterSupplementRequests(ReportId)
        WHERE FulfilledAt IS NULL;
END

COMMIT TRANSACTION;
