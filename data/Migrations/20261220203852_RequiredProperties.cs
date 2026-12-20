using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Eisenberg.Data.Migrations
{
    /// <inheritdoc />
    public partial class RequiredProperties : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RequiredPropertiesJson",
                table: "Organizations",
                type: "jsonb",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RequiredPropertiesJson",
                table: "Organizations");
        }
    }
}
