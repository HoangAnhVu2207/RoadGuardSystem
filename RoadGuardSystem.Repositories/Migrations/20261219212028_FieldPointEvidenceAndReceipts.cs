using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class FieldPointEvidenceAndReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_FieldRepairPointEntries_Payload",
                table: "FieldRepairPointEntries");

            migrationBuilder.CreateTable(
                name: "FieldRepairPointEvidence",
                columns: table => new
                {
                    EntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PointId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CaptureOriginId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Purpose = table.Column<byte>(type: "tinyint", nullable: false),
                    ChecksumSha256 = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    FileVersion = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: false),
                    ActualUploaderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MediaType = table.Column<string>(type: "varchar(120)", unicode: false, maxLength: 120, nullable: false),
                    ClaimedCapturedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CaptureFactsJson = table.Column<string>(type: "nvarchar(max)", maxLength: 8192, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldRepairPointEvidence", x => new { x.EntryId, x.FileId });
                    table.CheckConstraint("CK_FieldRepairPointEvidence_Facts", "ISJSON([CaptureFactsJson])=1");
                    table.CheckConstraint("CK_FieldRepairPointEvidence_Purpose", "[Purpose] IN (1,2,3)");
                    table.ForeignKey(
                        name: "FK_FieldRepairPointEvidence_FieldRepairPointEntries_EntryId_PointId_ProjectId",
                        columns: x => new { x.EntryId, x.PointId, x.ProjectId },
                        principalTable: "FieldRepairPointEntries",
                        principalColumns: new[] { "Id", "PointId", "ProjectId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FieldRepairPointEvidence_Files_FileId",
                        column: x => x.FileId,
                        principalTable: "Files",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FieldRepairPointReceipts",
                columns: table => new
                {
                    EntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OutcomeJson = table.Column<string>(type: "nvarchar(max)", maxLength: 262144, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldRepairPointReceipts", x => x.EntryId);
                    table.CheckConstraint("CK_FieldRepairPointReceipts_Outcome", "ISJSON([OutcomeJson])=1");
                    table.ForeignKey(
                        name: "FK_FieldRepairPointReceipts_FieldRepairPointEntries_EntryId",
                        column: x => x.EntryId,
                        principalTable: "FieldRepairPointEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_FieldRepairPointEntries_Payload",
                table: "FieldRepairPointEntries",
                sql: "ISJSON([PayloadJson])=1 AND [Kind] IN ('ASSESSMENT','START','FINISH','SUBMISSION','REVIEWED','SUPPLEMENT_REQUIRED','CONFIRMED')");

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPointEvidence_EntryId_CaptureOriginId",
                table: "FieldRepairPointEvidence",
                columns: new[] { "EntryId", "CaptureOriginId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPointEvidence_EntryId_PointId_ProjectId",
                table: "FieldRepairPointEvidence",
                columns: new[] { "EntryId", "PointId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPointEvidence_FileId",
                table: "FieldRepairPointEvidence",
                column: "FileId");

            migrationBuilder.CreateIndex(
                name: "IX_FieldRepairPointEvidence_PointId_FileId",
                table: "FieldRepairPointEvidence",
                columns: new[] { "PointId", "FileId" });
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldRepairPointEvidence_Immutable ON dbo.FieldRepairPointEvidence INSTEAD OF UPDATE, DELETE AS
                BEGIN SET NOCOUNT ON; THROW 53312, 'Point evidence is retained immutable history.', 1; END
                """);
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldRepairPointReceipts_Immutable ON dbo.FieldRepairPointReceipts INSTEAD OF UPDATE, DELETE AS
                BEGIN SET NOCOUNT ON; THROW 53313, 'Point operation receipts are immutable.', 1; END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.FieldRepairPointEvidence) OR EXISTS (SELECT 1 FROM dbo.FieldRepairPointReceipts)
                  OR EXISTS (SELECT 1 FROM dbo.FieldRepairPointEntries WHERE Kind='REVIEWED')
                  THROW 53314, 'Point evidence, decisions or receipts prevent destructive downgrade.', 1;
                DROP TRIGGER IF EXISTS dbo.TR_FieldRepairPointEvidence_Immutable;
                DROP TRIGGER IF EXISTS dbo.TR_FieldRepairPointReceipts_Immutable;
                """);
            migrationBuilder.DropTable(
                name: "FieldRepairPointEvidence");

            migrationBuilder.DropTable(
                name: "FieldRepairPointReceipts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FieldRepairPointEntries_Payload",
                table: "FieldRepairPointEntries");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FieldRepairPointEntries_Payload",
                table: "FieldRepairPointEntries",
                sql: "ISJSON([PayloadJson])=1 AND [Kind] IN ('ASSESSMENT','START','FINISH','SUBMISSION','SUPPLEMENT_REQUIRED','CONFIRMED')");
        }
    }
}
