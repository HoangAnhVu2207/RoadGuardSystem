using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class FieldPolicyPointAuthority : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FieldPolicySetRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PublishedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    RulesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EffectiveFrom = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EffectiveTo = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RevokedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RevokedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RevocationReason = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldPolicySetRevisions", x => x.Id);
                    table.CheckConstraint("CK_FieldPolicySet_Rules", "ISJSON([RulesJson])=1");
                    table.CheckConstraint("CK_FieldPolicySet_Validity", "[EffectiveTo]>[EffectiveFrom] AND [EffectiveTo]>[PublishedAt]");
                    table.ForeignKey(
                        name: "FK_FieldPolicySetRevisions_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicySetRevisions_Users_PublishedBy",
                        column: x => x.PublishedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicySetRevisions_Users_RevokedBy",
                        column: x => x.RevokedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FieldPolicyPointExecutions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CrewId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubjectKind = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    DefectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PolicySetId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AssignmentMode = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    State = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    LatestAssessmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LatestSubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LatestReviewId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    StartOriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FinishOriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ParentStartOriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OriginalStartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    WindowExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldPolicyPointExecutions", x => x.Id);
                    table.UniqueConstraint("AK_FieldPolicyPointExecutions_Id_ProjectId", x => new { x.Id, x.ProjectId });
                    table.CheckConstraint("CK_FieldPolicyPoint_Confirm", "([State]='CONFIRMED' AND [ConfirmedAt] IS NOT NULL AND [LatestReviewId] IS NOT NULL AND [LatestSubmissionId] IS NOT NULL AND [FinishedAt] IS NOT NULL AND [DefectId] IS NOT NULL AND [ConfirmedAt]>=[FinishedAt]) OR ([State]<>'CONFIRMED' AND [ConfirmedAt] IS NULL)");
                    table.CheckConstraint("CK_FieldPolicyPoint_Finish", "([FinishedAt] IS NULL AND [FinishOriginId] IS NULL) OR ([FinishedAt]>=[StartedAt] AND [StartedAt] IS NOT NULL AND [FinishOriginId] IS NOT NULL)");
                    table.CheckConstraint("CK_FieldPolicyPoint_Mode", "([AssignmentMode]='MEASURE_ONLY' AND [PolicySetId] IS NULL) OR ([AssignmentMode]='POLICY_CONDITIONAL_REPAIR' AND [PolicySetId] IS NOT NULL)");
                    table.CheckConstraint("CK_FieldPolicyPoint_State", "[State] IN ('RECORDED','ASSESSED','IN_PROGRESS','FINISHED','PENDING_REVIEW','SUPPLEMENT_REQUIRED','CONFIRMED','INCIDENT_REVIEW','NORMAL_REQUIRED','SOURCE_REJECTED','NORMAL_REFERRED')");
                    table.CheckConstraint("CK_FieldPolicyPoint_Subject", "([SubjectKind]='ASSIGNED_DEFECT' AND [DefectId] IS NOT NULL AND [SourceId] IS NULL) OR ([SubjectKind]='DISCOVERED_SOURCE' AND [SourceId] IS NOT NULL AND [SourceId]=[Id])");
                    table.CheckConstraint("CK_FieldPolicyPoint_Window", "([StartedAt] IS NULL AND [StartOriginId] IS NULL AND [OriginalStartedAt] IS NULL AND [WindowExpiresAt] IS NULL AND [ParentStartOriginId] IS NULL) OR ([StartedAt] IS NOT NULL AND [StartOriginId] IS NOT NULL AND [OriginalStartedAt] IS NOT NULL AND [WindowExpiresAt] IS NOT NULL AND [ParentStartOriginId] IS NOT NULL AND [StartedAt]>=[OriginalStartedAt] AND [StartedAt]<[WindowExpiresAt] AND [WindowExpiresAt]<=DATEADD(hour,24,[OriginalStartedAt]))");
                    table.ForeignKey(
                        name: "FK_FieldPolicyPointExecutions_Defects_DefectId",
                        column: x => x.DefectId,
                        principalTable: "Defects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyPointExecutions_FieldDiscoveries_SourceId",
                        column: x => x.SourceId,
                        principalTable: "FieldDiscoveries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyPointExecutions_FieldInspectionAssignments_AssignmentId",
                        column: x => x.AssignmentId,
                        principalTable: "FieldInspectionAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyPointExecutions_FieldInspectionTasks_ParentTaskId",
                        column: x => x.ParentTaskId,
                        principalTable: "FieldInspectionTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyPointExecutions_FieldPolicySetRevisions_PolicySetId",
                        column: x => x.PolicySetId,
                        principalTable: "FieldPolicySetRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyPointExecutions_FieldTaskStartOrigins_ParentStartOriginId",
                        column: x => x.ParentStartOriginId,
                        principalTable: "FieldTaskStartOrigins",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyPointExecutions_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyPointExecutions_Users_CrewId",
                        column: x => x.CrewId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FieldPolicyTaskIntents",
                columns: table => new
                {
                    TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Mode = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    PolicySetId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldPolicyTaskIntents", x => x.TaskId);
                    table.CheckConstraint("CK_FieldPolicyTaskIntent_Mode", "([Mode]='MEASURE_ONLY' AND [PolicySetId] IS NULL) OR ([Mode]='POLICY_CONDITIONAL_REPAIR' AND [PolicySetId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_FieldPolicyTaskIntents_FieldInspectionTasks_TaskId",
                        column: x => x.TaskId,
                        principalTable: "FieldInspectionTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyTaskIntents_FieldPolicySetRevisions_PolicySetId",
                        column: x => x.PolicySetId,
                        principalTable: "FieldPolicySetRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyTaskIntents_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FieldPolicyPointEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PointId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "varchar(48)", unicode: false, maxLength: 48, nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ContentHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldPolicyPointEntries", x => x.Id);
                    table.CheckConstraint("CK_FieldPolicyPointEntry_Json", "ISJSON([PayloadJson])=1 AND LEN([ContentHash])=64");
                    table.ForeignKey(
                        name: "FK_FieldPolicyPointEntries_FieldPolicyPointExecutions_PointId_ProjectId",
                        columns: x => new { x.PointId, x.ProjectId },
                        principalTable: "FieldPolicyPointExecutions",
                        principalColumns: new[] { "Id", "ProjectId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyPointEntries_Users_ActorId",
                        column: x => x.ActorId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FieldPolicyNormalReferrals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PointId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssessmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubmittedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SubjectVersion = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: false),
                    ContentHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    State = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    DefectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReviewedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReviewReason = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldPolicyNormalReferrals", x => x.Id);
                    table.CheckConstraint("CK_FieldPolicyReferral_Accepted", "[State]<>'ACCEPTED' OR [DefectId] IS NOT NULL");
                    table.CheckConstraint("CK_FieldPolicyReferral_Review", "([State]='PENDING_REVIEW' AND [ReviewedBy] IS NULL AND [ReviewedAt] IS NULL AND [ReviewReason] IS NULL) OR ([State]<>'PENDING_REVIEW' AND [ReviewedBy] IS NOT NULL AND [ReviewedAt]>=[SubmittedAt] AND [ReviewReason] IS NOT NULL)");
                    table.CheckConstraint("CK_FieldPolicyReferral_State", "[State] IN ('PENDING_REVIEW','ACCEPTED','SUPPLEMENT_REQUIRED','REJECTED')");
                    table.ForeignKey(
                        name: "FK_FieldPolicyNormalReferrals_Defects_DefectId",
                        column: x => x.DefectId,
                        principalTable: "Defects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyNormalReferrals_FieldPolicyPointEntries_AssessmentId",
                        column: x => x.AssessmentId,
                        principalTable: "FieldPolicyPointEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyNormalReferrals_FieldPolicyPointExecutions_PointId_ProjectId",
                        columns: x => new { x.PointId, x.ProjectId },
                        principalTable: "FieldPolicyPointExecutions",
                        principalColumns: new[] { "Id", "ProjectId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyNormalReferrals_Users_ReviewedBy",
                        column: x => x.ReviewedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldPolicyNormalReferrals_Users_SubmittedBy",
                        column: x => x.SubmittedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyNormalReferrals_AssessmentId",
                table: "FieldPolicyNormalReferrals",
                column: "AssessmentId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyNormalReferrals_DefectId",
                table: "FieldPolicyNormalReferrals",
                column: "DefectId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyNormalReferrals_PointId_ProjectId",
                table: "FieldPolicyNormalReferrals",
                columns: new[] { "PointId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyNormalReferrals_ProjectId_OriginId",
                table: "FieldPolicyNormalReferrals",
                columns: new[] { "ProjectId", "OriginId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyNormalReferrals_ProjectId_PointId_AssessmentId",
                table: "FieldPolicyNormalReferrals",
                columns: new[] { "ProjectId", "PointId", "AssessmentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyNormalReferrals_ProjectId_State_Id",
                table: "FieldPolicyNormalReferrals",
                columns: new[] { "ProjectId", "State", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyNormalReferrals_ReviewedBy",
                table: "FieldPolicyNormalReferrals",
                column: "ReviewedBy");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyNormalReferrals_SubmittedBy",
                table: "FieldPolicyNormalReferrals",
                column: "SubmittedBy");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointEntries_ActorId",
                table: "FieldPolicyPointEntries",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointEntries_PointId_ProjectId",
                table: "FieldPolicyPointEntries",
                columns: new[] { "PointId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointEntries_PointId_RecordedAt_Id",
                table: "FieldPolicyPointEntries",
                columns: new[] { "PointId", "RecordedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointEntries_ProjectId_OriginId",
                table: "FieldPolicyPointEntries",
                columns: new[] { "ProjectId", "OriginId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointExecutions_AssignmentId",
                table: "FieldPolicyPointExecutions",
                column: "AssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointExecutions_CrewId",
                table: "FieldPolicyPointExecutions",
                column: "CrewId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointExecutions_DefectId",
                table: "FieldPolicyPointExecutions",
                column: "DefectId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointExecutions_ParentStartOriginId",
                table: "FieldPolicyPointExecutions",
                column: "ParentStartOriginId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointExecutions_ParentTaskId",
                table: "FieldPolicyPointExecutions",
                column: "ParentTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointExecutions_PolicySetId",
                table: "FieldPolicyPointExecutions",
                column: "PolicySetId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointExecutions_ProjectId_ParentTaskId_AssignmentId_CrewId_DefectId",
                table: "FieldPolicyPointExecutions",
                columns: new[] { "ProjectId", "ParentTaskId", "AssignmentId", "CrewId", "DefectId" },
                unique: true,
                filter: "[SubjectKind]='ASSIGNED_DEFECT'");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointExecutions_ProjectId_ParentTaskId_Id",
                table: "FieldPolicyPointExecutions",
                columns: new[] { "ProjectId", "ParentTaskId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyPointExecutions_SourceId",
                table: "FieldPolicyPointExecutions",
                column: "SourceId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicySetRevisions_ProjectId_PublishedAt_Id",
                table: "FieldPolicySetRevisions",
                columns: new[] { "ProjectId", "PublishedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicySetRevisions_PublishedBy",
                table: "FieldPolicySetRevisions",
                column: "PublishedBy");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicySetRevisions_RevokedBy",
                table: "FieldPolicySetRevisions",
                column: "RevokedBy");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyTaskIntents_PolicySetId",
                table: "FieldPolicyTaskIntents",
                column: "PolicySetId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldPolicyTaskIntents_ProjectId_PolicySetId",
                table: "FieldPolicyTaskIntents",
                columns: new[] { "ProjectId", "PolicySetId" });

            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldPolicyTaskIntents_Immutable ON dbo.FieldPolicyTaskIntents AFTER INSERT,UPDATE,DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM deleted)
                        THROW 53420,'Published task policy intent is immutable.',1;
                    IF EXISTS(SELECT 1 FROM inserted i LEFT JOIN dbo.FieldInspectionTasks t ON t.Id=i.TaskId
                        LEFT JOIN dbo.FieldPolicySetRevisions p ON p.Id=i.PolicySetId
                        WHERE t.Id IS NULL OR t.ProjectId<>i.ProjectId OR
                        (i.PolicySetId IS NOT NULL AND (p.Id IS NULL OR p.ProjectId<>i.ProjectId)))
                        THROW 53421,'Task policy project context mismatch.',1;
                END;
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldPolicySetRevisions_Immutable ON dbo.FieldPolicySetRevisions AFTER UPDATE,DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id=d.Id WHERE i.Id IS NULL)
                        THROW 53420,'Published policy set cannot be deleted.',1;
                    IF EXISTS(SELECT Id,ProjectId,PublishedBy,Name,RulesJson,PublishedAt,EffectiveFrom,EffectiveTo FROM inserted
                        EXCEPT SELECT Id,ProjectId,PublishedBy,Name,RulesJson,PublishedAt,EffectiveFrom,EffectiveTo FROM deleted)
                        THROW 53420,'Published policy set is immutable.',1;
                    IF EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON i.Id=d.Id
                        WHERE d.RevokedAt IS NOT NULL OR i.RevokedAt IS NULL OR i.RevokedBy IS NULL
                           OR LEN(LTRIM(RTRIM(i.RevocationReason)))=0 OR i.RevocationReason IS NULL OR i.RevokedAt<i.PublishedAt)
                        THROW 53420,'Policy revocation requires a new immutable decision.',1;
                END;
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldPolicyPointEntries_Immutable ON dbo.FieldPolicyPointEntries AFTER UPDATE,DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    THROW 53420,'Policy point entries are immutable.',1;
                END;
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldPolicyPointEntries_Context ON dbo.FieldPolicyPointEntries AFTER INSERT
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.FieldPolicyPointExecutions p ON p.Id=i.PointId
                        WHERE i.ProjectId<>p.ProjectId OR
                          (i.Kind IN ('ASSESSMENT','START','FINISH','SUBMISSION','INCIDENT','NORMAL_REFERRAL') AND i.ActorId<>p.CrewId))
                        THROW 53421,'Policy point entry context mismatch.',1;
                END;
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldPolicyPointExecutions_Context ON dbo.FieldPolicyPointExecutions AFTER INSERT,UPDATE,DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id=d.Id WHERE i.Id IS NULL)
                        THROW 53420,'Policy execution history cannot be deleted.',1;
                    IF EXISTS(SELECT Id,ProjectId,ParentTaskId,AssignmentId,CrewId,SubjectKind,SourceId,AssignmentMode,PolicySetId,CreatedAt FROM inserted WHERE Id IN(SELECT Id FROM deleted)
                        EXCEPT SELECT Id,ProjectId,ParentTaskId,AssignmentId,CrewId,SubjectKind,SourceId,AssignmentMode,PolicySetId,CreatedAt FROM deleted)
                        THROW 53420,'Policy execution identity is immutable.',1;
                    IF EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON d.Id=i.Id
                        WHERE d.State IN('CONFIRMED','NORMAL_REQUIRED','SOURCE_REJECTED') OR
                           (d.SubjectKind='ASSIGNED_DEFECT' AND i.DefectId<>d.DefectId))
                        THROW 53420,'Terminal result or assigned subject is immutable.',1;
                    IF EXISTS(SELECT 1 FROM inserted i WHERE EXISTS(SELECT 1 FROM dbo.FieldRepairPoints p WHERE p.Id=i.Id))
                        THROW 53421,'Legacy and policy point identities must remain distinct.',1;
                    IF EXISTS(SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.Id=i.Id WHERE d.Id IS NULL AND
                        (i.State<>'RECORDED' OR i.LatestAssessmentId IS NOT NULL OR i.LatestSubmissionId IS NOT NULL
                         OR i.LatestReviewId IS NOT NULL OR i.StartOriginId IS NOT NULL OR i.FinishOriginId IS NOT NULL))
                        THROW 53422,'A new policy point must start as a genuine unperformed record.',1;
                    IF EXISTS(SELECT 1 FROM inserted i LEFT JOIN dbo.FieldInspectionTasks t ON t.Id=i.ParentTaskId
                        LEFT JOIN dbo.FieldInspectionAssignments a ON a.Id=i.AssignmentId
                        LEFT JOIN dbo.Defects d ON d.Id=i.DefectId
                        LEFT JOIN dbo.FieldDiscoveries s ON s.Id=i.SourceId
                        LEFT JOIN dbo.FieldPolicySetRevisions ps ON ps.Id=i.PolicySetId
                        WHERE t.Id IS NULL OR t.ProjectId<>i.ProjectId OR a.Id IS NULL OR a.FieldInspectionTaskId<>i.ParentTaskId OR a.AssignedToUserId<>i.CrewId
                          OR (i.DefectId IS NOT NULL AND (d.Id IS NULL OR d.ProjectId<>i.ProjectId))
                          OR (i.SubjectKind='ASSIGNED_DEFECT' AND t.DefectId<>i.DefectId)
                          OR (i.SourceId IS NOT NULL AND (s.Id IS NULL OR s.ProjectId<>i.ProjectId OR s.ParentTaskId<>i.ParentTaskId OR s.ParentAssignmentId<>i.AssignmentId OR s.CrewId<>i.CrewId))
                          OR (i.PolicySetId IS NOT NULL AND (ps.Id IS NULL OR ps.ProjectId<>i.ProjectId)))
                        THROW 53421,'Policy execution subject context mismatch.',1;
                    IF EXISTS(SELECT 1 FROM inserted i WHERE
                        (i.LatestAssessmentId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.FieldPolicyPointEntries e
                          WHERE e.Id=i.LatestAssessmentId AND e.PointId=i.Id AND e.ProjectId=i.ProjectId AND e.Kind='ASSESSMENT' AND e.ActorId=i.CrewId))
                        OR (i.LatestSubmissionId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.FieldPolicyPointEntries e
                          WHERE e.Id=i.LatestSubmissionId AND e.PointId=i.Id AND e.ProjectId=i.ProjectId AND e.Kind='SUBMISSION' AND e.ActorId=i.CrewId))
                        OR (i.LatestReviewId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.FieldPolicyPointEntries e
                          WHERE e.Id=i.LatestReviewId AND e.PointId=i.Id AND e.ProjectId=i.ProjectId AND e.Kind='REVIEWED'
                            AND JSON_VALUE(e.PayloadJson,'$.decision')='ACCEPT'
                            AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.submissionId'))=i.LatestSubmissionId))
                        OR (i.StartOriginId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.FieldPolicyPointEntries e
                          WHERE e.OriginId=i.StartOriginId AND e.PointId=i.Id AND e.ProjectId=i.ProjectId AND e.Kind='START' AND e.ActorId=i.CrewId
                            AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.dependencyId'))=i.LatestAssessmentId))
                        OR (i.FinishOriginId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.FieldPolicyPointEntries e
                          WHERE e.OriginId=i.FinishOriginId AND e.PointId=i.Id AND e.ProjectId=i.ProjectId AND e.Kind='FINISH' AND e.ActorId=i.CrewId
                            AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(e.PayloadJson,'$.dependencyId'))=i.StartOriginId)))
                        THROW 53421,'Policy execution pointers require actual same-point immutable entries.',1;
                    IF EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON d.Id=i.Id WHERE
                        d.StartOriginId IS NOT NULL AND (i.LatestAssessmentId IS NULL OR i.LatestAssessmentId<>d.LatestAssessmentId))
                        THROW 53420,'Started measurement assessment is immutable.',1;
                    IF EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON d.Id=i.Id WHERE d.StartOriginId IS NOT NULL AND
                        (i.StartOriginId IS NULL OR i.StartOriginId<>d.StartOriginId OR i.ParentStartOriginId<>d.ParentStartOriginId
                          OR i.StartedAt<>d.StartedAt OR i.OriginalStartedAt<>d.OriginalStartedAt OR i.WindowExpiresAt<>d.WindowExpiresAt))
                        THROW 53420,'Original START and execution window are immutable.',1;
                    IF EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON d.Id=i.Id WHERE d.FinishOriginId IS NOT NULL AND
                        (i.FinishOriginId IS NULL OR i.FinishOriginId<>d.FinishOriginId OR i.FinishedAt<>d.FinishedAt))
                        THROW 53420,'Performed FINISH is immutable.',1;
                    IF EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON d.Id=i.Id WHERE NOT(
                        (d.State=i.State AND d.State NOT IN('CONFIRMED','NORMAL_REQUIRED','SOURCE_REJECTED')) OR
                        (d.State IN('RECORDED','ASSESSED') AND i.State='ASSESSED') OR
                        (d.State='ASSESSED' AND i.State IN('IN_PROGRESS','NORMAL_REFERRED')) OR
                        (d.State='IN_PROGRESS' AND i.State IN('FINISHED','INCIDENT_REVIEW')) OR
                        (d.State='FINISHED' AND i.State IN('PENDING_REVIEW','INCIDENT_REVIEW')) OR
                        (d.State='PENDING_REVIEW' AND i.State IN('PENDING_REVIEW','SUPPLEMENT_REQUIRED','CONFIRMED','INCIDENT_REVIEW')) OR
                        (d.State='SUPPLEMENT_REQUIRED' AND i.State IN('PENDING_REVIEW','INCIDENT_REVIEW')) OR
                        (d.State='NORMAL_REFERRED' AND i.State='NORMAL_REFERRED') OR
                        (d.State='INCIDENT_REVIEW' AND i.State IN('NORMAL_REQUIRED','SOURCE_REJECTED'))))
                        THROW 53422,'Policy execution transition is invalid.',1;
                END;
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldPolicyNormalReferrals_Context ON dbo.FieldPolicyNormalReferrals AFTER INSERT,UPDATE,DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id=d.Id WHERE i.Id IS NULL)
                        THROW 53420,'Measurement referral history cannot be deleted.',1;
                    IF EXISTS(SELECT Id,ProjectId,PointId,AssessmentId,OriginId,SubmittedBy,SubmittedAt,SubjectVersion,ContentHash FROM inserted WHERE Id IN(SELECT Id FROM deleted)
                        EXCEPT SELECT Id,ProjectId,PointId,AssessmentId,OriginId,SubmittedBy,SubmittedAt,SubjectVersion,ContentHash FROM deleted)
                        THROW 53420,'Measured source facts are immutable.',1;
                    IF EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON d.Id=i.Id
                        WHERE d.State<>'PENDING_REVIEW' OR i.State='PENDING_REVIEW')
                        THROW 53420,'A measurement decision is immutable.',1;
                    IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.FieldPolicyPointExecutions p ON p.Id=i.PointId
                        LEFT JOIN dbo.FieldPolicyPointEntries e ON e.Id=i.AssessmentId LEFT JOIN dbo.Defects d ON d.Id=i.DefectId
                        WHERE p.ProjectId<>i.ProjectId OR p.CrewId<>i.SubmittedBy OR p.StartOriginId IS NOT NULL
                          OR e.Id IS NULL OR e.PointId<>i.PointId OR e.ProjectId<>i.ProjectId OR e.Kind<>'ASSESSMENT' OR e.ContentHash<>i.ContentHash
                          OR (i.DefectId IS NOT NULL AND (d.Id IS NULL OR d.ProjectId<>i.ProjectId)))
                        THROW 53421,'Measured referral context mismatch.',1;
                END;
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldRepairPoints_PolicyIdentity ON dbo.FieldRepairPoints AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.FieldPolicyPointExecutions p ON p.Id=i.Id)
                        THROW 53421,'Legacy and policy point identities must remain distinct.',1;
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS(SELECT 1 FROM dbo.FieldPolicySetRevisions) OR EXISTS(SELECT 1 FROM dbo.FieldPolicyTaskIntents)
                  OR EXISTS(SELECT 1 FROM dbo.FieldPolicyPointExecutions) OR EXISTS(SELECT 1 FROM dbo.FieldPolicyPointEntries)
                  OR EXISTS(SELECT 1 FROM dbo.FieldPolicyNormalReferrals)
                    THROW 53429,'Policy point data exists; preserve it and disable new work instead of destructive downgrade.',1;
                """);
            migrationBuilder.Sql("DROP TRIGGER dbo.TR_FieldRepairPoints_PolicyIdentity;");
            migrationBuilder.DropTable(
                name: "FieldPolicyNormalReferrals");

            migrationBuilder.DropTable(
                name: "FieldPolicyTaskIntents");

            migrationBuilder.DropTable(
                name: "FieldPolicyPointEntries");

            migrationBuilder.DropTable(
                name: "FieldPolicyPointExecutions");

            migrationBuilder.DropTable(
                name: "FieldPolicySetRevisions");
        }
    }
}
