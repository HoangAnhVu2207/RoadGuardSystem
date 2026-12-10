using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class OfflineUploadAttemptLineage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SupersededByUploadId",
                table: "UploadSessions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_UploadSessions_SupersededByUploadId",
                table: "UploadSessions",
                column: "SupersededByUploadId",
                unique: true,
                filter: "[SupersededByUploadId] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_UploadSessions_UploadSessions_SupersededByUploadId",
                table: "UploadSessions",
                column: "SupersededByUploadId",
                principalTable: "UploadSessions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_UploadSessions_UploadSessions_SupersededByUploadId",
                table: "UploadSessions");

            migrationBuilder.DropIndex(
                name: "IX_UploadSessions_SupersededByUploadId",
                table: "UploadSessions");

            migrationBuilder.DropColumn(
                name: "SupersededByUploadId",
                table: "UploadSessions");
        }
    }
}
