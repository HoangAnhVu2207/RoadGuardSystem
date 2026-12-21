using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class FieldRepairPoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_FieldDiscoveries_Id_ProjectId_ParentTaskId_ParentAssignmentId_CrewId",
                table: "FieldDiscoveries",
                columns: new[] { "Id", "ProjectId", "ParentTaskId", "ParentAssignmentId", "CrewId" });

            migrationBuilder.CreateTable(
                name: "FieldRepairPointEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PointId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", maxLength: 131072, nullable: false),
                    ContentHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldRepairPointEntries", x => x.Id);
                    table.UniqueConstraint("AK_FieldRepairPointEntries_Id_PointId_ProjectId", x => new { x.Id, x.PointId, x.ProjectId });
                    table.CheckConstraint("CK_FieldRepairPointEntries_Payload", "ISJSON([PayloadJson])=1 AND [Kind] IN ('ASSESSMENT','START','FINISH','SUBMISSION','SUPPLEMENT_REQUIRED','CONFIRMED')");
                    table.ForeignKey(
                        name: "FK_FieldRepairPointEntries_Users_ActorId",
                        column: x => x.ActorId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FieldRepairPoints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentAssignmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CrewId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RuleVersion = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    LatestAssessmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LatestSubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    StartOriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FinishOriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ParentStartOriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OriginalWindowStartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    OriginalWindowExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ConfirmedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ConfirmedDefectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldRepairPoints", x => x.Id);
                    table.UniqueConstraint("AK_FieldRepairPoints_Id_ProjectId", x => new { x.Id, x.ProjectId });
                    table.CheckConstraint("CK_FieldRepairPoints_Confirmation", "([State]='CONFIRMED' AND [ConfirmedAt] IS NOT NULL AND [ConfirmedBy] IS NOT NULL AND [ConfirmedDefectId] IS NOT NULL AND [LatestSubmissionId] IS NOT NULL AND [FinishedAt] IS NOT NULL AND [ConfirmedAt]>=[FinishedAt]) OR ([State]<>'CONFIRMED' AND [ConfirmedAt] IS NULL AND [ConfirmedBy] IS NULL AND [ConfirmedDefectId] IS NULL)");
                    table.CheckConstraint("CK_FieldRepairPoints_Finish", "([FinishedAt] IS NULL AND [FinishOriginId] IS NULL) OR ([StartedAt] IS NOT NULL AND [FinishedAt]>=[StartedAt] AND [FinishOriginId] IS NOT NULL)");
                    table.CheckConstraint("CK_FieldRepairPoints_State", "[State] IN ('RECORDED','ASSESSED','IN_PROGRESS','FINISHED','PENDING_REVIEW','SUPPLEMENT_REQUIRED','CONFIRMED') AND [RuleVersion]=2");
                    table.CheckConstraint("CK_FieldRepairPoints_Window", "([StartedAt] IS NULL AND [StartOriginId] IS NULL AND [ParentStartOriginId] IS NULL AND [OriginalWindowStartedAt] IS NULL AND [OriginalWindowExpiresAt] IS NULL) OR ([StartedAt] IS NOT NULL AND [StartOriginId] IS NOT NULL AND [ParentStartOriginId] IS NOT NULL AND [OriginalWindowStartedAt] IS NOT NULL AND [OriginalWindowExpiresAt] IS NOT NULL AND [StartedAt]>=[OriginalWindowStartedAt] AND [StartedAt]<[OriginalWindowExpiresAt] AND [OriginalWindowExpiresAt]<=DATEADD(hour,24,[OriginalWindowStartedAt]))");
                    table.ForeignKey(
                        name: "FK_FieldRepairPoints_Defects_ConfirmedDefectId",
                        column: x => x.ConfirmedDefectId,
                        principalTable: "Defects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldRepairPoints_FieldDiscoveries_Id_ProjectId_ParentTaskId_ParentAssignmentId_CrewId",
                        columns: x => new { x.Id, x.ProjectId, x.ParentTaskId, x.ParentAssignmentId, x.CrewId },
                        principalTable: "FieldDiscoveries",
                        principalColumns: new[] { "Id", "ProjectId", "ParentTaskId", "ParentAssignmentId", "CrewId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldRepairPoints_FieldRepairPointEntries_LatestAssessmentId_Id_ProjectId",
                        columns: x => new { x.LatestAssessmentId, x.Id, x.ProjectId },
                        principalTable: "FieldRepairPointEntries",
                        principalColumns: new[] { "Id", "PointId", "ProjectId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldRepairPoints_FieldRepairPointEntries_LatestSubmissionId_Id_ProjectId",
                        columns: x => new { x.LatestSubmissionId, x.Id, x.ProjectId },
                        principalTable: "FieldRepairPointEntries",
                        principalColumns: new[] { "Id", "PointId", "ProjectId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldRepairPoints_FieldTaskStartOrigins_ParentStartOriginId",
                        column: x => x.ParentStartOriginId,
                        principalTable: "FieldTaskStartOrigins",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldRepairPoints_Users_ConfirmedBy",
                        column: x => x.ConfirmedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPointEntries_ActorId",
                table: "FieldRepairPointEntries",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPointEntries_PointId_ProjectId",
                table: "FieldRepairPointEntries",
                columns: new[] { "PointId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPointEntries_PointId_RecordedAt_Id",
                table: "FieldRepairPointEntries",
                columns: new[] { "PointId", "RecordedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPointEntries_ProjectId_OriginId",
                table: "FieldRepairPointEntries",
                columns: new[] { "ProjectId", "OriginId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPoints_ConfirmedBy",
                table: "FieldRepairPoints",
                column: "ConfirmedBy");

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPoints_ConfirmedDefectId",
                table: "FieldRepairPoints",
                column: "ConfirmedDefectId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPoints_Id_ProjectId_ParentTaskId_ParentAssignmentId_CrewId",
                table: "FieldRepairPoints",
                columns: new[] { "Id", "ProjectId", "ParentTaskId", "ParentAssignmentId", "CrewId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPoints_LatestAssessmentId_Id_ProjectId",
                table: "FieldRepairPoints",
                columns: new[] { "LatestAssessmentId", "Id", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPoints_LatestSubmissionId_Id_ProjectId",
                table: "FieldRepairPoints",
                columns: new[] { "LatestSubmissionId", "Id", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPoints_ParentStartOriginId",
                table: "FieldRepairPoints",
                column: "ParentStartOriginId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPoints_ParentTaskId_ParentAssignmentId_Id",
                table: "FieldRepairPoints",
                columns: new[] { "ParentTaskId", "ParentAssignmentId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPoints_ProjectId_FinishOriginId",
                table: "FieldRepairPoints",
                columns: new[] { "ProjectId", "FinishOriginId" },
                unique: true,
                filter: "[FinishOriginId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPoints_ProjectId_StartOriginId",
                table: "FieldRepairPoints",
                columns: new[] { "ProjectId", "StartOriginId" },
                unique: true,
                filter: "[StartOriginId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPoints_ProjectId_State_Id",
                table: "FieldRepairPoints",
                columns: new[] { "ProjectId", "State", "Id" });

            migrationBuilder.AddForeignKey(
                name: "FK_FieldRepairPointEntries_FieldRepairPoints_PointId_ProjectId",
                table: "FieldRepairPointEntries",
                columns: new[] { "PointId", "ProjectId" },
                principalTable: "FieldRepairPoints",
                principalColumns: new[] { "Id", "ProjectId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER [dbo].[TR_FieldRepairPoints_Context]
                ON [dbo].[FieldRepairPoints] AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id=d.Id WHERE i.Id IS NULL)
                        THROW 53301, 'Repair points are retained history and cannot be deleted.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON i.Id=d.Id WHERE
                        i.ProjectId<>d.ProjectId OR i.ParentTaskId<>d.ParentTaskId OR i.ParentAssignmentId<>d.ParentAssignmentId OR
                        i.CrewId<>d.CrewId OR i.RuleVersion<>d.RuleVersion OR i.CreatedAt<>d.CreatedAt)
                        THROW 53302, 'The original point context cannot be changed.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON i.Id=d.Id WHERE d.StartOriginId IS NOT NULL AND
                        (i.StartOriginId IS NULL OR i.StartOriginId<>d.StartOriginId OR i.StartedAt IS NULL OR i.StartedAt<>d.StartedAt OR
                         i.ParentStartOriginId IS NULL OR i.ParentStartOriginId<>d.ParentStartOriginId OR
                         i.OriginalWindowStartedAt IS NULL OR i.OriginalWindowStartedAt<>d.OriginalWindowStartedAt OR
                         i.OriginalWindowExpiresAt IS NULL OR i.OriginalWindowExpiresAt<>d.OriginalWindowExpiresAt OR
                         i.LatestAssessmentId IS NULL OR i.LatestAssessmentId<>d.LatestAssessmentId))
                        THROW 53303, 'A point cannot renew or rewrite its established start window.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON i.Id=d.Id WHERE d.FinishOriginId IS NOT NULL AND
                        (i.FinishOriginId IS NULL OR i.FinishOriginId<>d.FinishOriginId OR i.FinishedAt IS NULL OR i.FinishedAt<>d.FinishedAt))
                        THROW 53304, 'A performed finish cannot be replaced.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON i.Id=d.Id WHERE d.State='CONFIRMED' AND
                        (i.State<>d.State OR i.ConfirmedAt IS NULL OR i.ConfirmedAt<>d.ConfirmedAt OR
                         i.ConfirmedBy IS NULL OR i.ConfirmedBy<>d.ConfirmedBy OR i.ConfirmedDefectId IS NULL OR
                         i.ConfirmedDefectId<>d.ConfirmedDefectId OR i.LatestSubmissionId IS NULL OR i.LatestSubmissionId<>d.LatestSubmissionId))
                        THROW 53305, 'A confirmed result remains immutable.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.FieldTaskStartOrigins o ON o.Id=i.ParentStartOriginId WHERE
                        o.ProjectId<>i.ProjectId OR o.TaskId<>i.ParentTaskId OR o.AssignmentId<>i.ParentAssignmentId OR o.OriginalActorId<>i.CrewId OR
                        o.VerifiedOriginalAt IS NULL OR o.TimeProvenance='CLAIMED_OFFLINE' OR i.OriginalWindowStartedAt<>o.VerifiedOriginalAt)
                        THROW 53306, 'The point requires its actual verified original parent start and context.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.FieldRepairPointEntries e ON e.Id=i.LatestAssessmentId WHERE e.Kind<>'ASSESSMENT') OR
                       EXISTS (SELECT 1 FROM inserted i JOIN dbo.FieldRepairPointEntries e ON e.Id=i.LatestSubmissionId WHERE e.Kind<>'SUBMISSION')
                        THROW 53307, 'Point references require their actual typed source entries.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.Id=i.Id
                        JOIN dbo.FieldDiscoveries o ON o.Id=i.Id
                        LEFT JOIN dbo.Defects f ON f.Id=i.ConfirmedDefectId
                        WHERE i.State='CONFIRMED' AND (d.Id IS NULL OR d.State<>'CONFIRMED') AND
                            (o.State NOT IN ('KEEP_NEW','LINK_EXISTING') OR o.DefectId IS NULL OR o.DefectId<>i.ConfirmedDefectId OR
                             f.Id IS NULL OR f.ProjectId<>i.ProjectId))
                        THROW 53308, 'Source verification and the confirmed project Defect are required.', 1;
                END
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER [dbo].[TR_FieldRepairPointEntries_Immutable]
                ON [dbo].[FieldRepairPointEntries] INSTEAD OF UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    THROW 53309, 'Point entries are append-only history.', 1;
                END
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER [dbo].[TR_FieldRepairPointEntries_Context]
                ON [dbo].[FieldRepairPointEntries] AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.FieldRepairPoints p ON p.Id=i.PointId WHERE
                        i.ProjectId<>p.ProjectId OR (i.Kind IN ('ASSESSMENT','START','FINISH','SUBMISSION') AND i.ActorId<>p.CrewId))
                        THROW 53310, 'Point history must retain its original actor and project context.', 1;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.FieldRepairPoints) OR EXISTS (SELECT 1 FROM dbo.FieldRepairPointEntries)
                    THROW 53311, 'Downgrade would remove retained point history; export and migrate it through an approved path first.', 1;
                """);
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [dbo].[TR_FieldRepairPointEntries_Context];");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [dbo].[TR_FieldRepairPointEntries_Immutable];");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [dbo].[TR_FieldRepairPoints_Context];");
            migrationBuilder.DropForeignKey(
                name: "FK_FieldRepairPointEntries_FieldRepairPoints_PointId_ProjectId",
                table: "FieldRepairPointEntries");

            migrationBuilder.DropTable(
                name: "FieldRepairPoints");

            migrationBuilder.DropTable(
                name: "FieldRepairPointEntries");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_FieldDiscoveries_Id_ProjectId_ParentTaskId_ParentAssignmentId_CrewId",
                table: "FieldDiscoveries");
        }
    }
}
