using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace timelapse.api.Migrations
{
    /// <inheritdoc />
    public partial class AddDeviceIrControls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ir_board_fitted",
                table: "devices",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ir_colour",
                table: "devices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ir_filter_direction",
                table: "devices",
                type: "text",
                nullable: false,
                defaultValue: "auto");

            migrationBuilder.AddColumn<string>(
                name: "ir_mode",
                table: "devices",
                type: "text",
                nullable: false,
                defaultValue: "auto");

            migrationBuilder.AddColumn<string>(
                name: "ir_status",
                table: "devices",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ir_board_fitted",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "ir_colour",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "ir_filter_direction",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "ir_mode",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "ir_status",
                table: "devices");
        }
    }
}
