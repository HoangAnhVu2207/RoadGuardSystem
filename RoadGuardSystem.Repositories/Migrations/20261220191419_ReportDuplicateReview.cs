using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class ReportDuplicateReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReportDuplicateScanWork",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    CompletedGeneration = table.Column<long>(type: "bigint", nullable: false),
                    AvailableAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Attempt = table.Column<int>(type: "int", nullable: false),
                    LeaseToken = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastCode = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportDuplicateScanWork", x => new { x.ProjectId, x.ReportId });
                });

            migrationBuilder.CreateTable(
                name: "ReportDuplicateSuggestions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportAId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportBId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceReportId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CandidateReportId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceCaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CandidateCaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceEvidenceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CandidateEvidenceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceReportVersion = table.Column<byte[]>(type: "binary(8)", nullable: false),
                    CandidateReportVersion = table.Column<byte[]>(type: "binary(8)", nullable: false),
                    DistanceMeters = table.Column<double>(type: "float", nullable: false),
                    TimeDeltaMilliseconds = table.Column<long>(type: "bigint", nullable: false),
                    RadiusMeters = table.Column<int>(type: "int", nullable: false),
                    CandidateAccuracyMissing = table.Column<bool>(type: "bit", nullable: false),
                    AlgorithmVersion = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportDuplicateSuggestions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportDuplicateScanWork_AvailableAt_ProjectId_ReportId",
                table: "ReportDuplicateScanWork",
                columns: new[] { "AvailableAt", "ProjectId", "ReportId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportDuplicateSuggestions_ProjectId_CreatedAt_Id",
                table: "ReportDuplicateSuggestions",
                columns: new[] { "ProjectId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportDuplicateSuggestions_ProjectId_ReportAId_ReportBId",
                table: "ReportDuplicateSuggestions",
                columns: new[] { "ProjectId", "ReportAId", "ReportBId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReportDuplicateSuggestions_ProjectId_ReportBId",
                table: "ReportDuplicateSuggestions",
                columns: new[] { "ProjectId", "ReportBId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.ReportDuplicateScanWork)
                   OR EXISTS (SELECT 1 FROM dbo.ReportDuplicateSuggestions)
                    THROW 53292, 'Duplicate review work or suggestions exist. Disable the feature and preserve its data.', 1;
                """);

            migrationBuilder.DropTable(
                name: "ReportDuplicateScanWork");

            migrationBuilder.DropTable(
                name: "ReportDuplicateSuggestions");
        }
    }
}
