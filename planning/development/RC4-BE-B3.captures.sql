-- RC4.1 B3 proposal DDL for isolated tests. Install after RC4-BE-B2.schema.sql.
-- The server-side sync writer must verify the device signature and bind every source field before insert.
-- CREW_TASK_CAPTURE v3 writes the signed source and the sync receipt in one transaction.
CREATE TABLE dbo.CrewTaskCaptureSources (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_CrewTaskCaptureSources PRIMARY KEY,
    ProjectId uniqueidentifier NOT NULL,
    TaskId uniqueidentifier NOT NULL,
    AssignmentId uniqueidentifier NOT NULL,
    CrewId uniqueidentifier NOT NULL,
    RevisionId uniqueidentifier NOT NULL,
    DeviceRegistrationId uniqueidentifier NOT NULL,
    DeviceId uniqueidentifier NOT NULL,
    SnapshotId uniqueidentifier NOT NULL,
    TimeAnchorId uniqueidentifier NOT NULL,
    Round int NOT NULL,
    OriginId uniqueidentifier NOT NULL,
    CaptureOriginId uniqueidentifier NOT NULL,
    ClientResultId uniqueidentifier NOT NULL,
    Purpose varchar(6) COLLATE Latin1_General_100_BIN2 NOT NULL,
    ChecksumSha256 char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    CapturedAt datetimeoffset(7) NOT NULL,
    Latitude float NULL,
    Longitude float NULL,
    AccuracyMeters float NULL,
    MediaType varchar(120) COLLATE Latin1_General_100_BIN2 NOT NULL,
    SizeBytes bigint NOT NULL,
    SignedPayloadSha256 char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    RecordedAt datetimeoffset(7) NOT NULL,
    CONSTRAINT FK_CrewTaskCaptureSources_Task FOREIGN KEY (ProjectId, TaskId) REFERENCES dbo.CrewTasks(ProjectId, Id),
    CONSTRAINT FK_CrewTaskCaptureSources_Crew FOREIGN KEY (CrewId) REFERENCES dbo.Users(Id),
    CONSTRAINT FK_CrewTaskCaptureSources_Revision FOREIGN KEY (ProjectId, RevisionId)
        REFERENCES dbo.ProjectFastTrackPolicyRevisions(ProjectId, Id),
    CONSTRAINT FK_CrewTaskCaptureSources_Device FOREIGN KEY (DeviceRegistrationId, ProjectId)
        REFERENCES dbo.OfflineDeviceRegistrations(Id, ProjectId),
    CONSTRAINT UQ_CrewTaskCaptureSources_Origin UNIQUE (ProjectId, OriginId),
    CONSTRAINT UQ_CrewTaskCaptureSources_Capture UNIQUE (ProjectId, CaptureOriginId),
    CONSTRAINT CK_CrewTaskCaptureSources_Declaration CHECK (Round > 0 AND OriginId <> ClientResultId
        AND Purpose IN ('BEFORE','AFTER') AND SizeBytes BETWEEN 1 AND 20971520 AND CapturedAt <= RecordedAt
        AND MediaType IN ('image/jpeg','image/png')
        AND LEN(ChecksumSha256) = 64 AND ChecksumSha256 NOT LIKE '%[^0-9a-f]%'
        AND LEN(SignedPayloadSha256) = 64 AND SignedPayloadSha256 NOT LIKE '%[^0-9a-f]%'),
    CONSTRAINT CK_CrewTaskCaptureSources_Location CHECK (
        (Purpose = 'AFTER' AND Latitude IS NULL AND Longitude IS NULL AND AccuracyMeters IS NULL)
        OR (Latitude IS NOT NULL AND Longitude IS NOT NULL AND AccuracyMeters IS NOT NULL
            AND Latitude BETWEEN -90 AND 90 AND Longitude BETWEEN -180 AND 180 AND AccuracyMeters BETWEEN 0 AND 60))
);
CREATE TABLE dbo.CrewTaskCaptureAdmissions (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_CrewTaskCaptureAdmissions PRIMARY KEY,
    SourceId uniqueidentifier NOT NULL CONSTRAINT UQ_CrewTaskCaptureAdmissions_Source UNIQUE,
    AdmittedAt datetimeoffset(7) NOT NULL,
    CONSTRAINT FK_CrewTaskCaptureAdmissions_Source FOREIGN KEY (SourceId) REFERENCES dbo.CrewTaskCaptureSources(Id)
);
-- A multipart restart must retain this file ID while replacing the underlying upload attempt.
CREATE TABLE dbo.CrewTaskCaptureUploads (
    AdmissionId uniqueidentifier NOT NULL CONSTRAINT PK_CrewTaskCaptureUploads PRIMARY KEY,
    FileId uniqueidentifier NOT NULL CONSTRAINT UQ_CrewTaskCaptureUploads_File UNIQUE,
    CONSTRAINT FK_CrewTaskCaptureUploads_Admission FOREIGN KEY (AdmissionId) REFERENCES dbo.CrewTaskCaptureAdmissions(Id),
    CONSTRAINT FK_CrewTaskCaptureUploads_File FOREIGN KEY (FileId) REFERENCES dbo.Files(Id)
);
EXEC(N'CREATE TRIGGER dbo.TR_CrewTaskCaptureSources_Immutable ON dbo.CrewTaskCaptureSources
    AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW 51000, ''Crew capture sources are append-only.'', 1; END');
EXEC(N'CREATE TRIGGER dbo.TR_CrewTaskCaptureAdmissions_Immutable ON dbo.CrewTaskCaptureAdmissions
    AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW 51000, ''Crew capture admissions are append-only.'', 1; END');
EXEC(N'CREATE TRIGGER dbo.TR_CrewTaskCaptureUploads_Immutable ON dbo.CrewTaskCaptureUploads
    AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW 51000, ''Crew capture upload bindings are append-only.'', 1; END');
