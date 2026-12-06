using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class CrewFieldDiscovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_FieldInspectionTasks_Source",
                table: "FieldInspectionTasks");

            migrationBuilder.AddColumn<Guid>(
                name: "FieldDiscoveryId",
                table: "FieldInspectionTasks",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FieldDiscoveryGrants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentAssignmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CrewId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GrantedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyRevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefectTypeCode = table.Column<string>(type: "varchar(80)", unicode: false, maxLength: 80, nullable: false),
                    ScopeJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SegmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RepairPlan = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    StartsAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndsAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RevokedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RevokedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RevocationReason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldDiscoveryGrants", x => x.Id);
                    table.CheckConstraint("CK_FieldDiscoveryGrants_Scope", "ISJSON([ScopeJson]) = 1");
                    table.CheckConstraint("CK_FieldDiscoveryGrants_Time", "[EndsAt] > [StartsAt]");
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryGrants_FieldInspectionAssignments_ParentAssignmentId",
                        column: x => x.ParentAssignmentId,
                        principalTable: "FieldInspectionAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryGrants_FieldInspectionTasks_ParentTaskId",
                        column: x => x.ParentTaskId,
                        principalTable: "FieldInspectionTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryGrants_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryGrants_RepairPolicyRevisions_PolicyRevisionId",
                        column: x => x.PolicyRevisionId,
                        principalTable: "RepairPolicyRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryGrants_RoadSegments_SegmentId",
                        column: x => x.SegmentId,
                        principalTable: "RoadSegments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryGrants_Users_CrewId",
                        column: x => x.CrewId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryGrants_Users_GrantedBy",
                        column: x => x.GrantedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FieldDiscoveries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentAssignmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CrewId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClientObservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    State = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    LatestSubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DefectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    GrantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RepairItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldDiscoveries", x => x.Id);
                    table.CheckConstraint("CK_FieldDiscoveries_State", "[State] IN ('DRAFT','PENDING_PM','SUPPLEMENT_REQUIRED','FAST_TRACK_READY','KEEP_NEW','LINK_EXISTING','REJECT')");
                    table.ForeignKey(
                        name: "FK_FieldDiscoveries_Defects_DefectId",
                        column: x => x.DefectId,
                        principalTable: "Defects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveries_FieldDiscoveryGrants_GrantId",
                        column: x => x.GrantId,
                        principalTable: "FieldDiscoveryGrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveries_FieldInspectionAssignments_ParentAssignmentId",
                        column: x => x.ParentAssignmentId,
                        principalTable: "FieldInspectionAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveries_FieldInspectionTasks_ParentTaskId",
                        column: x => x.ParentTaskId,
                        principalTable: "FieldInspectionTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveries_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveries_RepairItems_RepairItemId",
                        column: x => x.RepairItemId,
                        principalTable: "RepairItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveries_Users_CrewId",
                        column: x => x.CrewId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FieldDiscoveryEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ObservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ContentHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ReasonsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    OutcomeJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldDiscoveryEntries", x => x.Id);
                    table.CheckConstraint("CK_FieldDiscoveryEntries_Json", "ISJSON([PayloadJson]) = 1 AND ISJSON([ReasonsJson]) = 1 AND ([OutcomeJson] IS NULL OR ISJSON([OutcomeJson]) = 1)");
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryEntries_FieldDiscoveries_ObservationId",
                        column: x => x.ObservationId,
                        principalTable: "FieldDiscoveries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryEntries_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryEntries_Users_ActorId",
                        column: x => x.ActorId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FieldDiscoveryEvidence",
                columns: table => new
                {
                    EntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Checksum = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Version = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldDiscoveryEvidence", x => new { x.EntryId, x.FileId });
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryEvidence_FieldDiscoveryEntries_EntryId",
                        column: x => x.EntryId,
                        principalTable: "FieldDiscoveryEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldDiscoveryEvidence_Files_FileId",
                        column: x => x.FileId,
                        principalTable: "Files",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FieldInspectionTasks_FieldDiscoveryId",
                table: "FieldInspectionTasks",
                column: "FieldDiscoveryId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FieldInspectionTasks_Source",
                table: "FieldInspectionTasks",
                sql: "([FieldDiscoveryId] IS NULL AND (([LifecycleVersion]=1 AND [SourceKind]='SURVEY' AND [SurveyId] IS NOT NULL) OR ([LifecycleVersion]=2 AND [Purpose] IN(3,4,5) AND (([SourceKind]='SURVEY' AND [SurveyId] IS NOT NULL) OR ([SourceKind]='REPORTER' AND [SurveyId] IS NULL))))) OR ([LifecycleVersion]=2 AND [Purpose] IN(3,4,5) AND [SourceKind]='FIELD_OBSERVATION' AND [SurveyId] IS NULL AND [FieldDiscoveryId] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveries_CrewId",
                table: "FieldDiscoveries",
                column: "CrewId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveries_DefectId",
                table: "FieldDiscoveries",
                column: "DefectId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveries_GrantId",
                table: "FieldDiscoveries",
                column: "GrantId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveries_ParentAssignmentId",
                table: "FieldDiscoveries",
                column: "ParentAssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveries_ParentTaskId",
                table: "FieldDiscoveries",
                column: "ParentTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveries_ProjectId_CrewId_ClientObservationId",
                table: "FieldDiscoveries",
                columns: new[] { "ProjectId", "CrewId", "ClientObservationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveries_ProjectId_State_Id",
                table: "FieldDiscoveries",
                columns: new[] { "ProjectId", "State", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveries_RepairItemId",
                table: "FieldDiscoveries",
                column: "RepairItemId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveryEntries_ActorId",
                table: "FieldDiscoveryEntries",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveryEntries_ObservationId_RecordedAt",
                table: "FieldDiscoveryEntries",
                columns: new[] { "ObservationId", "RecordedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveryEntries_ProjectId_OriginId",
                table: "FieldDiscoveryEntries",
                columns: new[] { "ProjectId", "OriginId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveryEvidence_FileId",
                table: "FieldDiscoveryEvidence",
                column: "FileId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveryGrants_CrewId",
                table: "FieldDiscoveryGrants",
                column: "CrewId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveryGrants_GrantedBy",
                table: "FieldDiscoveryGrants",
                column: "GrantedBy");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveryGrants_ParentAssignmentId",
                table: "FieldDiscoveryGrants",
                column: "ParentAssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveryGrants_ParentTaskId",
                table: "FieldDiscoveryGrants",
                column: "ParentTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveryGrants_PolicyRevisionId",
                table: "FieldDiscoveryGrants",
                column: "PolicyRevisionId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveryGrants_ProjectId_ParentTaskId_ParentAssignmentId",
                table: "FieldDiscoveryGrants",
                columns: new[] { "ProjectId", "ParentTaskId", "ParentAssignmentId" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldDiscoveryGrants_SegmentId",
                table: "FieldDiscoveryGrants",
                column: "SegmentId");

            migrationBuilder.AddForeignKey(
                name: "FK_FieldInspectionTasks_FieldDiscoveries_FieldDiscoveryId",
                table: "FieldInspectionTasks",
                column: "FieldDiscoveryId",
                principalTable: "FieldDiscoveries",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(FieldDiscoveryTaskTrigger(includeFieldDiscovery: true));
            migrationBuilder.Sql(FieldDiscoveryFieldStartTrigger);
            migrationBuilder.Sql(FieldDiscoveryRepairStartTrigger);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Rolling back a populated workflow would erase its field records and audit history.
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [dbo].[FieldDiscoveries])
                    OR EXISTS (SELECT 1 FROM [dbo].[FieldDiscoveryGrants])
                    THROW 51137, 'Cannot remove the field discovery schema after it has recorded workflow data.', 1;
                """);
            migrationBuilder.Sql(DropFieldDiscoveryStartTriggers);
            migrationBuilder.Sql(FieldDiscoveryTaskTrigger(includeFieldDiscovery: false));


            migrationBuilder.DropForeignKey(
                name: "FK_FieldInspectionTasks_FieldDiscoveries_FieldDiscoveryId",
                table: "FieldInspectionTasks");

            migrationBuilder.DropTable(
                name: "FieldDiscoveryEvidence");

            migrationBuilder.DropTable(
                name: "FieldDiscoveryEntries");

            migrationBuilder.DropTable(
                name: "FieldDiscoveries");

            migrationBuilder.DropTable(
                name: "FieldDiscoveryGrants");

            migrationBuilder.DropIndex(
                name: "IX_FieldInspectionTasks_FieldDiscoveryId",
                table: "FieldInspectionTasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FieldInspectionTasks_Source",
                table: "FieldInspectionTasks");

            migrationBuilder.DropColumn(
                name: "FieldDiscoveryId",
                table: "FieldInspectionTasks");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FieldInspectionTasks_Source",
                table: "FieldInspectionTasks",
                sql: "([LifecycleVersion]=1 AND [SourceKind]='SURVEY' AND [SurveyId] IS NOT NULL) OR ([LifecycleVersion]=2 AND [Purpose] IN(3,4,5) AND (([SourceKind]='SURVEY' AND [SurveyId] IS NOT NULL) OR ([SourceKind]='REPORTER' AND [SurveyId] IS NULL)))");
        }
    }
}
