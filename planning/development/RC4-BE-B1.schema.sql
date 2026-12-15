-- B1 additive schema for review by the migration owner. Run as one transaction.
-- This batch is also executed against the API fixture's disposable database.
CREATE TABLE dbo.ProjectFastTrackPolicyDrafts (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_ProjectFastTrackPolicyDrafts PRIMARY KEY,
    ProjectId uniqueidentifier NOT NULL,
    BaseRevisionId uniqueidentifier NULL,
    CreatedAt datetimeoffset(7) NOT NULL,
    CreatedBy uniqueidentifier NOT NULL,
    Definition nvarchar(max) NOT NULL,
    [Version] rowversion NOT NULL,
    CONSTRAINT UQ_ProjectFastTrackPolicyDrafts_Scope UNIQUE (ProjectId, Id),
    CONSTRAINT FK_ProjectFastTrackPolicyDrafts_Projects FOREIGN KEY (ProjectId) REFERENCES dbo.Projects(Id),
    CONSTRAINT FK_ProjectFastTrackPolicyDrafts_Users FOREIGN KEY (CreatedBy) REFERENCES dbo.Users(Id),
    CONSTRAINT CK_ProjectFastTrackPolicyDrafts_Json CHECK (ISJSON(Definition) = 1)
);
CREATE INDEX IX_ProjectFastTrackPolicyDrafts_Latest
    ON dbo.ProjectFastTrackPolicyDrafts(ProjectId, BaseRevisionId, CreatedAt DESC, Id DESC);
CREATE TABLE dbo.ProjectFastTrackPolicyRevisions (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_ProjectFastTrackPolicyRevisions PRIMARY KEY,
    ProjectId uniqueidentifier NOT NULL,
    DraftId uniqueidentifier NOT NULL,
    RevisionNo int NOT NULL,
    EffectiveAt datetimeoffset(7) NOT NULL,
    ValidUntil datetimeoffset(7) NULL,
    PublishedBy uniqueidentifier NOT NULL,
    Methods nvarchar(max) NOT NULL,
    [Version] rowversion NOT NULL,
    CONSTRAINT UQ_ProjectFastTrackPolicyRevisions_Scope UNIQUE (ProjectId, Id),
    CONSTRAINT UQ_ProjectFastTrackPolicyRevisions_Number UNIQUE (ProjectId, RevisionNo),
    CONSTRAINT UQ_ProjectFastTrackPolicyRevisions_Draft UNIQUE (ProjectId, DraftId),
    CONSTRAINT FK_ProjectFastTrackPolicyRevisions_Draft FOREIGN KEY (ProjectId, DraftId)
        REFERENCES dbo.ProjectFastTrackPolicyDrafts(ProjectId, Id),
    CONSTRAINT FK_ProjectFastTrackPolicyRevisions_Users FOREIGN KEY (PublishedBy) REFERENCES dbo.Users(Id),
    CONSTRAINT CK_ProjectFastTrackPolicyRevisions_Validity CHECK (RevisionNo > 0 AND (ValidUntil IS NULL OR ValidUntil > EffectiveAt)),
    CONSTRAINT CK_ProjectFastTrackPolicyRevisions_Json CHECK (ISJSON(Methods) = 1)
);
ALTER TABLE dbo.ProjectFastTrackPolicyDrafts ADD CONSTRAINT FK_ProjectFastTrackPolicyDrafts_Base
    FOREIGN KEY (ProjectId, BaseRevisionId) REFERENCES dbo.ProjectFastTrackPolicyRevisions(ProjectId, Id);
CREATE TABLE dbo.ProjectFastTrackPolicyRules (
    RevisionId uniqueidentifier NOT NULL,
    Code varchar(80) COLLATE DATABASE_DEFAULT NOT NULL,
    Definition nvarchar(max) NOT NULL,
    CONSTRAINT PK_ProjectFastTrackPolicyRules PRIMARY KEY (RevisionId, Code),
    CONSTRAINT FK_ProjectFastTrackPolicyRules_Revision FOREIGN KEY (RevisionId) REFERENCES dbo.ProjectFastTrackPolicyRevisions(Id),
    CONSTRAINT FK_ProjectFastTrackPolicyRules_DefectType FOREIGN KEY (Code) REFERENCES dbo.DefectTypes(Code),
    CONSTRAINT CK_ProjectFastTrackPolicyRules_Code CHECK (Code COLLATE Latin1_General_100_BIN2 IN (
        'ALLIGATOR_CRACK','LONGITUDINAL_CRACK','OBLIQUE_CRACK','POTHOLE','REPAIR_PATCH','TRANSVERSE_CRACK')),
    CONSTRAINT CK_ProjectFastTrackPolicyRules_Json CHECK (
        ISJSON(Definition) = 1 AND JSON_VALUE(Definition, '$.code') IS NOT NULL
        AND JSON_VALUE(Definition, '$.code') COLLATE Latin1_General_100_BIN2 = Code COLLATE Latin1_General_100_BIN2)
);
CREATE TABLE dbo.ProjectFastTrackPolicyHeads (
    ProjectId uniqueidentifier NOT NULL CONSTRAINT PK_ProjectFastTrackPolicyHeads PRIMARY KEY,
    RevisionId uniqueidentifier NOT NULL,
    [Version] rowversion NOT NULL,
    CONSTRAINT FK_ProjectFastTrackPolicyHeads_Revision FOREIGN KEY (ProjectId, RevisionId)
        REFERENCES dbo.ProjectFastTrackPolicyRevisions(ProjectId, Id)
);
CREATE TABLE dbo.ProjectFastTrackPolicyPins (
    TaskId uniqueidentifier NOT NULL CONSTRAINT PK_ProjectFastTrackPolicyPins PRIMARY KEY,
    ProjectId uniqueidentifier NOT NULL,
    RevisionId uniqueidentifier NOT NULL,
    AssignedAt datetimeoffset(7) NOT NULL,
    ReleasedAt datetimeoffset(7) NULL,
    CONSTRAINT FK_ProjectFastTrackPolicyPins_Revision FOREIGN KEY (ProjectId, RevisionId)
        REFERENCES dbo.ProjectFastTrackPolicyRevisions(ProjectId, Id),
    CONSTRAINT CK_ProjectFastTrackPolicyPins_Dates CHECK (ReleasedAt IS NULL OR ReleasedAt >= AssignedAt)
);
CREATE INDEX IX_ProjectFastTrackPolicyPins_Held ON dbo.ProjectFastTrackPolicyPins(ProjectId)
    INCLUDE (ReleasedAt) WHERE ReleasedAt IS NULL;

