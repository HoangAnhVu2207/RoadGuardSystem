-- Additive B6 proposal for owned fixtures. Review production data and coordinate migration with the DB owner.
IF OBJECT_ID(N'dbo.DroneRouteStrips', N'U') IS NULL
CREATE TABLE dbo.DroneRouteStrips (
    ProjectId uniqueidentifier NOT NULL,
    RouteId uniqueidentifier NOT NULL,
    GeometryVersion nvarchar(128) NOT NULL,
    SectionId uniqueidentifier NOT NULL,
    StripId nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    FromM decimal(18,3) NOT NULL,
    ToM decimal(18,3) NOT NULL,
    ReverseSection bit NOT NULL DEFAULT 0,
    CONSTRAINT PK_DroneRouteStrips PRIMARY KEY (ProjectId, RouteId, GeometryVersion, SectionId, StripId, FromM),
    CONSTRAINT FK_DroneRouteStrips_Route FOREIGN KEY (ProjectId, RouteId) REFERENCES dbo.CrewTaskRoutes(ProjectId, Id),
    CONSTRAINT CK_DroneRouteStrips_Range CHECK (FromM >= 0 AND ToM > FromM)
);
IF OBJECT_ID(N'dbo.DroneRouteMeasurePoints', N'U') IS NULL
CREATE TABLE dbo.DroneRouteMeasurePoints (
    ProjectId uniqueidentifier NOT NULL,
    RouteId uniqueidentifier NOT NULL,
    GeometryVersion nvarchar(128) NOT NULL,
    MeasureM decimal(18,3) NOT NULL,
    Longitude decimal(10,7) NOT NULL,
    Latitude decimal(9,7) NOT NULL,
    CONSTRAINT PK_DroneRouteMeasurePoints PRIMARY KEY(ProjectId, RouteId, GeometryVersion, MeasureM),
    CONSTRAINT FK_DroneRouteMeasurePoints_Route FOREIGN KEY (ProjectId, RouteId) REFERENCES dbo.CrewTaskRoutes(ProjectId, Id),
    CONSTRAINT CK_DroneRouteMeasurePoints_Values CHECK (MeasureM >= 0 AND Longitude BETWEEN -180 AND 180 AND Latitude BETWEEN -90 AND 90)
);
IF OBJECT_ID(N'dbo.DroneRouteProjectionProfiles', N'U') IS NULL
CREATE TABLE dbo.DroneRouteProjectionProfiles (
    ProjectId uniqueidentifier NOT NULL,
    RouteId uniqueidentifier NOT NULL,
    GeometryVersion nvarchar(128) NOT NULL,
    MaxCrossTrackM float NOT NULL,
    MaxSampleDistanceM float NOT NULL,
    MaxMeasureStepM float NOT NULL,
    BranchAmbiguityM float NOT NULL,
    CONSTRAINT PK_DroneRouteProjectionProfiles PRIMARY KEY(ProjectId, RouteId, GeometryVersion),
    CONSTRAINT FK_DroneRouteProjectionProfiles_Route FOREIGN KEY(ProjectId, RouteId) REFERENCES dbo.CrewTaskRoutes(ProjectId, Id),
    CONSTRAINT CK_DroneRouteProjectionProfiles_Limits CHECK(MaxCrossTrackM>0 AND MaxSampleDistanceM>0 AND MaxMeasureStepM>0 AND BranchAmbiguityM>=0)
);
IF OBJECT_ID(N'dbo.DroneMissions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DroneMissions (
        Id uniqueidentifier NOT NULL PRIMARY KEY,
        ProjectId uniqueidentifier NOT NULL,
        RouteId uniqueidentifier NOT NULL,
        OperatorId uniqueidentifier NOT NULL,
        DroneId uniqueidentifier NULL REFERENCES dbo.DroneDevices(Id),
        State nvarchar(32) NOT NULL,
        DeclineReason nvarchar(1000) NULL,
        Snapshot nvarchar(max) NOT NULL,
        RowVersion rowversion NOT NULL,
        CONSTRAINT FK_DroneMissions_Route FOREIGN KEY(ProjectId, RouteId) REFERENCES dbo.CrewTaskRoutes(ProjectId, Id),
        CONSTRAINT CK_DroneMissions_Json CHECK(ISJSON(Snapshot)=1),
        CONSTRAINT CK_DroneMissions_Response CHECK(
            (State=N'OFFERED' AND DroneId IS NULL AND DeclineReason IS NULL) OR
            (State=N'ACCEPTED' AND DroneId IS NOT NULL AND DeclineReason IS NULL) OR
            (State=N'DECLINED' AND DroneId IS NULL AND DeclineReason IS NOT NULL))
    );
    CREATE INDEX IX_DroneMissions_Project ON dbo.DroneMissions(ProjectId, Id);
    CREATE INDEX IX_DroneMissions_Operator ON dbo.DroneMissions(OperatorId, Id);
END;
-- B6.1: nullable for missions issued before deadlines were recorded.
IF COL_LENGTH(N'dbo.DroneMissions', N'AssignedAt') IS NULL
    ALTER TABLE dbo.DroneMissions ADD AssignedAt datetimeoffset(7) NULL;
IF COL_LENGTH(N'dbo.DroneMissions', N'DueAt') IS NULL
    ALTER TABLE dbo.DroneMissions ADD DueAt datetimeoffset(7) NULL;
IF COL_LENGTH(N'dbo.DroneMissions', N'AcceptedAt') IS NULL
    ALTER TABLE dbo.DroneMissions ADD AcceptedAt datetimeoffset(7) NULL;
IF COL_LENGTH(N'dbo.DroneMissions', N'FirstSubmittedAt') IS NULL
    ALTER TABLE dbo.DroneMissions ADD FirstSubmittedAt datetimeoffset(7) NULL;
IF OBJECT_ID(N'dbo.DroneMissionUploadFiles', N'U') IS NULL
CREATE TABLE dbo.DroneMissionUploadFiles (
    FileId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.Files(Id),
    MissionId uniqueidentifier NOT NULL REFERENCES dbo.DroneMissions(Id)
);
IF OBJECT_ID(N'dbo.DroneMissionClips', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DroneMissionClips (
        Id uniqueidentifier NOT NULL PRIMARY KEY,
        MissionId uniqueidentifier NOT NULL REFERENCES dbo.DroneMissions(Id),
        LegId uniqueidentifier NOT NULL,
        VideoFileId uniqueidentifier NOT NULL REFERENCES dbo.Files(Id),
        TelemetryFileId uniqueidentifier NULL REFERENCES dbo.Files(Id),
        Generation int NOT NULL,
        IsCurrent bit NOT NULL,
        State nvarchar(32) NOT NULL DEFAULT N'VALIDATING',
        Reason nvarchar(128) NULL,
        Flown nvarchar(max) NULL,
        VideoSha256 varchar(64) NOT NULL,
        TelemetrySha256 varchar(64) NULL,
        CreatedAt datetimeoffset NOT NULL,
        LeaseId uniqueidentifier NULL,
        LeaseExpiresAt datetimeoffset NULL,
        Attempts int NOT NULL DEFAULT 0,
        NextAttemptAt datetimeoffset NULL,
        CONSTRAINT UQ_DroneMissionClips_Generation UNIQUE(MissionId, LegId, Generation),
        CONSTRAINT CK_DroneMissionClips_Generation CHECK(Generation > 0),
        CONSTRAINT CK_DroneMissionClips_Flown CHECK(Flown IS NULL OR ISJSON(Flown)=1)
    );
    CREATE UNIQUE INDEX UX_DroneMissionClips_Current ON dbo.DroneMissionClips(MissionId, LegId) WHERE IsCurrent=1;
    CREATE INDEX IX_DroneMissionClips_Work ON dbo.DroneMissionClips(IsCurrent, State, NextAttemptAt, CreatedAt);
    CREATE INDEX IX_DroneMissionClips_Video ON dbo.DroneMissionClips(VideoFileId, IsCurrent) INCLUDE(MissionId);
END;
IF OBJECT_ID(N'dbo.DroneStripConfirmations', N'U') IS NULL
CREATE TABLE dbo.DroneStripConfirmations (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    ClipId uniqueidentifier NOT NULL REFERENCES dbo.DroneMissionClips(Id),
    SectionId uniqueidentifier NOT NULL,
    SegmentId uniqueidentifier NOT NULL,
    StripId nvarchar(64) NOT NULL,
    FromM decimal(18,3) NOT NULL,
    ToM decimal(18,3) NOT NULL,
    ActorId uniqueidentifier NOT NULL,
    ConfirmedAt datetimeoffset NOT NULL,
    CONSTRAINT CK_DroneStripConfirmations_Range CHECK(FromM >= 0 AND ToM > FromM)
);
IF OBJECT_ID(N'dbo.DroneMissionTargets', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DroneMissionTargets (
        MissionId uniqueidentifier NOT NULL REFERENCES dbo.DroneMissions(Id),
        ProjectId uniqueidentifier NOT NULL,
        CaseId uniqueidentifier NOT NULL,
        ReportId uniqueidentifier NOT NULL,
        PointId uniqueidentifier NOT NULL,
        IsCurrent bit NOT NULL DEFAULT 1,
        CONSTRAINT PK_DroneMissionTargets PRIMARY KEY(MissionId, PointId)
    );
    CREATE UNIQUE INDEX UX_DroneMissionTargets_Current ON dbo.DroneMissionTargets(ProjectId, PointId) WHERE IsCurrent=1;
END;
IF OBJECT_ID(N'dbo.DroneSupplementRequests', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DroneSupplementRequests (
        Id uniqueidentifier NOT NULL PRIMARY KEY,
        MissionId uniqueidentifier NOT NULL REFERENCES dbo.DroneMissions(Id),
        LegId uniqueidentifier NOT NULL,
        Action nvarchar(32) NOT NULL,
        Reason nvarchar(1000) NOT NULL,
        ActorId uniqueidentifier NOT NULL,
        PreviousClipId uniqueidentifier NULL REFERENCES dbo.DroneMissionClips(Id),
        RequestedAt datetimeoffset NOT NULL,
        IsOpen bit NOT NULL
    );
    CREATE UNIQUE INDEX UX_DroneSupplementRequests_Open ON dbo.DroneSupplementRequests(MissionId, LegId) WHERE IsOpen=1;
END;
IF OBJECT_ID(N'dbo.DroneMissionReceipts', N'U') IS NULL
CREATE TABLE dbo.DroneMissionReceipts (
    ActorId uniqueidentifier NOT NULL,
    ProjectId uniqueidentifier NOT NULL,
    Operation nvarchar(24) NOT NULL,
    ResourceId uniqueidentifier NOT NULL,
    RequestKey uniqueidentifier NOT NULL,
    RequestHash varchar(64) NOT NULL,
    Response nvarchar(max) NOT NULL,
    Version varchar(24) NOT NULL,
    CONSTRAINT PK_DroneMissionReceipts PRIMARY KEY(ActorId, ProjectId, Operation, ResourceId, RequestKey),
    CONSTRAINT CK_DroneMissionReceipts_Json CHECK(ISJSON(Response)=1)
);
