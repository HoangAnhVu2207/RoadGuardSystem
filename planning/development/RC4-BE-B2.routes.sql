-- PROPOSED for owner integration before the B2 task schema. No migration or backfill is applied here.
-- Load explicit project route IDs selected by the consumer, with their sourced section/version pairs.
-- Publish a replacement mapping and its new GeometryVersion in one transaction.
-- Centerline stores a WGS84 JSON array of [longitude, latitude] positions in traveled order.

CREATE UNIQUE INDEX UX_RoadSections_ProjectId_Id
    ON dbo.RoadSections (ProjectId, Id);
CREATE UNIQUE INDEX UX_RoadSectionVersions_RoadSectionId_Id
    ON dbo.RoadSectionVersions (RoadSectionId, Id);

CREATE TABLE dbo.CrewTaskRoutes
(
    ProjectId uniqueidentifier NOT NULL,
    Id uniqueidentifier NOT NULL,
    GeometryVersion nvarchar(200) NOT NULL,
    Centerline nvarchar(max) NOT NULL,
    WarrantyEndsAt datetimeoffset(7) NOT NULL,
    CONSTRAINT PK_CrewTaskRoutes PRIMARY KEY (ProjectId, Id),
    CONSTRAINT FK_CrewTaskRoutes_Projects FOREIGN KEY (ProjectId) REFERENCES dbo.Projects (Id),
    CONSTRAINT CK_CrewTaskRoutes_GeometryVersion CHECK (LEN(GeometryVersion) > 0),
    CONSTRAINT CK_CrewTaskRoutes_Centerline CHECK (ISJSON(Centerline) = 1)
);

CREATE TABLE dbo.CrewTaskRouteSections
(
    ProjectId uniqueidentifier NOT NULL,
    RouteId uniqueidentifier NOT NULL,
    Ordinal int NOT NULL,
    RoadSectionId uniqueidentifier NOT NULL,
    RoadSectionVersionId uniqueidentifier NOT NULL,
    FromM float NOT NULL,
    ToM float NOT NULL,
    WidthM float NOT NULL,
    WarrantyEndsAt datetimeoffset(7) NOT NULL,
    CONSTRAINT PK_CrewTaskRouteSections PRIMARY KEY (ProjectId, RouteId, Ordinal),
    CONSTRAINT UQ_CrewTaskRouteSections_RoadSection UNIQUE (ProjectId, RouteId, RoadSectionId),
    CONSTRAINT FK_CrewTaskRouteSections_Routes FOREIGN KEY (ProjectId, RouteId)
        REFERENCES dbo.CrewTaskRoutes (ProjectId, Id),
    CONSTRAINT FK_CrewTaskRouteSections_RoadSections FOREIGN KEY (ProjectId, RoadSectionId)
        REFERENCES dbo.RoadSections (ProjectId, Id),
    CONSTRAINT FK_CrewTaskRouteSections_RoadSectionVersions FOREIGN KEY (RoadSectionId, RoadSectionVersionId)
        REFERENCES dbo.RoadSectionVersions (RoadSectionId, Id),
    CONSTRAINT CK_CrewTaskRouteSections_Measures CHECK (Ordinal >= 0 AND FromM >= 0 AND ToM > FromM AND WidthM > 0)
);
