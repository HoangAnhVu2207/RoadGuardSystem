using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class DefectGroupMeasurementBatch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DefectGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DisplayName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DefectGroups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DefectGroups_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DefectGroups_Users_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DefectGroupMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefectVersionAtAdd = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    AddedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AddedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RemovedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RemovalReason = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DefectGroupMembers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DefectGroupMembers_DefectGroups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "DefectGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DefectGroupMembers_Defects_DefectId",
                        column: x => x.DefectId,
                        principalTable: "Defects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DefectGroupMembers_Users_AddedBy",
                        column: x => x.AddedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MeasurementBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentBatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AssignedCrewId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DueAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Instructions = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MeasurementBatches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MeasurementBatches_DefectGroups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "DefectGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MeasurementBatches_MeasurementBatches_ParentBatchId",
                        column: x => x.ParentBatchId,
                        principalTable: "MeasurementBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MeasurementBatches_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MeasurementBatches_Users_AssignedCrewId",
                        column: x => x.AssignedCrewId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MeasurementBatches_Users_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DefectGroupHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", maxLength: 16000, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DefectGroupHistory", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DefectGroupHistory_DefectGroups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "DefectGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DefectGroupHistory_MeasurementBatches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "MeasurementBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DefectGroupHistory_Users_ActorId",
                        column: x => x.ActorId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MeasurementBatchItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FieldTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefectVersionAtDispatch = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MeasurementBatchItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MeasurementBatchItems_Defects_DefectId",
                        column: x => x.DefectId,
                        principalTable: "Defects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MeasurementBatchItems_FieldInspectionTasks_FieldTaskId",
                        column: x => x.FieldTaskId,
                        principalTable: "FieldInspectionTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MeasurementBatchItems_MeasurementBatches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "MeasurementBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DefectGroupHistory_ActorId",
                table: "DefectGroupHistory",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_DefectGroupHistory_BatchId_Id",
                table: "DefectGroupHistory",
                columns: new[] { "BatchId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_DefectGroupHistory_GroupId_Id",
                table: "DefectGroupHistory",
                columns: new[] { "GroupId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_DefectGroupMembers_AddedBy",
                table: "DefectGroupMembers",
                column: "AddedBy");

            migrationBuilder.CreateIndex(
                name: "IX_DefectGroupMembers_DefectId",
                table: "DefectGroupMembers",
                column: "DefectId");

            migrationBuilder.CreateIndex(
                name: "IX_DefectGroupMembers_GroupId_DefectId",
                table: "DefectGroupMembers",
                columns: new[] { "GroupId", "DefectId" },
                unique: true,
                filter: "[RemovedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DefectGroups_CreatedBy",
                table: "DefectGroups",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_DefectGroups_ProjectId_Id",
                table: "DefectGroups",
                columns: new[] { "ProjectId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_MeasurementBatches_AssignedCrewId",
                table: "MeasurementBatches",
                column: "AssignedCrewId");

            migrationBuilder.CreateIndex(
                name: "IX_MeasurementBatches_CreatedBy",
                table: "MeasurementBatches",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_MeasurementBatches_GroupId_Id",
                table: "MeasurementBatches",
                columns: new[] { "GroupId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_MeasurementBatches_ParentBatchId",
                table: "MeasurementBatches",
                column: "ParentBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_MeasurementBatches_ProjectId_Id",
                table: "MeasurementBatches",
                columns: new[] { "ProjectId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_MeasurementBatchItems_BatchId_DefectId",
                table: "MeasurementBatchItems",
                columns: new[] { "BatchId", "DefectId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MeasurementBatchItems_DefectId",
                table: "MeasurementBatchItems",
                column: "DefectId");

            migrationBuilder.CreateIndex(
                name: "IX_MeasurementBatchItems_FieldTaskId",
                table: "MeasurementBatchItems",
                column: "FieldTaskId",
                unique: true);
            migrationBuilder.Sql("CREATE TRIGGER [TR_MeasurementBatches_Immutable] ON [MeasurementBatches] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW 53290, 'Group batch history is immutable.', 1; END");
            migrationBuilder.Sql("CREATE TRIGGER [TR_MeasurementBatchItems_Immutable] ON [MeasurementBatchItems] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW 53290, 'Group batch history is immutable.', 1; END");
            migrationBuilder.Sql("CREATE TRIGGER [TR_DefectGroupHistory_Immutable] ON [DefectGroupHistory] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW 53290, 'Group batch history is immutable.', 1; END");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM [DefectGroups]) THROW 53291, 'Cannot downgrade retained group/batch data.', 1;");
            migrationBuilder.DropTable(
                name: "DefectGroupHistory");

            migrationBuilder.DropTable(
                name: "DefectGroupMembers");

            migrationBuilder.DropTable(
                name: "MeasurementBatchItems");

            migrationBuilder.DropTable(
                name: "MeasurementBatches");

            migrationBuilder.DropTable(
                name: "DefectGroups");
        }
    }
}
