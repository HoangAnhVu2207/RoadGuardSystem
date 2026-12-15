-- RC4.1 B5 additive DDL. Install after B1, B2 routes, B2 and B3 in an isolated database.
-- Official migration, data reconciliation and deployment are separate owner integration steps.
CREATE TABLE dbo.NormalRepairPackages (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_NormalRepairPackages PRIMARY KEY,
    ProjectId uniqueidentifier NOT NULL,
    RouteId uniqueidentifier NOT NULL,
    CurrentRevisionId uniqueidentifier NULL,
    TaskId uniqueidentifier NULL,
    State varchar(16) NOT NULL,
    [Version] bigint NOT NULL CONSTRAINT DF_NormalRepairPackages_Version DEFAULT 1,
    CreatedAt datetimeoffset(7) NOT NULL,
    ClosedAt datetimeoffset(7) NULL,
    ClosedBy uniqueidentifier NULL,
    CONSTRAINT UQ_NormalRepairPackages_Project UNIQUE (ProjectId, Id),
    CONSTRAINT FK_NormalRepairPackages_Route FOREIGN KEY (ProjectId, RouteId) REFERENCES dbo.CrewTaskRoutes(ProjectId, Id),
    CONSTRAINT FK_NormalRepairPackages_Task FOREIGN KEY (ProjectId, RouteId, TaskId) REFERENCES dbo.CrewTasks(ProjectId, RouteId, Id),
    CONSTRAINT FK_NormalRepairPackages_Closer FOREIGN KEY (ClosedBy) REFERENCES dbo.Users(Id),
    CONSTRAINT CK_NormalRepairPackages_State CHECK ([Version] > 0 AND (
        (State IN ('SUBMITTED', 'RETURNED', 'APPROVED', 'WITHDRAWN') AND TaskId IS NULL AND ClosedAt IS NULL AND ClosedBy IS NULL)
        OR (State = 'DISPATCHED' AND TaskId IS NOT NULL AND ClosedAt IS NULL AND ClosedBy IS NULL)
        OR (State = 'CLOSED' AND TaskId IS NOT NULL AND ClosedAt IS NOT NULL AND ClosedBy IS NOT NULL)))
);
CREATE UNIQUE INDEX UX_NormalRepairPackages_Task ON dbo.NormalRepairPackages(TaskId) WHERE TaskId IS NOT NULL;
CREATE INDEX IX_NormalRepairPackages_List ON dbo.NormalRepairPackages(ProjectId, CreatedAt, Id);

CREATE TABLE dbo.NormalRepairPlanRevisions (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_NormalRepairPlanRevisions PRIMARY KEY,
    PackageId uniqueidentifier NOT NULL,
    PreviousRevisionId uniqueidentifier NULL,
    State varchar(16) NOT NULL,
    GeometryVersion nvarchar(200) NOT NULL,
    FastTrackResultIds nvarchar(max) NOT NULL,
    ScopeSnapshot nvarchar(max) NOT NULL CONSTRAINT DF_NormalRepairPlanRevisions_Scope
        DEFAULT (NCHAR(123) + N'"defects":[],"targets":[],"evidence":[]' + NCHAR(125)),
    SubmittedBy uniqueidentifier NOT NULL,
    SubmittedAt datetimeoffset(7) NOT NULL,
    CONSTRAINT UQ_NormalRepairPlanRevisions_Package UNIQUE(PackageId, Id),
    CONSTRAINT FK_NormalRepairPlanRevisions_Package FOREIGN KEY (PackageId) REFERENCES dbo.NormalRepairPackages(Id),
    CONSTRAINT FK_NormalRepairPlanRevisions_Previous FOREIGN KEY (PackageId, PreviousRevisionId)
        REFERENCES dbo.NormalRepairPlanRevisions(PackageId, Id),
    CONSTRAINT FK_NormalRepairPlanRevisions_Submitter FOREIGN KEY (SubmittedBy) REFERENCES dbo.Users(Id),
    CONSTRAINT CK_NormalRepairPlanRevisions_Data CHECK (
        (PreviousRevisionId IS NULL OR PreviousRevisionId <> Id) AND ISJSON(FastTrackResultIds) = 1 AND ISJSON(ScopeSnapshot) = 1
        AND State IN ('SUBMITTED', 'RETURNED', 'APPROVED'))
);
CREATE UNIQUE INDEX UX_NormalRepairPlanRevisions_Root ON dbo.NormalRepairPlanRevisions(PackageId)
    WHERE PreviousRevisionId IS NULL;
CREATE UNIQUE INDEX UX_NormalRepairPlanRevisions_Successor ON dbo.NormalRepairPlanRevisions(PackageId, PreviousRevisionId)
    WHERE PreviousRevisionId IS NOT NULL;
ALTER TABLE dbo.NormalRepairPackages ADD CONSTRAINT FK_NormalRepairPackages_Head
    FOREIGN KEY (Id, CurrentRevisionId) REFERENCES dbo.NormalRepairPlanRevisions(PackageId, Id);

CREATE TABLE dbo.NormalRepairPlanItems (
    RevisionId uniqueidentifier NOT NULL,
    PackageId uniqueidentifier NOT NULL,
    DefectId uniqueidentifier NOT NULL,
    RoadSectionVersionId uniqueidentifier NOT NULL,
    Method nvarchar(2000) NOT NULL,
    CheckIds nvarchar(max) NOT NULL,
    Decision varchar(16) NULL,
    Reason nvarchar(2000) NULL,
    CONSTRAINT PK_NormalRepairPlanItems PRIMARY KEY (RevisionId, DefectId),
    CONSTRAINT FK_NormalRepairPlanItems_Revision FOREIGN KEY (PackageId, RevisionId)
        REFERENCES dbo.NormalRepairPlanRevisions(PackageId, Id),
    CONSTRAINT FK_NormalRepairPlanItems_Defect FOREIGN KEY (DefectId) REFERENCES dbo.Defects(Id),
    CONSTRAINT FK_NormalRepairPlanItems_Section FOREIGN KEY (RoadSectionVersionId) REFERENCES dbo.RoadSectionVersions(Id),
    CONSTRAINT CK_NormalRepairPlanItems_Data CHECK (LEN(TRIM(Method)) > 0 AND ISJSON(CheckIds) = 1 AND
        ((Decision IS NULL AND Reason IS NULL) OR (Decision IS NOT NULL AND Decision = 'PASS' AND Reason IS NULL)
         OR (Decision IS NOT NULL AND Decision = 'RETURN' AND Reason IS NOT NULL AND LEN(TRIM(Reason)) > 0)))
);

CREATE TABLE dbo.NormalRepairClaims (
    ProjectId uniqueidentifier NOT NULL,
    DefectId uniqueidentifier NOT NULL,
    PackageId uniqueidentifier NOT NULL,
    ReleasedAt datetimeoffset(7) NULL,
    CONSTRAINT PK_NormalRepairClaims PRIMARY KEY (PackageId, DefectId),
    CONSTRAINT FK_NormalRepairClaims_Package FOREIGN KEY (ProjectId, PackageId) REFERENCES dbo.NormalRepairPackages(ProjectId, Id),
    CONSTRAINT FK_NormalRepairClaims_Defect FOREIGN KEY (DefectId) REFERENCES dbo.Defects(Id)
);
CREATE UNIQUE INDEX UX_NormalRepairClaims_Active ON dbo.NormalRepairClaims(ProjectId, DefectId)
    WHERE ReleasedAt IS NULL;

CREATE TABLE dbo.NormalRepairRounds (
    TaskId uniqueidentifier NOT NULL,
    Round int NOT NULL,
    DueAt datetimeoffset(7) NOT NULL,
    SubmittedAt datetimeoffset(7) NULL,
    NextDueAt datetimeoffset(7) NULL,
    Timing nvarchar(max) NULL,
    CONSTRAINT PK_NormalRepairRounds PRIMARY KEY (TaskId, Round),
    CONSTRAINT FK_NormalRepairRounds_Task FOREIGN KEY (TaskId) REFERENCES dbo.CrewTasks(Id),
    CONSTRAINT CK_NormalRepairRounds_Data CHECK (Round > 0 AND (Timing IS NULL OR ISJSON(Timing) = 1))
);

CREATE TABLE dbo.NormalRepairRoundItems (
    TaskId uniqueidentifier NOT NULL,
    Round int NOT NULL,
    DefectId uniqueidentifier NOT NULL,
    AttemptId uniqueidentifier NOT NULL,
    Kind varchar(16) NOT NULL,
    PreviousAttemptId uniqueidentifier NULL,
    PointId uniqueidentifier NULL,
    SourceResultId uniqueidentifier NULL,
    ResultId uniqueidentifier NULL,
    Decision varchar(16) NULL,
    Reason nvarchar(2000) NULL,
    ReviewedAt datetimeoffset(7) NULL,
    ReviewedBy uniqueidentifier NULL,
    [Version] bigint NOT NULL CONSTRAINT DF_NormalRepairRoundItems_Version DEFAULT 1,
    CONSTRAINT PK_NormalRepairRoundItems PRIMARY KEY (TaskId, Round, DefectId),
    CONSTRAINT UQ_NormalRepairRoundItems_Attempt UNIQUE (AttemptId),
    CONSTRAINT UQ_NormalRepairRoundItems_Scope UNIQUE (TaskId, DefectId, AttemptId),
    CONSTRAINT FK_NormalRepairRoundItems_Round FOREIGN KEY (TaskId, Round) REFERENCES dbo.NormalRepairRounds(TaskId, Round),
    CONSTRAINT FK_NormalRepairRoundItems_Defect FOREIGN KEY (DefectId) REFERENCES dbo.Defects(Id),
    CONSTRAINT FK_NormalRepairRoundItems_Previous FOREIGN KEY (TaskId, DefectId, PreviousAttemptId)
        REFERENCES dbo.NormalRepairRoundItems(TaskId, DefectId, AttemptId),
    CONSTRAINT FK_NormalRepairRoundItems_Source FOREIGN KEY (SourceResultId) REFERENCES dbo.CrewTaskResults(Id),
    CONSTRAINT FK_NormalRepairRoundItems_Result FOREIGN KEY (ResultId) REFERENCES dbo.CrewTaskResults(Id),
    CONSTRAINT FK_NormalRepairRoundItems_Reviewer FOREIGN KEY (ReviewedBy) REFERENCES dbo.Users(Id),
    CONSTRAINT CK_NormalRepairRoundItems_Data CHECK ([Version] > 0
        AND (PreviousAttemptId IS NULL OR PreviousAttemptId <> AttemptId)
        AND ((Kind = 'NORMAL' AND PointId IS NULL AND SourceResultId IS NULL)
             OR (Kind = 'VERIFICATION' AND PointId IS NOT NULL AND SourceResultId IS NOT NULL AND PreviousAttemptId IS NOT NULL))
        AND ((Decision IS NULL AND Reason IS NULL AND ReviewedAt IS NULL AND ReviewedBy IS NULL)
             OR (Decision IS NOT NULL AND ResultId IS NOT NULL AND ReviewedAt IS NOT NULL AND ReviewedBy IS NOT NULL AND (
                 (Decision = 'ACCEPT' AND Reason IS NULL)
                 OR (Decision IN ('REWORK', 'VERIFY_AGAIN') AND Reason IS NOT NULL AND LEN(TRIM(Reason)) > 0)))))
);
CREATE UNIQUE INDEX UX_NormalRepairRoundItems_Receipt ON dbo.NormalRepairRoundItems(ResultId) WHERE ResultId IS NOT NULL;
CREATE UNIQUE INDEX UX_NormalRepairRoundItems_Point ON dbo.NormalRepairRoundItems(TaskId, Round, PointId)
    WHERE PointId IS NOT NULL;

CREATE TABLE dbo.NormalRepairWithdrawals (
    PackageId uniqueidentifier NOT NULL PRIMARY KEY,
    PlanRevisionId uniqueidentifier NOT NULL,
    ActorId uniqueidentifier NOT NULL REFERENCES dbo.Users(Id),
    WithdrawnAt datetimeoffset(7) NOT NULL,
    Reason nvarchar(2000) NOT NULL CHECK (LEN(TRIM(Reason)) > 0),
    FOREIGN KEY (PackageId,PlanRevisionId) REFERENCES dbo.NormalRepairPlanRevisions(PackageId,Id)
);

CREATE TABLE dbo.NormalRepairRecurrences (
    NewDefectId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.Defects(Id),
    PreviousDefectId uniqueidentifier NOT NULL,
    PackageId uniqueidentifier NOT NULL,
    TaskId uniqueidentifier NOT NULL,
    PriorAttemptId uniqueidentifier NOT NULL,
    ActorId uniqueidentifier NOT NULL REFERENCES dbo.Users(Id),
    LinkedAt datetimeoffset(7) NOT NULL,
    Reason nvarchar(2000) NOT NULL CHECK (LEN(TRIM(Reason)) > 0),
    CHECK (NewDefectId <> PreviousDefectId),
    FOREIGN KEY (PackageId,PreviousDefectId) REFERENCES dbo.NormalRepairClaims(PackageId,DefectId),
    FOREIGN KEY (TaskId,PreviousDefectId,PriorAttemptId) REFERENCES dbo.NormalRepairRoundItems(TaskId,DefectId,AttemptId)
);
EXEC(N'
CREATE TRIGGER dbo.TR_NormalRepairRecurrences_Scope ON dbo.NormalRepairRecurrences AFTER INSERT, UPDATE AS
BEGIN
    IF EXISTS (
        SELECT 1 FROM inserted i JOIN dbo.NormalRepairPackages p ON p.Id=i.PackageId
        JOIN dbo.Defects d ON d.Id=i.NewDefectId
        JOIN dbo.NormalRepairRoundItems a ON a.AttemptId=i.PriorAttemptId
        WHERE p.State<>''CLOSED'' OR p.TaskId<>i.TaskId OR d.ProjectId IS NULL OR d.ProjectId<>p.ProjectId
            OR a.Decision IS NULL OR a.Decision<>''ACCEPT'' OR i.LinkedAt<p.ClosedAt
    ) THROW 51084, ''Recurrence must reference the accepted defect in its closed package'', 1;
END');

CREATE TABLE dbo.NormalRepairObligationLinks (
    ObligationId uniqueidentifier NOT NULL,
    PackageId uniqueidentifier NOT NULL,
    DefectId uniqueidentifier NOT NULL,
    CONSTRAINT PK_NormalRepairObligationLinks PRIMARY KEY (PackageId, ObligationId),
    CONSTRAINT FK_NormalRepairObligationLinks_Obligation FOREIGN KEY (ObligationId) REFERENCES dbo.RepairObligations(Id),
    CONSTRAINT FK_NormalRepairObligationLinks_Claim FOREIGN KEY (PackageId, DefectId)
        REFERENCES dbo.NormalRepairClaims(PackageId, DefectId)
);

EXEC(N'
CREATE TRIGGER dbo.TR_NormalRepairPlanItems_Scope ON dbo.NormalRepairPlanItems AFTER INSERT, UPDATE AS
BEGIN
    IF EXISTS (
        SELECT 1 FROM inserted i JOIN dbo.NormalRepairPackages p ON p.Id=i.PackageId
        WHERE NOT EXISTS (SELECT 1 FROM dbo.Defects d
                WHERE d.Id=i.DefectId AND d.ProjectId=p.ProjectId AND d.RoadSectionVersionId=i.RoadSectionVersionId)
            OR NOT EXISTS (SELECT 1 FROM dbo.CrewTaskRouteSections s WHERE s.ProjectId=p.ProjectId
                AND s.RouteId=p.RouteId AND s.RoadSectionVersionId=i.RoadSectionVersionId)
    ) THROW 51080, ''NORMAL plan item must match the package project, route and defect section'', 1;
END');
EXEC(N'
CREATE TRIGGER dbo.TR_NormalRepairClaims_Scope ON dbo.NormalRepairClaims AFTER INSERT, UPDATE AS
BEGIN
    IF EXISTS (
        SELECT 1 FROM inserted i JOIN dbo.Defects d ON d.Id=i.DefectId
        WHERE d.ProjectId IS NULL OR d.ProjectId<>i.ProjectId
    ) THROW 51081, ''NORMAL claim must match the defect project'', 1;
END');
EXEC(N'
CREATE TRIGGER dbo.TR_NormalRepairRoundItems_Scope ON dbo.NormalRepairRoundItems AFTER INSERT, UPDATE AS
BEGIN
    IF EXISTS (
        SELECT 1 FROM inserted i JOIN dbo.CrewTasks task ON task.Id=i.TaskId
        WHERE (i.ResultId IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM dbo.CrewTaskResults r WHERE r.Id=i.ResultId AND r.ProjectId=task.ProjectId
                AND r.TaskId=i.TaskId AND r.AssignmentId=task.AssignmentId AND r.Round=i.Round
                AND r.DefectId=i.DefectId AND r.Kind=i.Kind AND r.PointId IS NOT NULL
                AND (i.Kind=''NORMAL'' OR r.PointId=i.PointId)))
            OR (i.PreviousAttemptId IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM dbo.NormalRepairRoundItems previous WHERE previous.AttemptId=i.PreviousAttemptId
                    AND previous.TaskId=i.TaskId AND previous.DefectId=i.DefectId AND previous.Round<i.Round))
            OR (i.SourceResultId IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM dbo.CrewTaskResults r WHERE r.Id=i.SourceResultId AND r.ProjectId=task.ProjectId
                    AND r.TaskId=i.TaskId AND r.AssignmentId=task.AssignmentId AND r.Round<i.Round
                    AND r.DefectId=i.DefectId AND r.Kind=''NORMAL'' AND r.PointId=i.PointId))
    ) THROW 51083, ''NORMAL receipt and predecessor must match the round scope'', 1;
END');
EXEC(N'
CREATE TRIGGER dbo.TR_NormalRepairObligationLinks_Scope ON dbo.NormalRepairObligationLinks AFTER INSERT, UPDATE AS
BEGIN
    IF EXISTS (
        SELECT 1 FROM inserted i JOIN dbo.NormalRepairPackages p ON p.Id=i.PackageId
        JOIN dbo.RepairObligations o ON o.Id=i.ObligationId
        WHERE o.ProjectId<>p.ProjectId OR o.DefectId<>i.DefectId OR o.Kind<>1
    ) THROW 51082, ''NORMAL obligation must be a formal repair matching the claim project and defect'', 1;
END');

