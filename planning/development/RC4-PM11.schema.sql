-- PM11 additive upgrade. Apply in the RC4 transaction after B3 and the route setup.
IF COL_LENGTH(N'dbo.CrewTaskCaptureSources', N'Purpose') = 6
BEGIN
    ALTER TABLE dbo.CrewTaskCaptureSources DROP CONSTRAINT
        CK_CrewTaskCaptureSources_Declaration, CK_CrewTaskCaptureSources_Location;
    ALTER TABLE dbo.CrewTaskCaptureSources ALTER COLUMN Purpose varchar(17) COLLATE Latin1_General_100_BIN2 NOT NULL;
    ALTER TABLE dbo.CrewTaskCaptureSources WITH CHECK ADD
        CONSTRAINT CK_CrewTaskCaptureSources_Declaration CHECK (Round > 0 AND OriginId <> ClientResultId
            AND Purpose IN ('BEFORE','AFTER','CURRENT_CONDITION') AND SizeBytes BETWEEN 1 AND 20971520
            AND CapturedAt <= RecordedAt AND MediaType IN ('image/jpeg','image/png')
            AND LEN(ChecksumSha256) = 64 AND ChecksumSha256 NOT LIKE '%[^0-9a-f]%'
            AND LEN(SignedPayloadSha256) = 64 AND SignedPayloadSha256 NOT LIKE '%[^0-9a-f]%'),
        CONSTRAINT CK_CrewTaskCaptureSources_Location CHECK (
            (Purpose = 'AFTER' AND Latitude IS NULL AND Longitude IS NULL AND AccuracyMeters IS NULL)
            OR (Latitude IS NOT NULL AND Longitude IS NOT NULL AND AccuracyMeters IS NOT NULL
                AND Latitude BETWEEN -90 AND 90 AND Longitude BETWEEN -180 AND 180 AND AccuracyMeters BETWEEN 0 AND 60));
END;

IF OBJECT_ID(N'dbo.CrewTaskIncidentCandidates', N'U') IS NULL
CREATE TABLE dbo.CrewTaskIncidentCandidates (
    TaskId uniqueidentifier NOT NULL,
    AssignmentId uniqueidentifier NOT NULL,
    Round int NOT NULL,
    BatchId uniqueidentifier NOT NULL,
    ClientResultId uniqueidentifier NOT NULL,
    DefectId uniqueidentifier NULL,
    LocalDefectId uniqueidentifier NULL,
    VerificationTargetId uniqueidentifier NULL,
    DefectCode varchar(32) NOT NULL,
    RejectionCode varchar(64) NOT NULL,
    BeforeIds nvarchar(512) NOT NULL,
    CONSTRAINT PK_CrewTaskIncidentCandidates PRIMARY KEY (TaskId,AssignmentId,Round,BatchId,ClientResultId),
    CONSTRAINT FK_CrewTaskIncidentCandidates_Task FOREIGN KEY (TaskId) REFERENCES dbo.CrewTasks(Id),
    CONSTRAINT CK_CrewTaskIncidentCandidates_Before CHECK (ISJSON(BeforeIds) = 1)
);

IF OBJECT_ID(N'dbo.CrewTaskIncidents', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CrewTaskIncidents (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_CrewTaskIncidents PRIMARY KEY,
        ProjectId uniqueidentifier NOT NULL,
        TaskId uniqueidentifier NOT NULL,
        AssignmentId uniqueidentifier NOT NULL,
        Round int NOT NULL,
        ClientResultId uniqueidentifier NOT NULL,
        DefectId uniqueidentifier NULL,
        LocalDefectId uniqueidentifier NULL,
        VerificationTargetId uniqueidentifier NULL,
        DefectCode varchar(32) NOT NULL,
        State varchar(16) NOT NULL,
        Reason varchar(32) NOT NULL,
        RejectionCode varchar(64) NOT NULL,
        BeforeLockProven bit NOT NULL,
        BeforeOriginIds nvarchar(512) NOT NULL,
        SourceIds nvarchar(512) NOT NULL,
        Anchor nvarchar(512) NULL,
        VerificationAttemptId uniqueidentifier NULL,
        RequestedAt datetimeoffset(7) NULL,
        ConditionEvidence nvarchar(max) NULL,
        Decision varchar(24) NULL,
        [Version] bigint NOT NULL,
        CONSTRAINT FK_CrewTaskIncidents_Task FOREIGN KEY (ProjectId, TaskId) REFERENCES dbo.CrewTasks(ProjectId, Id),
        CONSTRAINT UQ_CrewTaskIncidents_Source UNIQUE (TaskId, AssignmentId, Round, ClientResultId),
        CONSTRAINT CK_CrewTaskIncidents_State CHECK (Round > 0 AND [Version] > 0
            AND State IN ('OPEN','VERIFY_REQUIRED','REVIEW_REQUIRED','CONCLUDED','RECOVERED')
            AND ISJSON(BeforeOriginIds) = 1 AND ISJSON(SourceIds) = 1 AND (Anchor IS NULL OR ISJSON(Anchor) = 1)
            AND (ConditionEvidence IS NULL OR ISJSON(ConditionEvidence) = 1))
    );
    CREATE UNIQUE INDEX UX_CrewTaskIncidents_Attempt ON dbo.CrewTaskIncidents(VerificationAttemptId)
        WHERE VerificationAttemptId IS NOT NULL;
END;

IF OBJECT_ID(N'dbo.CrewTaskIncidentEvents', N'U') IS NULL
CREATE TABLE dbo.CrewTaskIncidentEvents (
    IncidentId uniqueidentifier NOT NULL,
    [Version] bigint NOT NULL,
    ActorId uniqueidentifier NOT NULL,
    State varchar(16) NOT NULL,
    At datetimeoffset(7) NOT NULL,
    Detail nvarchar(max) NOT NULL,
    CONSTRAINT PK_CrewTaskIncidentEvents PRIMARY KEY (IncidentId, [Version]),
    CONSTRAINT FK_CrewTaskIncidentEvents_Incident FOREIGN KEY (IncidentId) REFERENCES dbo.CrewTaskIncidents(Id),
    CONSTRAINT CK_CrewTaskIncidentEvents_Detail CHECK (ISJSON(Detail) = 1)
);
