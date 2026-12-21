using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class FieldPointGrantCapabilities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {














            migrationBuilder.CreateTable(
                name: "FieldPointGrantCapabilities",
                columns: table => new
                {
                    GrantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CrewId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IssuedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IssuedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldPointGrantCapabilities", x => x.GrantId);
                    table.ForeignKey(
                        name: "FK_FieldPointGrantCapabilities_FieldDiscoveryGrants_GrantId",
                        column: x => x.GrantId,
                        principalTable: "FieldDiscoveryGrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FieldPointGrantCapabilities_ProjectId_TaskId_AssignmentId",
                table: "FieldPointGrantCapabilities",
                columns: new[] { "ProjectId", "TaskId", "AssignmentId" });
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldPointGrantCapabilities_Immutable ON dbo.FieldPointGrantCapabilities INSTEAD OF UPDATE, DELETE AS
                BEGIN SET NOCOUNT ON; THROW 53315, 'Issued point capability context cannot be rewritten.', 1; END
                """);














        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.FieldPointGrantCapabilities)
                  THROW 53316, 'Issued point capabilities prevent destructive downgrade.', 1;
                DROP TRIGGER IF EXISTS dbo.TR_FieldPointGrantCapabilities_Immutable;
                """);














            migrationBuilder.DropTable(
                name: "FieldPointGrantCapabilities");














        }
    }
}
