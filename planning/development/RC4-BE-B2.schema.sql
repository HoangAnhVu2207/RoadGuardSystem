-- RC4.1 B2 test/proposal DDL. Install after B1 and the route registry in a disposable database.
-- Official migration, EF snapshot and route backfill are owned by Anh.
CREATE TABLE dbo.CrewTasks (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_CrewTasks PRIMARY KEY,
    ProjectId uniqueidentifier NOT NULL,
    RouteId uniqueidentifier NOT NULL,
    Kind varchar(12) NOT NULL,
    State varchar(24) NOT NULL,
    EndsAt datetimeoffset(7) NOT NULL,
    CreatedAt datetimeoffset(7) NOT NULL,
    CreatedBy uniqueidentifier NOT NULL,
    RouteSnapshot nvarchar(max) NOT NULL,
    WorkScope nvarchar(max) NOT NULL,
    AssignmentId uniqueidentifier NULL,
    CrewId uniqueidentifier NULL,
    RevisionId uniqueidentifier NULL,
    AssignedAt datetimeoffset(7) NULL,
    AcceptedAt datetimeoffset(7) NULL,
    DeviceRegistrationId uniqueidentifier NULL,
    DeviceId uniqueidentifier NULL,
    SnapshotId uniqueidentifier NULL,
    TimeAnchorId uniqueidentifier NULL,
    TransferCount int NOT NULL CONSTRAINT DF_CrewTasks_Transfers DEFAULT 0,
    Round int NOT NULL CONSTRAINT DF_CrewTasks_Round DEFAULT 1,
    PackageId uniqueidentifier NULL,
    Timing nvarchar(max) NULL,
    [Version] bigint NOT NULL CONSTRAINT DF_CrewTasks_Version DEFAULT 1,
    CONSTRAINT UQ_CrewTasks_Project UNIQUE (ProjectId, Id),
    CONSTRAINT UQ_CrewTasks_Route UNIQUE (ProjectId, RouteId, Id),
    CONSTRAINT FK_CrewTasks_Route FOREIGN KEY (ProjectId, RouteId) REFERENCES dbo.CrewTaskRoutes(ProjectId, Id),
    CONSTRAINT FK_CrewTasks_Creator FOREIGN KEY (CreatedBy) REFERENCES dbo.Users(Id),
    CONSTRAINT FK_CrewTasks_Crew FOREIGN KEY (CrewId) REFERENCES dbo.Users(Id),
    CONSTRAINT FK_CrewTasks_Revision FOREIGN KEY (ProjectId, RevisionId) REFERENCES dbo.ProjectFastTrackPolicyRevisions(ProjectId, Id),
    CONSTRAINT FK_CrewTasks_Device FOREIGN KEY (DeviceRegistrationId) REFERENCES dbo.OfflineDeviceRegistrations(Id),
    CONSTRAINT CK_CrewTasks_Data CHECK (TransferCount IN (0,1) AND Round > 0 AND [Version] > 0
        AND Kind IN ('SURVEY','MEASURE','FIELD','NORMAL') AND EndsAt > CreatedAt
        AND ISJSON(RouteSnapshot)=1 AND ISJSON(WorkScope)=1 AND (Timing IS NULL OR ISJSON(Timing)=1)),
    CONSTRAINT CK_CrewTasks_State CHECK (
        (State='DRAFT' AND CrewId IS NULL AND AssignmentId IS NULL AND RevisionId IS NULL AND AssignedAt IS NULL)
        OR (State IN ('OFFERED','AWAITING_REPLACEMENT','ACCEPTED','COMPLETED','SUBMITTED')
            AND CrewId IS NOT NULL AND AssignmentId IS NOT NULL AND RevisionId IS NOT NULL AND AssignedAt IS NOT NULL)),
    CONSTRAINT CK_CrewTasks_Acceptance CHECK (
        (State IN ('DRAFT','OFFERED','AWAITING_REPLACEMENT') AND AcceptedAt IS NULL AND DeviceRegistrationId IS NULL
            AND DeviceId IS NULL AND SnapshotId IS NULL AND TimeAnchorId IS NULL)
        OR (State IN ('ACCEPTED','COMPLETED','SUBMITTED') AND AcceptedAt IS NOT NULL AND DeviceRegistrationId IS NOT NULL
            AND DeviceId IS NOT NULL AND SnapshotId IS NOT NULL AND TimeAnchorId IS NOT NULL))
);
CREATE UNIQUE INDEX UX_CrewTasks_Assignment ON dbo.CrewTasks(AssignmentId) WHERE AssignmentId IS NOT NULL;
CREATE INDEX IX_CrewTasks_Inbox ON dbo.CrewTasks(CrewId,Id) INCLUDE (ProjectId, State);
CREATE TABLE dbo.CrewTaskRouteHolds (
    ProjectId uniqueidentifier NOT NULL,
    RouteId uniqueidentifier NOT NULL,
    TaskId uniqueidentifier NOT NULL CONSTRAINT UQ_CrewTaskRouteHolds_Task UNIQUE,
    CONSTRAINT PK_CrewTaskRouteHolds PRIMARY KEY (ProjectId,RouteId),
    CONSTRAINT FK_CrewTaskRouteHolds_Task FOREIGN KEY (ProjectId,RouteId,TaskId) REFERENCES dbo.CrewTasks(ProjectId,RouteId,Id)
);
CREATE TABLE dbo.CrewTaskEvents (
    ProjectId uniqueidentifier NOT NULL,
    TaskId uniqueidentifier NOT NULL,
    [Version] bigint NOT NULL,
    ActorId uniqueidentifier NOT NULL,
    CrewId uniqueidentifier NULL,
    AssignmentId uniqueidentifier NULL,
    Action varchar(32) NOT NULL,
    OccurredAt datetimeoffset(7) NOT NULL,
    Detail nvarchar(2000) NULL,
    CONSTRAINT PK_CrewTaskEvents PRIMARY KEY (ProjectId,TaskId,[Version]),
    CONSTRAINT FK_CrewTaskEvents_Task FOREIGN KEY (ProjectId,TaskId) REFERENCES dbo.CrewTasks(ProjectId,Id)
);
CREATE INDEX IX_CrewTaskEvents_Assignee ON dbo.CrewTaskEvents(ProjectId,TaskId,CrewId);
ALTER TABLE dbo.ProjectFastTrackPolicyPins ADD CONSTRAINT FK_ProjectFastTrackPolicyPins_CrewTask
    FOREIGN KEY (ProjectId,TaskId) REFERENCES dbo.CrewTasks(ProjectId,Id);
