using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Eisenberg.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReviewFillSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "NeedsReview",
                table: "Instances",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ReviewJson",
                table: "Instances",
                type: "jsonb",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "FillSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    FormId = table.Column<Guid>(type: "uuid", nullable: false),
                    InstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Step = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FillSessions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FillSessions_UserId_InstanceId",
                table: "FillSessions",
                columns: new[] { "UserId", "InstanceId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FillSessions");

            migrationBuilder.DropColumn(
                name: "NeedsReview",
                table: "Instances");

            migrationBuilder.DropColumn(
                name: "ReviewJson",
                table: "Instances");
        }
    }
}
