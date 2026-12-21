using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class FieldPolicyNormalSourceReuse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.AlterColumn<Guid>(
                name: "SourceSubmissionId",
                table: "NormalGroupingContexts",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AddColumn<Guid>(
                name: "MeasuredSourceId",
                table: "NormalGroupingContexts",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MeasuredSourceVersion",
                table: "NormalGroupingContexts",
                type: "varchar(24)",
                unicode: false,
                maxLength: 24,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FieldPolicyNormalPlanSources",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MeasuredSourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MeasuredSourceVersion = table.Column<string>(type: "varchar(24)", unicode: false, maxLength: 24, nullable: false),
                    ContentHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ProposedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProposedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldPolicyNormalPlanSources", x => x.ItemId);
                    table.ForeignKey(
                        name: "FK_FieldPolicyNormalPlanSources_Defects_DefectId",
                        column: x => x.DefectId,
                        principalTable: "Defects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyNormalPlanSources_FieldPolicyNormalReferrals_MeasuredSourceId",
                        column: x => x.MeasuredSourceId,
                        principalTable: "FieldPolicyNormalReferrals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyNormalPlanSources_RepairItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "RepairItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyNormalPlanSources_Users_ProposedBy",
                        column: x => x.ProposedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NormalGroupingContexts_MeasuredSourceId",
                table: "NormalGroupingContexts",
                column: "MeasuredSourceId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_NormalGroupingContext_Source",
                table: "NormalGroupingContexts",
                sql: "([SourceSubmissionId] IS NOT NULL AND [MeasuredSourceId] IS NULL AND [MeasuredSourceVersion] IS NULL) OR ([SourceSubmissionId] IS NULL AND [MeasuredSourceId] IS NOT NULL AND [MeasuredSourceVersion] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyNormalPlanSources_DefectId",
                table: "FieldPolicyNormalPlanSources",
                column: "DefectId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyNormalPlanSources_MeasuredSourceId",
                table: "FieldPolicyNormalPlanSources",
                column: "MeasuredSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyNormalPlanSources_ProposedBy",
                table: "FieldPolicyNormalPlanSources",
                column: "ProposedBy");

            migrationBuilder.AddForeignKey(
                name: "FK_NormalGroupingContexts_FieldPolicyNormalReferrals_MeasuredSourceId",
                table: "NormalGroupingContexts",
                column: "MeasuredSourceId",
                principalTable: "FieldPolicyNormalReferrals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_NormalGroupingContexts_Immutable ON dbo.NormalGroupingContexts AFTER INSERT,UPDATE,DELETE AS
                BEGIN
                 SET NOCOUNT ON;
                 IF EXISTS(SELECT 1 FROM deleted) THROW 53317,'Declared grouping source history is immutable.',1;
                 IF EXISTS(SELECT 1 FROM inserted c WHERE c.Revision<1 OR c.ChainageMeters<0 OR NOT EXISTS(
                  SELECT 1 FROM dbo.RepairItems i JOIN dbo.RepairObligations o ON o.Id=i.ObligationId
                  JOIN dbo.RepairActualScopes s ON s.ObligationId=o.Id
                  WHERE i.Id=c.ItemId AND i.ProjectId=c.ProjectId AND i.PackageId=c.PackageId AND i.DefectId=c.DefectId
                   AND i.Mode=1 AND i.State=2 AND i.ApprovedPlanHash=c.ApprovedPlanHash AND i.ApprovedBy IS NOT NULL
                   AND s.PhysicalRoadId=c.PhysicalRoadId AND c.ChainageMeters BETWEEN s.[From] AND s.[To]
                   AND (
                    (c.MeasuredSourceId IS NULL AND c.SourceSubmissionId IS NOT NULL AND EXISTS(
                     SELECT 1 FROM dbo.FieldInspectionSubmissions f JOIN dbo.FieldInspectionTasks t ON t.Id=f.TaskId
                     WHERE f.Id=c.SourceSubmissionId AND f.ProjectId=c.ProjectId AND t.ProjectId=c.ProjectId AND t.DefectId=c.DefectId
                      AND f.ContentHash=c.SourceHash AND f.Readiness='READY' AND t.RoadSectionVersionId=c.RouteVersionId
                      AND EXISTS(SELECT 1 FROM dbo.FieldInspectionReviews r WHERE r.ProjectId=c.ProjectId AND r.TaskId=t.Id
                       AND r.SubmissionId=f.Id AND r.Decision='CONFIRM')))
                    OR
                    (c.SourceSubmissionId IS NULL AND c.MeasuredSourceId IS NOT NULL AND EXISTS(
                     SELECT 1 FROM dbo.FieldPolicyNormalReferrals r JOIN dbo.FieldPolicyPointExecutions p ON p.Id=r.PointId
                     JOIN dbo.FieldPolicyPointEntries e ON e.Id=r.AssessmentId JOIN dbo.FieldInspectionTasks t ON t.Id=p.ParentTaskId
                     WHERE r.Id=c.MeasuredSourceId AND r.ProjectId=c.ProjectId AND r.DefectId=c.DefectId AND r.State='ACCEPTED'
                      AND r.ContentHash=c.SourceHash AND e.ContentHash=c.SourceHash AND e.PointId=p.Id AND e.Kind='ASSESSMENT'
                      AND p.ProjectId=c.ProjectId AND p.StartOriginId IS NULL AND p.LatestAssessmentId=e.Id
                      AND t.RoadSectionVersionId=c.RouteVersionId
                      AND (p.DefectId=c.DefectId OR EXISTS(SELECT 1 FROM dbo.FieldDiscoveries d
                       WHERE d.Id=p.SourceId AND d.ProjectId=c.ProjectId AND d.DefectId=c.DefectId AND d.State IN('KEEP_NEW','LINK_EXISTING')))))
                   )
                 )) THROW 53318,'Grouping context must pin an approved NORMAL plan and accepted same-scope source.',1;
                END
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldPolicyNormalPlanSources_Immutable ON dbo.FieldPolicyNormalPlanSources AFTER INSERT,UPDATE,DELETE AS
                BEGIN
                 SET NOCOUNT ON;
                 IF EXISTS(SELECT 1 FROM deleted) THROW 53420,'NORMAL measured source pins are immutable.',1;
                 IF EXISTS(SELECT 1 FROM inserted x LEFT JOIN dbo.RepairItems i ON i.Id=x.ItemId
                  LEFT JOIN dbo.FieldPolicyNormalReferrals r ON r.Id=x.MeasuredSourceId
                  WHERE i.Id IS NULL OR i.ProjectId<>x.ProjectId OR i.DefectId<>x.DefectId OR i.Mode<>1
                   OR i.ProposedBy<>x.ProposedBy OR r.Id IS NULL OR r.ProjectId<>x.ProjectId OR r.DefectId<>x.DefectId
                   OR r.State<>'ACCEPTED' OR r.ContentHash<>x.ContentHash)
                  THROW 53421,'NORMAL measured source must be an actual accepted same-project Defect dossier.',1;
                END
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER [TR_FieldInspectionEvidenceReuseDecisions_Scope] ON [dbo].[FieldInspectionEvidenceReuseDecisions] AFTER INSERT AS
                                BEGIN
                                    SET NOCOUNT ON;
                                    IF EXISTS (SELECT 1 FROM inserted i LEFT JOIN [FieldInspectionTasks] t ON t.[Id]=i.[TaskId]
                                        WHERE t.[Id] IS NULL OR t.[ProjectId]<>i.[ProjectId] OR t.[LifecycleVersion]<>2 OR i.[SourceKind] NOT IN ('REPORTER','DRONE','POINT_MEASUREMENT') OR LEN(LTRIM(RTRIM(i.[Reason])))=0
                                OR ISJSON(i.[ProvenanceJson])<>1
                                OR NOT EXISTS (SELECT 1 FROM [Files] f WHERE f.[Id]=i.[FileId] AND f.[Checksum]=i.[FileChecksum])
                                OR (i.[SourceKind]='REPORTER' AND NOT EXISTS
                                    (SELECT 1 FROM [DefectSourceLinks] link JOIN [FileScopes] fs ON fs.[FileId]=i.[FileId]
                                     WHERE link.[DefectId]=t.[DefectId] AND link.[ProjectId]=i.[ProjectId]
                                       AND link.[SourceKind]=1 AND link.[EndedAt] IS NULL
                                       AND fs.[ProjectId] IS NULL AND fs.[TargetId] IS NULL AND fs.[Purpose]='REPORT_PHOTO'
                                       AND (EXISTS (SELECT 1 FROM [ReportOriginalEvidence] e WHERE e.[Id]=i.[SourceEvidenceId]
                                            AND e.[ReportId]=link.[ReportSourceId] AND e.[FileId]=i.[FileId] AND e.[OwnerUserId]=fs.[OwnerUserId])
                                        OR EXISTS (SELECT 1 FROM [ReportSupplementEvidence] e WHERE e.[Id]=i.[SourceEvidenceId]
                                            AND e.[ReportId]=link.[ReportSourceId] AND e.[FileId]=i.[FileId] AND e.[OwnerUserId]=fs.[OwnerUserId]))))
                                OR (i.[SourceKind]='POINT_MEASUREMENT' AND NOT EXISTS (
                                    SELECT 1 FROM dbo.FieldPolicyNormalPlanSources pin
                                    JOIN dbo.FieldPolicyNormalReferrals r ON r.Id=pin.MeasuredSourceId
                                    JOIN dbo.FieldPolicyPointEntries e ON e.Id=r.AssessmentId
                                    CROSS APPLY OPENJSON(e.PayloadJson,'$.photos') WITH (
                                      FileId uniqueidentifier '$.fileId', Purpose varchar(20) '$.purpose', Checksum nvarchar(64) '$.checksumSha256') photo
                                    WHERE pin.ItemId=t.RepairItemId AND pin.ProjectId=i.ProjectId AND pin.DefectId=t.DefectId
                                     AND r.Id=i.SourceEvidenceId AND r.ProjectId=i.ProjectId AND r.DefectId=t.DefectId AND r.State='ACCEPTED'
                                     AND photo.FileId=i.FileId AND photo.Checksum=i.FileChecksum AND photo.Purpose IN('BEFORE','MEASUREMENT')
                                     AND JSON_VALUE(i.ProvenanceJson,'$.source.purpose')=photo.Purpose))
                                OR (i.[SourceKind]='DRONE' AND NOT EXISTS
                                    (SELECT 1 FROM [SurveyFiles] sf JOIN [FileScopes] fs ON fs.[FileId]=sf.[FileId]
                                     WHERE sf.[Id]=i.[SourceEvidenceId] AND sf.[FileId]=i.[FileId] AND sf.[SurveyId]=t.[SurveyId]
                                       AND fs.[ProjectId]=i.[ProjectId] AND fs.[Purpose] IN ('SURVEY_VIDEO','TELEMETRY'))))
                                        THROW 51131, 'FIELD history scope, lineage or provenance is invalid.', 1;
                                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER [TR_FieldInspectionEvidenceReuseDecisions_Scope] ON [dbo].[FieldInspectionEvidenceReuseDecisions] AFTER INSERT AS
                                BEGIN
                                    SET NOCOUNT ON;
                                    IF EXISTS (SELECT 1 FROM inserted i LEFT JOIN [FieldInspectionTasks] t ON t.[Id]=i.[TaskId]
                                        WHERE t.[Id] IS NULL OR t.[ProjectId]<>i.[ProjectId] OR t.[LifecycleVersion]<>2 OR i.[SourceKind] NOT IN ('REPORTER','DRONE') OR LEN(LTRIM(RTRIM(i.[Reason])))=0
                                OR ISJSON(i.[ProvenanceJson])<>1
                                OR NOT EXISTS (SELECT 1 FROM [Files] f WHERE f.[Id]=i.[FileId] AND f.[Checksum]=i.[FileChecksum])
                                OR (i.[SourceKind]='REPORTER' AND NOT EXISTS
                                    (SELECT 1 FROM [DefectSourceLinks] link JOIN [FileScopes] fs ON fs.[FileId]=i.[FileId]
                                     WHERE link.[DefectId]=t.[DefectId] AND link.[ProjectId]=i.[ProjectId]
                                       AND link.[SourceKind]=1 AND link.[EndedAt] IS NULL
                                       AND fs.[ProjectId] IS NULL AND fs.[TargetId] IS NULL AND fs.[Purpose]='REPORT_PHOTO'
                                       AND (EXISTS (SELECT 1 FROM [ReportOriginalEvidence] e WHERE e.[Id]=i.[SourceEvidenceId]
                                            AND e.[ReportId]=link.[ReportSourceId] AND e.[FileId]=i.[FileId] AND e.[OwnerUserId]=fs.[OwnerUserId])
                                        OR EXISTS (SELECT 1 FROM [ReportSupplementEvidence] e WHERE e.[Id]=i.[SourceEvidenceId]
                                            AND e.[ReportId]=link.[ReportSourceId] AND e.[FileId]=i.[FileId] AND e.[OwnerUserId]=fs.[OwnerUserId]))))
                                OR (i.[SourceKind]='DRONE' AND NOT EXISTS
                                    (SELECT 1 FROM [SurveyFiles] sf JOIN [FileScopes] fs ON fs.[FileId]=sf.[FileId]
                                     WHERE sf.[Id]=i.[SourceEvidenceId] AND sf.[FileId]=i.[FileId] AND sf.[SurveyId]=t.[SurveyId]
                                       AND fs.[ProjectId]=i.[ProjectId] AND fs.[Purpose] IN ('SURVEY_VIDEO','TELEMETRY'))))
                                        THROW 51131, 'FIELD history scope, lineage or provenance is invalid.', 1;
                                END
                """);
            migrationBuilder.Sql("""
                IF EXISTS(SELECT 1 FROM dbo.FieldInspectionEvidenceReuseDecisions WHERE SourceKind='POINT_MEASUREMENT') OR EXISTS(SELECT 1 FROM dbo.FieldPolicyNormalPlanSources) OR EXISTS(SELECT 1 FROM dbo.NormalGroupingContexts WHERE MeasuredSourceId IS NOT NULL) THROW 53429,'Preserve accepted measurement and NORMAL proposal history; destructive downgrade denied.',1;
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_NormalGroupingContexts_Immutable ON dbo.NormalGroupingContexts AFTER INSERT, UPDATE, DELETE AS
                                BEGIN
                                  SET NOCOUNT ON;
                                  IF EXISTS (SELECT 1 FROM deleted) THROW 53317, 'Declared grouping source history is immutable.', 1;
                                  IF EXISTS (SELECT 1 FROM inserted c WHERE c.Revision < 1 OR c.ChainageMeters < 0 OR NOT EXISTS (
                                    SELECT 1 FROM dbo.RepairItems i JOIN dbo.RepairObligations o ON o.Id=i.ObligationId
                                    JOIN dbo.RepairActualScopes s ON s.ObligationId=o.Id
                                    JOIN dbo.FieldInspectionSubmissions f ON f.Id=c.SourceSubmissionId
                                    JOIN dbo.FieldInspectionTasks t ON t.Id=f.TaskId
                                    WHERE i.Id=c.ItemId AND i.ProjectId=c.ProjectId AND i.PackageId=c.PackageId AND i.DefectId=c.DefectId
                                      AND i.Mode=1 AND i.State=2 AND i.ApprovedPlanHash=c.ApprovedPlanHash AND i.ApprovedBy IS NOT NULL
                                      AND f.ProjectId=c.ProjectId AND t.ProjectId=c.ProjectId AND t.DefectId=c.DefectId
                                      AND f.ContentHash=c.SourceHash AND f.Readiness='READY' AND t.RoadSectionVersionId=c.RouteVersionId
                                      AND s.PhysicalRoadId=c.PhysicalRoadId AND c.ChainageMeters BETWEEN s.[From] AND s.[To]
                                      AND EXISTS (SELECT 1 FROM dbo.FieldInspectionReviews r WHERE r.ProjectId=c.ProjectId AND r.TaskId=t.Id
                                        AND r.SubmissionId=f.Id AND r.Decision='CONFIRM')
                                  )) THROW 53318, 'Grouping context must pin an approved NORMAL plan and accepted same-scope source.', 1;
                                END
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_NormalGroupingContexts_FieldPolicyNormalReferrals_MeasuredSourceId",
                table: "NormalGroupingContexts");

            migrationBuilder.DropTable(
                name: "FieldPolicyNormalPlanSources");

            migrationBuilder.DropIndex(
                name: "IX_NormalGroupingContexts_MeasuredSourceId",
                table: "NormalGroupingContexts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_NormalGroupingContext_Source",
                table: "NormalGroupingContexts");

            migrationBuilder.DropColumn(
                name: "MeasuredSourceId",
                table: "NormalGroupingContexts");

            migrationBuilder.DropColumn(
                name: "MeasuredSourceVersion",
                table: "NormalGroupingContexts");

            migrationBuilder.AlterColumn<Guid>(
                name: "SourceSubmissionId",
                table: "NormalGroupingContexts",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);
        }
    }
}
