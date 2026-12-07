using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class RepairLateClaims : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RepairLateClaims",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PackageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BindingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CrewId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartOriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceBindingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceBatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceAdmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    State = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    LatestEntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LatestSubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RepairLateClaims", x => x.Id);
                    table.CheckConstraint("CK_RepairLateClaims_State", "[State] IN ('DRAFT','PENDING_PM','SUPPLEMENT_REQUIRED','ACCEPTED_RESULT_ONLY','REJECTED') AND [Revision]>=0");
                    table.ForeignKey(
                        name: "FK_RepairLateClaims_FieldInspectionAssignments_AssignmentId",
                        column: x => x.AssignmentId,
                        principalTable: "FieldInspectionAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaims_FieldInspectionTasks_TaskId",
                        column: x => x.TaskId,
                        principalTable: "FieldInspectionTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaims_OfflineOperationAdmissions_SourceAdmissionId",
                        column: x => x.SourceAdmissionId,
                        principalTable: "OfflineOperationAdmissions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaims_OfflineOperationBindings_SourceBindingId",
                        column: x => x.SourceBindingId,
                        principalTable: "OfflineOperationBindings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaims_OfflineSyncBatches_SourceBatchId",
                        column: x => x.SourceBatchId,
                        principalTable: "OfflineSyncBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaims_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaims_RepairFieldTaskBindings_BindingId",
                        column: x => x.BindingId,
                        principalTable: "RepairFieldTaskBindings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaims_RepairItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "RepairItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaims_RepairPackages_PackageId",
                        column: x => x.PackageId,
                        principalTable: "RepairPackages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaims_Users_CrewId",
                        column: x => x.CrewId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RepairLateClaimEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClaimId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PreviousEntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Kind = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SourceFactsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ContentHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FinishBindingId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FinishBatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FinishAdmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RepairLateClaimEntries", x => x.Id);
                    table.CheckConstraint("CK_RepairLateClaimEntries_Json", "ISJSON([PayloadJson])=1 AND ISJSON([SourceFactsJson])=1");
                    table.CheckConstraint("CK_RepairLateClaimEntries_Kind", "[Kind] IN ('CREATED','SUBMITTED','REQUEST_SUPPLEMENT','REJECT','ACCEPT_RESULT')");
                    table.ForeignKey(
                        name: "FK_RepairLateClaimEntries_OfflineOperationAdmissions_FinishAdmissionId",
                        column: x => x.FinishAdmissionId,
                        principalTable: "OfflineOperationAdmissions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaimEntries_OfflineOperationBindings_FinishBindingId",
                        column: x => x.FinishBindingId,
                        principalTable: "OfflineOperationBindings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaimEntries_OfflineSyncBatches_FinishBatchId",
                        column: x => x.FinishBatchId,
                        principalTable: "OfflineSyncBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaimEntries_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaimEntries_RepairLateClaimEntries_PreviousEntryId",
                        column: x => x.PreviousEntryId,
                        principalTable: "RepairLateClaimEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaimEntries_RepairLateClaims_ClaimId",
                        column: x => x.ClaimId,
                        principalTable: "RepairLateClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairLateClaimEntries_Users_ActorId",
                        column: x => x.ActorId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaimEntries_ActorId",
                table: "RepairLateClaimEntries",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaimEntries_ClaimId_PreviousEntryId",
                table: "RepairLateClaimEntries",
                columns: new[] { "ClaimId", "PreviousEntryId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaimEntries_FinishAdmissionId",
                table: "RepairLateClaimEntries",
                column: "FinishAdmissionId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaimEntries_FinishBatchId",
                table: "RepairLateClaimEntries",
                column: "FinishBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaimEntries_FinishBindingId",
                table: "RepairLateClaimEntries",
                column: "FinishBindingId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaimEntries_PreviousEntryId",
                table: "RepairLateClaimEntries",
                column: "PreviousEntryId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaimEntries_ProjectId",
                table: "RepairLateClaimEntries",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaims_AssignmentId",
                table: "RepairLateClaims",
                column: "AssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaims_BindingId_StartOriginId",
                table: "RepairLateClaims",
                columns: new[] { "BindingId", "StartOriginId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaims_CrewId",
                table: "RepairLateClaims",
                column: "CrewId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaims_ItemId",
                table: "RepairLateClaims",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaims_PackageId",
                table: "RepairLateClaims",
                column: "PackageId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaims_ProjectId_TaskId_State_Id",
                table: "RepairLateClaims",
                columns: new[] { "ProjectId", "TaskId", "State", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaims_SourceAdmissionId",
                table: "RepairLateClaims",
                column: "SourceAdmissionId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaims_SourceBatchId",
                table: "RepairLateClaims",
                column: "SourceBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaims_SourceBindingId",
                table: "RepairLateClaims",
                column: "SourceBindingId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairLateClaims_TaskId",
                table: "RepairLateClaims",
                column: "TaskId");
            migrationBuilder.Sql("""
                CREATE TRIGGER dbo.TR_RepairLateClaims_Scope ON dbo.RepairLateClaims AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                 SET NOCOUNT ON;
                 IF EXISTS(SELECT 1 FROM deleted d WHERE NOT EXISTS(SELECT 1 FROM inserted i WHERE i.Id=d.Id))
                  THROW 51180, 'Late claim heads cannot be deleted.', 1;
                 IF EXISTS(SELECT 1 FROM inserted i
                  LEFT JOIN dbo.RepairFieldTaskBindings b ON b.Id=i.BindingId
                  LEFT JOIN dbo.RepairItems r ON r.Id=i.ItemId
                  LEFT JOIN dbo.OfflineOperationBindings o ON o.Id=i.SourceBindingId
                  LEFT JOIN dbo.OfflineOperationAdmissions a ON a.Id=i.SourceAdmissionId
                  LEFT JOIN dbo.OfflineSyncBatches batch ON batch.Id=i.SourceBatchId
                  WHERE b.Id IS NULL OR b.ProjectId<>i.ProjectId OR b.ItemId<>i.ItemId OR b.TaskId<>i.TaskId OR
                   b.AssignmentId<>i.AssignmentId OR b.CrewId<>i.CrewId OR r.PackageId<>i.PackageId OR
                   r.ProjectId<>i.ProjectId OR o.ProjectId<>i.ProjectId OR o.OriginId<>i.StartOriginId OR
                   o.TaskId<>i.TaskId OR o.AssignmentId<>i.AssignmentId OR o.OriginalActorId<>i.CrewId OR
                   o.RepairResourceId<>i.ItemId OR o.Kind<>'REPAIR_EXECUTION_START' OR
                   a.BindingId<>o.Id OR a.BatchId<>batch.Id OR a.ProjectId<>i.ProjectId OR batch.ProjectId<>i.ProjectId OR
                   NOT EXISTS(SELECT 1 FROM dbo.OfflineOperationResults x WHERE x.AdmissionId=a.Id AND x.BatchId=batch.Id AND
                    x.OriginId=i.StartOriginId AND x.ProjectId=i.ProjectId AND x.DurableAck=0 AND
                    x.State='CONFLICT' AND x.Code='fast_track_offline_authority_not_activated'))
                  THROW 51181, 'Late claim source or scope mismatch.', 1;
                 IF EXISTS(SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.Id=i.Id WHERE d.Id IS NULL AND
                   (i.Revision<>0 OR i.State<>'DRAFT' OR i.LatestEntryId IS NOT NULL OR i.LatestSubmissionId IS NOT NULL))
                  THROW 51182, 'A late claim must begin as an empty draft.', 1;
                 IF EXISTS(SELECT i.Id,i.ProjectId,i.PackageId,i.ItemId,i.BindingId,i.TaskId,i.AssignmentId,i.CrewId,
                   i.StartOriginId,i.SourceBindingId,i.SourceBatchId,i.SourceAdmissionId,i.CreatedAt FROM inserted i JOIN deleted d ON d.Id=i.Id
                  EXCEPT SELECT d.Id,d.ProjectId,d.PackageId,d.ItemId,d.BindingId,d.TaskId,d.AssignmentId,d.CrewId,
                   d.StartOriginId,d.SourceBindingId,d.SourceBatchId,d.SourceAdmissionId,d.CreatedAt FROM deleted d)
                  THROW 51182, 'Late claim identity is immutable.', 1;
                 IF EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON d.Id=i.Id LEFT JOIN dbo.RepairLateClaimEntries e ON e.Id=i.LatestEntryId
                  WHERE e.Id IS NULL OR e.ClaimId<>i.Id OR i.Revision<>d.Revision+1 OR
                   NOT(e.PreviousEntryId=d.LatestEntryId OR e.PreviousEntryId IS NULL AND d.LatestEntryId IS NULL) OR
                   NOT(e.Kind='CREATED' AND d.State='DRAFT' AND d.Revision=0 AND i.State='DRAFT' OR
                       e.Kind='SUBMITTED' AND d.State IN ('DRAFT','SUPPLEMENT_REQUIRED') AND i.State='PENDING_PM' OR
                       e.Kind='REQUEST_SUPPLEMENT' AND d.State='PENDING_PM' AND i.State='SUPPLEMENT_REQUIRED' OR
                       e.Kind='REJECT' AND d.State='PENDING_PM' AND i.State='REJECTED' OR
                       e.Kind='ACCEPT_RESULT' AND d.State='PENDING_PM' AND i.State='ACCEPTED_RESULT_ONLY') OR
                   e.Kind='SUBMITTED' AND (i.LatestSubmissionId IS NULL OR i.LatestSubmissionId<>e.Id) OR
                   e.Kind<>'SUBMITTED' AND NOT(i.LatestSubmissionId=d.LatestSubmissionId OR i.LatestSubmissionId IS NULL AND d.LatestSubmissionId IS NULL))
                  THROW 51183, 'Late claim head must follow its immutable entry.', 1;
                END
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER dbo.TR_RepairLateClaimEntries_Immutable ON dbo.RepairLateClaimEntries AFTER UPDATE, DELETE AS
                BEGIN
                 SET NOCOUNT ON;
                 IF EXISTS(SELECT 1 FROM deleted) THROW 51184, 'Late claim history is append only.', 1;
                END
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER dbo.TR_RepairLateClaimEntries_Scope ON dbo.RepairLateClaimEntries AFTER INSERT AS
                BEGIN
                 SET NOCOUNT ON;
                 IF EXISTS(SELECT ClaimId FROM inserted GROUP BY ClaimId HAVING COUNT(*)>1)
                  THROW 51185, 'Append one entry per claim.', 1;
                 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.RepairLateClaims c WITH(UPDLOCK,HOLDLOCK) ON c.Id=i.ClaimId
                  LEFT JOIN dbo.RepairLateClaimEntries prior ON prior.Id=i.PreviousEntryId
                  WHERE i.ProjectId<>c.ProjectId OR
                   NOT(i.PreviousEntryId=c.LatestEntryId OR i.PreviousEntryId IS NULL AND c.LatestEntryId IS NULL) OR
                   i.PreviousEntryId IS NOT NULL AND (prior.Id IS NULL OR prior.ClaimId<>c.Id OR prior.RecordedAt>i.RecordedAt) OR
                   NOT(i.Kind='CREATED' AND c.State='DRAFT' AND c.Revision=0 AND i.ActorId=c.CrewId OR
                       i.Kind='SUBMITTED' AND c.State IN ('DRAFT','SUPPLEMENT_REQUIRED') AND c.Revision>0 AND i.ActorId=c.CrewId OR
                       i.Kind IN ('REQUEST_SUPPLEMENT','REJECT','ACCEPT_RESULT') AND c.State='PENDING_PM' AND c.LatestSubmissionId IS NOT NULL) OR
                   LEN(LTRIM(RTRIM(i.Reason)))=0 OR LEN(i.ContentHash)<>64 OR
                   (i.FinishBindingId IS NULL AND (i.FinishBatchId IS NOT NULL OR i.FinishAdmissionId IS NOT NULL)) OR
                   (i.FinishBindingId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.OfflineOperationBindings o
                     JOIN dbo.OfflineOperationAdmissions a ON a.BindingId=o.Id
                     WHERE o.Id=i.FinishBindingId AND a.Id=i.FinishAdmissionId AND a.BatchId=i.FinishBatchId AND
                      o.ProjectId=c.ProjectId AND a.ProjectId=c.ProjectId AND o.TaskId=c.TaskId AND o.AssignmentId=c.AssignmentId AND
                      o.OriginalActorId=c.CrewId AND o.RepairResourceId=c.ItemId AND o.Kind='REPAIR_EXECUTION_FINISH')))
                  THROW 51185, 'Late claim entry scope, lineage or transition mismatch.', 1;
                 UPDATE c SET LatestEntryId=i.Id, LatestSubmissionId=CASE WHEN i.Kind='SUBMITTED' THEN i.Id ELSE c.LatestSubmissionId END,
                  Revision=c.Revision+1, State=CASE i.Kind WHEN 'SUBMITTED' THEN 'PENDING_PM' WHEN 'REQUEST_SUPPLEMENT' THEN 'SUPPLEMENT_REQUIRED'
                   WHEN 'REJECT' THEN 'REJECTED' WHEN 'ACCEPT_RESULT' THEN 'ACCEPTED_RESULT_ONLY' ELSE 'DRAFT' END
                 FROM dbo.RepairLateClaims c JOIN inserted i ON i.ClaimId=c.Id;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS(SELECT 1 FROM dbo.RepairLateClaims) OR EXISTS(SELECT 1 FROM dbo.RepairLateClaimEntries) THROW 51186, 'Late claims must be retained; downgrade is blocked.', 1;");
            migrationBuilder.DropTable(
                name: "RepairLateClaimEntries");

            migrationBuilder.DropTable(
                name: "RepairLateClaims");
        }
    }
}
