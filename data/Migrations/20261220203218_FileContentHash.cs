using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Eisenberg.Data.Migrations
{
    /// <inheritdoc />
    public partial class FileContentHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContentSha256",
                table: "Files",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_Files_UploadedByUserId_OrganizationId_ContentSha256",
                table: "Files",
                columns: new[] { "UploadedByUserId", "OrganizationId", "ContentSha256" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Files_UploadedByUserId_OrganizationId_ContentSha256",
                table: "Files");

            migrationBuilder.DropColumn(
                name: "ContentSha256",
                table: "Files");
        }
    }
}
