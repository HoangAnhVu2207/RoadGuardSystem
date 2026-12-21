using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class NormalRepairLots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NormalRepairLots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubmittedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Snapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    State = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    ReviewedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Decision = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IntentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NormalRepairLots", x => x.Id);
                    table.CheckConstraint("CK_NormalRepairLots_State", "[Revision]>0 AND ISJSON([Snapshot])=1 AND (\n([State]='PENDING_APPROVAL' AND [ReviewedBy] IS NULL AND [GroupId] IS NULL AND [IntentId] IS NULL) OR\n([State]='REVISION_REQUIRED' AND [ReviewedBy] IS NOT NULL AND [GroupId] IS NULL AND [IntentId] IS NULL) OR\n([State]='READY_TO_DISPATCH' AND [ReviewedBy] IS NOT NULL AND [GroupId] IS NOT NULL AND [IntentId] IS NULL) OR\n([State]='DISPATCHED' AND [ReviewedBy] IS NOT NULL AND [GroupId] IS NOT NULL AND [IntentId] IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_NormalRepairLots_MeasurementBatches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "MeasurementBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NormalRepairLots_NormalDispatchGroups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "NormalDispatchGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NormalRepairLots_NormalGroupDispatchIntents_IntentId",
                        column: x => x.IntentId,
                        principalTable: "NormalGroupDispatchIntents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NormalRepairLots_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NormalRepairLotMembers",
                columns: table => new
                {
                    RevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BatchItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Reserved = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NormalRepairLotMembers", x => new { x.RevisionId, x.BatchItemId });
                    table.ForeignKey(
                        name: "FK_NormalRepairLotMembers_Defects_DefectId",
                        column: x => x.DefectId,
                        principalTable: "Defects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NormalRepairLotMembers_MeasurementBatchItems_BatchItemId",
                        column: x => x.BatchItemId,
                        principalTable: "MeasurementBatchItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NormalRepairLotMembers_NormalRepairLots_RevisionId",
                        column: x => x.RevisionId,
                        principalTable: "NormalRepairLots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NormalRepairLotMembers_RepairItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "RepairItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NormalRepairLotMembers_BatchItemId",
                table: "NormalRepairLotMembers",
                column: "BatchItemId");

            migrationBuilder.CreateIndex(
                name: "IX_NormalRepairLotMembers_DefectId",
                table: "NormalRepairLotMembers",
                column: "DefectId",
                unique: true,
                filter: "[Reserved]=1");

            migrationBuilder.CreateIndex(
                name: "IX_NormalRepairLotMembers_ItemId",
                table: "NormalRepairLotMembers",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_NormalRepairLotMembers_RevisionId_ItemId",
                table: "NormalRepairLotMembers",
                columns: new[] { "RevisionId", "ItemId" },
                unique: true,
                filter: "[ItemId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_NormalRepairLots_BatchId",
                table: "NormalRepairLots",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_NormalRepairLots_GroupId",
                table: "NormalRepairLots",
                column: "GroupId",
                unique: true,
                filter: "[GroupId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_NormalRepairLots_IntentId",
                table: "NormalRepairLots",
                column: "IntentId");

            migrationBuilder.CreateIndex(
                name: "IX_NormalRepairLots_LotId_Revision",
                table: "NormalRepairLots",
                columns: new[] { "LotId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NormalRepairLots_ProjectId_BatchId",
                table: "NormalRepairLots",
                columns: new[] { "ProjectId", "BatchId" });
            migrationBuilder.Sql("""
                CREATE TRIGGER dbo.TR_NormalRepairLots_History ON dbo.NormalRepairLots AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id=d.Id
                        WHERE i.Id IS NULL OR i.LotId<>d.LotId OR i.Revision<>d.Revision OR i.ProjectId<>d.ProjectId
                        OR i.BatchId<>d.BatchId OR i.SubmittedBy<>d.SubmittedBy OR i.SubmittedAt<>d.SubmittedAt
                        OR CONVERT(varbinary(max), i.Snapshot)<>CONVERT(varbinary(max), d.Snapshot)
                        OR NOT ((d.State='PENDING_APPROVAL' AND i.State IN ('REVISION_REQUIRED','READY_TO_DISPATCH'))
                            OR (d.State='READY_TO_DISPATCH' AND i.State='DISPATCHED' AND i.GroupId=d.GroupId
                                AND i.ReviewedBy=d.ReviewedBy AND i.ReviewedAt=d.ReviewedAt AND i.Decision=d.Decision)))
                        THROW 53440, 'Lot revision is immutable.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i WHERE NOT EXISTS
                        (SELECT 1 FROM dbo.MeasurementBatches b WHERE b.Id=i.BatchId AND b.ProjectId=i.ProjectId)
                        OR (i.GroupId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.NormalDispatchGroups g WHERE g.Id=i.GroupId AND g.ProjectId=i.ProjectId))
                        OR (i.IntentId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.NormalGroupDispatchIntents x WHERE x.Id=i.IntentId AND x.GroupId=i.GroupId)))
                        THROW 53441, 'Lot context mismatch.', 1;
                END
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER dbo.TR_NormalRepairLotMembers_History ON dbo.NormalRepairLotMembers AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.RevisionId=d.RevisionId AND i.BatchItemId=d.BatchItemId
                        WHERE i.BatchItemId IS NULL OR i.DefectId<>d.DefectId OR d.Reserved=0
                            OR (d.ItemId IS NOT NULL AND (i.ItemId IS NULL OR d.ItemId<>i.ItemId)))
                        THROW 53442, 'Lot member history is immutable.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i WHERE NOT EXISTS (
                        SELECT 1 FROM dbo.NormalRepairLots l JOIN dbo.MeasurementBatchItems b ON b.BatchId=l.BatchId
                        WHERE l.Id=i.RevisionId AND b.Id=i.BatchItemId AND b.DefectId=i.DefectId
                        AND (i.ItemId IS NULL OR EXISTS (SELECT 1 FROM dbo.RepairItems r WHERE r.Id=i.ItemId AND r.ProjectId=l.ProjectId AND r.DefectId=i.DefectId))))
                        THROW 53443, 'Lot member context mismatch.', 1;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM dbo.NormalRepairLots) THROW 53444, 'Preserve lot history.', 1;");
            migrationBuilder.DropTable(
                name: "NormalRepairLotMembers");

            migrationBuilder.DropTable(
                name: "NormalRepairLots");
        }
    }
}
