using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace timelapse.api.Migrations
{
    /// <inheritdoc />
    public partial class AddPrivacyMasks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "privacy_mask",
                table: "viewpoints",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "privacy_mask",
                table: "devices",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "privacy_mask",
                table: "viewpoints");

            migrationBuilder.DropColumn(
                name: "privacy_mask",
                table: "devices");
        }
    }
}
