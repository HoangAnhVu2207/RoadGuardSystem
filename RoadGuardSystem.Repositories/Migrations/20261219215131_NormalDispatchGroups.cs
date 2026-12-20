using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class NormalDispatchGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NormalDispatchGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    State = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ClosureReason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NormalDispatchGroups", x => x.Id);
                    table.UniqueConstraint("AK_NormalDispatchGroups_Id_ProjectId", x => new { x.Id, x.ProjectId });
                    table.CheckConstraint("CK_NormalDispatchGroups_State", "[State] IN ('PLANNED','COMPLETED','CANCELLED')");
                });

            migrationBuilder.CreateTable(
                name: "NormalGroupingContexts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PackageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    PhysicalRoadId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RouteVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceSubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ChainageMeters = table.Column<decimal>(type: "decimal(16,3)", precision: 16, scale: 3, nullable: false),
                    RoadPart = table.Column<string>(type: "varchar(80)", unicode: false, maxLength: 80, nullable: false),
                    MethodCode = table.Column<string>(type: "varchar(80)", unicode: false, maxLength: 80, nullable: false),
                    ApprovedPlanHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    IsUrgent = table.Column<bool>(type: "bit", nullable: false),
                    DeclaredBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DeclaredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NormalGroupingContexts", x => x.Id);
                    table.UniqueConstraint("AK_NormalGroupingContexts_Id_ProjectId_ItemId_PackageId_DefectId", x => new { x.Id, x.ProjectId, x.ItemId, x.PackageId, x.DefectId });
                    table.ForeignKey(
                        name: "FK_NormalGroupingContexts_FieldInspectionSubmissions_SourceSubmissionId",
                        column: x => x.SourceSubmissionId,
                        principalTable: "FieldInspectionSubmissions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NormalGroupingContexts_RepairItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "RepairItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NormalGroupDispatchIntents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CrewId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RequestJson = table.Column<string>(type: "nvarchar(max)", maxLength: 524288, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NormalGroupDispatchIntents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NormalGroupDispatchIntents_NormalDispatchGroups_GroupId_ProjectId",
                        columns: x => new { x.GroupId, x.ProjectId },
                        principalTable: "NormalDispatchGroups",
                        principalColumns: new[] { "Id", "ProjectId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NormalDispatchGroupMembers",
                columns: table => new
                {
                    GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContextId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PackageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActiveReservation = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NormalDispatchGroupMembers", x => new { x.GroupId, x.ItemId });
                    table.ForeignKey(
                        name: "FK_NormalDispatchGroupMembers_NormalDispatchGroups_GroupId_ProjectId",
                        columns: x => new { x.GroupId, x.ProjectId },
                        principalTable: "NormalDispatchGroups",
                        principalColumns: new[] { "Id", "ProjectId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NormalDispatchGroupMembers_NormalGroupingContexts_ContextId_ProjectId_ItemId_PackageId_DefectId",
                        columns: x => new { x.ContextId, x.ProjectId, x.ItemId, x.PackageId, x.DefectId },
                        principalTable: "NormalGroupingContexts",
                        principalColumns: new[] { "Id", "ProjectId", "ItemId", "PackageId", "DefectId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NormalGroupDispatchSteps",
                columns: table => new
                {
                    IntentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    State = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    Code = table.Column<string>(type: "varchar(120)", unicode: false, maxLength: 120, nullable: true),
                    ObservedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NormalGroupDispatchSteps", x => new { x.IntentId, x.ItemId });
                    table.ForeignKey(
                        name: "FK_NormalGroupDispatchSteps_NormalGroupDispatchIntents_IntentId",
                        column: x => x.IntentId,
                        principalTable: "NormalGroupDispatchIntents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NormalGroupDispatchSteps_RepairItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "RepairItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NormalDispatchGroupMembers_ContextId_ProjectId_ItemId_PackageId_DefectId",
                table: "NormalDispatchGroupMembers",
                columns: new[] { "ContextId", "ProjectId", "ItemId", "PackageId", "DefectId" });

            migrationBuilder.CreateIndex(
                name: "IX_NormalDispatchGroupMembers_GroupId_ProjectId",
                table: "NormalDispatchGroupMembers",
                columns: new[] { "GroupId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_NormalDispatchGroupMembers_ItemId",
                table: "NormalDispatchGroupMembers",
                column: "ItemId",
                unique: true,
                filter: "[ActiveReservation]=1");

            migrationBuilder.CreateIndex(
                name: "IX_NormalDispatchGroups_ProjectId_CreatedAt_Id",
                table: "NormalDispatchGroups",
                columns: new[] { "ProjectId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_NormalGroupDispatchIntents_GroupId_ProjectId",
                table: "NormalGroupDispatchIntents",
                columns: new[] { "GroupId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_NormalGroupDispatchSteps_ItemId",
                table: "NormalGroupDispatchSteps",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_NormalGroupingContexts_ItemId_Revision",
                table: "NormalGroupingContexts",
                columns: new[] { "ItemId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NormalGroupingContexts_SourceSubmissionId",
                table: "NormalGroupingContexts",
                column: "SourceSubmissionId");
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
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_NormalDispatchGroups_History ON dbo.NormalDispatchGroups AFTER UPDATE, DELETE AS
                BEGIN
                  SET NOCOUNT ON;
                  IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id=d.Id WHERE i.Id IS NULL OR
                    i.ProjectId<>d.ProjectId OR i.Name<>d.Name OR i.CreatedBy<>d.CreatedBy OR i.CreatedAt<>d.CreatedAt OR
                    d.State<>'PLANNED' OR i.State NOT IN ('COMPLETED','CANCELLED') OR i.ClosedAt IS NULL OR i.ClosedAt<d.CreatedAt OR i.ClosureReason IS NULL)
                    THROW 53319, 'NORMAL group scope history cannot be rewritten or deleted.', 1;
                  IF EXISTS (SELECT 1 FROM inserted g JOIN dbo.NormalDispatchGroupMembers m ON m.GroupId=g.Id
                    JOIN dbo.RepairItems i ON i.Id=m.ItemId JOIN dbo.RepairObligations o ON o.Id=i.ObligationId
                    WHERE g.State='COMPLETED' AND (i.State<>7 OR i.EffectiveDecisionId IS NULL OR
                      o.EffectiveResolutionDecisionId IS NULL OR o.EffectiveResolutionDecisionId<>i.EffectiveDecisionId))
                    THROW 53320, 'Every retained group member must have a valid final result.', 1;
                END
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_NormalDispatchGroupMembers_History ON dbo.NormalDispatchGroupMembers AFTER UPDATE, DELETE AS
                BEGIN
                  SET NOCOUNT ON;
                  IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.GroupId=d.GroupId AND i.ItemId=d.ItemId
                    LEFT JOIN dbo.NormalDispatchGroups g ON g.Id=i.GroupId WHERE i.GroupId IS NULL OR
                    i.ProjectId<>d.ProjectId OR i.ContextId<>d.ContextId OR i.PackageId<>d.PackageId OR i.DefectId<>d.DefectId OR
                    d.ActiveReservation<>1 OR i.ActiveReservation<>0 OR g.State NOT IN ('COMPLETED','CANCELLED'))
                    THROW 53321, 'NORMAL members are retained; only closure releases their reservation.', 1;
                END
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_NormalGroupDispatchIntents_Immutable ON dbo.NormalGroupDispatchIntents INSTEAD OF UPDATE, DELETE AS
                BEGIN SET NOCOUNT ON; THROW 53323, 'Original dispatch intent cannot be rewritten.', 1; END
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_NormalGroupDispatchSteps_History ON dbo.NormalGroupDispatchSteps AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                  SET NOCOUNT ON;
                  IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.IntentId=d.IntentId AND i.ItemId=d.ItemId
                    WHERE i.ItemId IS NULL OR d.State<>'PENDING' OR i.State<>'COMMITTED' OR i.ObservedAt IS NULL OR i.Code IS NOT NULL)
                    THROW 53324, 'A native dispatch step can commit once; its history cannot be deleted or rewritten.', 1;
                  IF EXISTS (SELECT 1 FROM inserted i WHERE i.State NOT IN ('PENDING','COMMITTED') OR NOT EXISTS (
                    SELECT 1 FROM dbo.NormalGroupDispatchIntents intent JOIN dbo.NormalDispatchGroupMembers m ON m.GroupId=intent.GroupId
                    WHERE intent.Id=i.IntentId AND m.ItemId=i.ItemId AND m.ProjectId=intent.ProjectId))
                    THROW 53325, 'Dispatch steps must belong to the retained group scope.', 1;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.NormalGroupingContexts) OR EXISTS (SELECT 1 FROM dbo.NormalDispatchGroups)
                  THROW 53322, 'Retained NORMAL coordination history prevents destructive downgrade.', 1;
                """);
            migrationBuilder.DropTable(
                name: "NormalDispatchGroupMembers");

            migrationBuilder.DropTable(
                name: "NormalGroupDispatchSteps");

            migrationBuilder.DropTable(
                name: "NormalGroupingContexts");

            migrationBuilder.DropTable(
                name: "NormalGroupDispatchIntents");

            migrationBuilder.DropTable(
                name: "NormalDispatchGroups");
        }
    }
}
