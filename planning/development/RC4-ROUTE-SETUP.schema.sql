-- Additive R4 route setup schema. Install after the Crew route registry in the authorized database.
-- Existing registry rows stay readable and are archived only when the PM replaces them.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @routeSetupLock int;
EXEC @routeSetupLock = sys.sp_getapplock @Resource=N'RoadGuardR4RouteSetupSchema',
    @LockMode=N'Exclusive', @LockOwner=N'Transaction', @LockTimeout=30000;
IF @routeSetupLock < 0 THROW 51000, 'Route setup schema lock unavailable.', 1;
IF OBJECT_ID(N'dbo.CrewTaskRouteSections', N'U') IS NULL
    THROW 51000, 'Install the Crew route registry before route setup.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.RoadSegmentSets')
        AND name=N'UX_RoadSegmentSets_SectionVersion_Id')
    CREATE UNIQUE INDEX UX_RoadSegmentSets_SectionVersion_Id ON dbo.RoadSegmentSets(RoadSectionVersionId, Id);
IF OBJECT_ID(N'dbo.ProjectRouteRevisions', N'U') IS NULL
    CREATE TABLE dbo.ProjectRouteRevisions (
        ProjectId uniqueidentifier NOT NULL,
        RouteId uniqueidentifier NOT NULL,
        GeometryVersion nvarchar(200) NOT NULL,
        Centerline nvarchar(max) NOT NULL,
        WarrantyEndsAt datetimeoffset(7) NOT NULL,
        EngineeringUtmSrid int NULL,
        MeasuredVertices nvarchar(max) NULL,
        ContentHash varchar(64) NULL,
        CONSTRAINT PK_ProjectRouteRevisions PRIMARY KEY (ProjectId, RouteId, GeometryVersion),
        CONSTRAINT FK_ProjectRouteRevisions_Route FOREIGN KEY(ProjectId, RouteId)
            REFERENCES dbo.CrewTaskRoutes(ProjectId, Id),
        CONSTRAINT CK_ProjectRouteRevisions_Snapshot CHECK (ISJSON(Centerline)=1 AND
            ((EngineeringUtmSrid IS NULL AND MeasuredVertices IS NULL AND ContentHash IS NULL) OR
             (EngineeringUtmSrid IS NOT NULL AND EngineeringUtmSrid IN (32648,32649) AND MeasuredVertices IS NOT NULL
              AND ContentHash IS NOT NULL AND LEN(ContentHash)=64 AND ISJSON(MeasuredVertices)=1 AND LEN(GeometryVersion)<=128)))
    );
IF OBJECT_ID(N'dbo.ProjectRouteRevisionSections', N'U') IS NULL
    CREATE TABLE dbo.ProjectRouteRevisionSections (
        ProjectId uniqueidentifier NOT NULL,
        RouteId uniqueidentifier NOT NULL,
        GeometryVersion nvarchar(200) NOT NULL,
        Ordinal int NOT NULL,
        RoadSectionId uniqueidentifier NOT NULL,
        RoadSectionVersionId uniqueidentifier NOT NULL,
        SegmentSetId uniqueidentifier NULL,
        ReverseSection bit NULL,
        FromM float NOT NULL,
        ToM float NOT NULL,
        WidthM float NOT NULL,
        WidthIntervals nvarchar(max) NULL,
        WarrantyEndsAt datetimeoffset(7) NOT NULL,
        CONSTRAINT PK_ProjectRouteRevisionSections PRIMARY KEY (ProjectId, RouteId, GeometryVersion, Ordinal),
        CONSTRAINT UQ_ProjectRouteRevisionSections_Section UNIQUE (ProjectId, RouteId, GeometryVersion, RoadSectionId),
        CONSTRAINT FK_ProjectRouteRevisionSections_Revision FOREIGN KEY(ProjectId, RouteId, GeometryVersion)
            REFERENCES dbo.ProjectRouteRevisions(ProjectId, RouteId, GeometryVersion),
        CONSTRAINT FK_ProjectRouteRevisionSections_Section FOREIGN KEY(ProjectId, RoadSectionId)
            REFERENCES dbo.RoadSections(ProjectId, Id),
        CONSTRAINT FK_ProjectRouteRevisionSections_SectionVersion FOREIGN KEY(RoadSectionId, RoadSectionVersionId)
            REFERENCES dbo.RoadSectionVersions(RoadSectionId, Id),
        CONSTRAINT FK_ProjectRouteRevisionSections_PublishedSet FOREIGN KEY(RoadSectionVersionId, SegmentSetId)
            REFERENCES dbo.RoadSegmentSets(RoadSectionVersionId, Id),
        CONSTRAINT CK_ProjectRouteRevisionSections_Data CHECK (Ordinal>=0 AND FromM>=0 AND ToM>FromM AND WidthM>0 AND
            ((SegmentSetId IS NULL AND ReverseSection IS NULL AND WidthIntervals IS NULL) OR
             (SegmentSetId IS NOT NULL AND ReverseSection IS NOT NULL AND WidthIntervals IS NOT NULL AND ISJSON(WidthIntervals)=1)))
    );
COMMIT TRANSACTION;
