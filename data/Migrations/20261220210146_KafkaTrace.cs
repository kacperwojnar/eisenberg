using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Eisenberg.Data.Migrations
{
    /// <inheritdoc />
    public partial class KafkaTrace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                schema: "messaging",
                table: "KafkaOutbox",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TraceParent",
                schema: "messaging",
                table: "KafkaOutbox",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CorrelationId",
                schema: "messaging",
                table: "KafkaOutbox");

            migrationBuilder.DropColumn(
                name: "TraceParent",
                schema: "messaging",
                table: "KafkaOutbox");
        }
    }
}
