SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

BEGIN TRANSACTION;

IF COALESCE((SELECT MAX(MigrationId) FROM dbo.__EFMigrationsHistory WITH (UPDLOCK, HOLDLOCK)), N'')
    <> N'20261210113525_SurveyPlanParallelActiveScopes'
    THROW 51000, 'Expected survey scope migration at the head of the schema.', 1;

-- SQL rejects duplicate active keys before either the lookup index or history changes.
CREATE UNIQUE INDEX UX_SurveyPlans_ActiveScope
    ON dbo.SurveyPlans (ProjectId, RoadSectionId, SurveyType)
    WHERE [Status] IN (1, 2, 3);
DROP INDEX IX_SurveyPlans_ActiveScope ON dbo.SurveyPlans;

DELETE FROM dbo.__EFMigrationsHistory
    WHERE MigrationId = N'20261210113525_SurveyPlanParallelActiveScopes';

COMMIT TRANSACTION;
