using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Eisenberg.Data.Migrations
{
    /// <inheritdoc />
    public partial class KafkaRolesArchive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Disabled",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ArchivedAt",
                table: "Forms",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "KafkaOutbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Topic = table.Column<string>(type: "text", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false),
                    Type = table.Column<string>(type: "text", nullable: false),
                    PayloadJson = table.Column<string>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KafkaOutbox", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProcessedKafkaEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessedKafkaEvents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Forms_ArchivedAt",
                table: "Forms",
                column: "ArchivedAt");

            migrationBuilder.CreateIndex(
                name: "IX_KafkaOutbox_PublishedAt",
                table: "KafkaOutbox",
                column: "PublishedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KafkaOutbox");

            migrationBuilder.DropTable(
                name: "ProcessedKafkaEvents");

            migrationBuilder.DropIndex(
                name: "IX_Forms_ArchivedAt",
                table: "Forms");

            migrationBuilder.DropColumn(
                name: "Disabled",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "ArchivedAt",
                table: "Forms");
        }
    }
}
