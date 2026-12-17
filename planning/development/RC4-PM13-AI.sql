IF OBJECT_ID(N'dbo.DroneAiSources', N'U') IS NULL
CREATE TABLE dbo.DroneAiSources (
    ClipId uniqueidentifier PRIMARY KEY REFERENCES dbo.DroneMissionClips(Id),
    MissionId uniqueidentifier NOT NULL REFERENCES dbo.DroneMissions(Id),
    ProjectId uniqueidentifier NOT NULL REFERENCES dbo.Projects(Id),
    DatasetId uniqueidentifier NOT NULL UNIQUE REFERENCES dbo.SurveyDataVersions(Id)
);

IF OBJECT_ID(N'dbo.AiMissionFrames', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AiMissionFrames (
        ProjectId uniqueidentifier NOT NULL REFERENCES dbo.Projects(Id),
        MissionId uniqueidentifier NOT NULL REFERENCES dbo.DroneMissions(Id),
        CandidateId uniqueidentifier PRIMARY KEY REFERENCES dbo.AIDetections(Id),
        SourceId uniqueidentifier NOT NULL UNIQUE,
        RouteVersionId uniqueidentifier NOT NULL REFERENCES dbo.RoadSectionVersions(Id),
        FrameFileId uniqueidentifier NOT NULL REFERENCES dbo.Files(Id),
        EvidenceId uniqueidentifier NOT NULL UNIQUE,
        FrameFileVersion nvarchar(128) NOT NULL,
        Latitude decimal(10,7) NULL,
        Longitude decimal(10,7) NULL,
        AccuracyMeters decimal(10,3) NULL,
        RowVersion rowversion NOT NULL
    );
    CREATE INDEX IX_AiMissionFrames_ProjectMission ON dbo.AiMissionFrames(ProjectId, MissionId, CandidateId);
END;
