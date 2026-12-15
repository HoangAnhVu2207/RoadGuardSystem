-- RC4.1 B3 proposal/test DDL. Install after B2. Anh owns official migration and DB integration.
CREATE TABLE dbo.CrewTaskResults (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_CrewTaskResults PRIMARY KEY,
    ProjectId uniqueidentifier NOT NULL,
    TaskId uniqueidentifier NOT NULL,
    AssignmentId uniqueidentifier NOT NULL,
    Round int NOT NULL,
    ClientResultId uniqueidentifier NOT NULL,
    PayloadHash char(64) NOT NULL,
    DefectId uniqueidentifier NULL,
    LocalDefectId uniqueidentifier NULL,
    VerificationTargetId uniqueidentifier NULL,
    PointId uniqueidentifier NULL,
    Kind varchar(16) NOT NULL,
    ResultJson nvarchar(max) NOT NULL,
    State varchar(24) NOT NULL,
    Severity varchar(16) NULL,
    ReceivedAt datetimeoffset(7) NOT NULL,
    [Version] bigint NOT NULL CONSTRAINT DF_CrewTaskResults_Version DEFAULT 1,
    CONSTRAINT FK_CrewTaskResults_Task FOREIGN KEY (ProjectId,TaskId) REFERENCES dbo.CrewTasks(ProjectId,Id),
    CONSTRAINT UQ_CrewTaskResults_Source UNIQUE (TaskId,AssignmentId,Round,ClientResultId),
    CONSTRAINT CK_CrewTaskResults_Data CHECK (Round>0 AND [Version]>0 AND ISJSON(ResultJson)=1
        AND Kind IN ('OBSERVATION','VERIFICATION','FAST_TRACK','NORMAL')
        AND State IN ('PENDING_PM','ACCEPTED','VERIFICATION_REQUIRED','TO_NORMAL'))
);
CREATE INDEX IX_CrewTaskResults_Project ON dbo.CrewTaskResults(ProjectId,TaskId,Id);
CREATE UNIQUE INDEX UX_CrewTaskResults_NormalDefect ON dbo.CrewTaskResults(TaskId,AssignmentId,Round,DefectId)
    WHERE Kind='NORMAL' AND DefectId IS NOT NULL;
CREATE UNIQUE INDEX UX_CrewTaskResults_Verification ON dbo.CrewTaskResults(TaskId,AssignmentId,Round,VerificationTargetId)
    WHERE VerificationTargetId IS NOT NULL;
CREATE TABLE dbo.CrewTaskResultBatches (
    TaskId uniqueidentifier NOT NULL,
    AssignmentId uniqueidentifier NOT NULL,
    Round int NOT NULL,
    BatchId uniqueidentifier NOT NULL,
    PayloadHash char(64) NOT NULL,
    Outcome nvarchar(max) NOT NULL,
    CONSTRAINT PK_CrewTaskResultBatches PRIMARY KEY (TaskId,AssignmentId,Round,BatchId),
    CONSTRAINT FK_CrewTaskResultBatches_Task FOREIGN KEY (TaskId) REFERENCES dbo.CrewTasks(Id),
    CONSTRAINT CK_CrewTaskResultBatches_Data CHECK (Round>0 AND ISJSON(Outcome)=1)
);
CREATE TABLE dbo.CrewTaskLocalDefects (
    TaskId uniqueidentifier NOT NULL,
    AssignmentId uniqueidentifier NOT NULL,
    LocalDefectId uniqueidentifier NOT NULL,
    DefectId uniqueidentifier NOT NULL CONSTRAINT UQ_CrewTaskLocalDefects_Defect UNIQUE,
    CONSTRAINT PK_CrewTaskLocalDefects PRIMARY KEY (TaskId,AssignmentId,LocalDefectId),
    CONSTRAINT FK_CrewTaskLocalDefects_Task FOREIGN KEY (TaskId) REFERENCES dbo.CrewTasks(Id)
);
CREATE TABLE dbo.CrewTaskResultReviews (
    ResultId uniqueidentifier NOT NULL,
    [Version] bigint NOT NULL,
    ActorId uniqueidentifier NOT NULL,
    Decision varchar(16) NOT NULL,
    Severity varchar(16) NULL,
    Reason nvarchar(2000) NULL,
    ReviewedAt datetimeoffset(7) NOT NULL,
    CONSTRAINT PK_CrewTaskResultReviews PRIMARY KEY (ResultId,[Version]),
    CONSTRAINT FK_CrewTaskResultReviews_Result FOREIGN KEY (ResultId) REFERENCES dbo.CrewTaskResults(Id),
    CONSTRAINT FK_CrewTaskResultReviews_Actor FOREIGN KEY (ActorId) REFERENCES dbo.Users(Id),
    CONSTRAINT CK_CrewTaskResultReviews_Data CHECK ([Version]>1 AND Decision IN ('ACCEPT','VERIFY_AGAIN','TO_NORMAL'))
);
