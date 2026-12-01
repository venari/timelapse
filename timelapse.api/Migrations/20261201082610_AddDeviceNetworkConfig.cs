using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace timelapse.api.Migrations
{
    /// <inheritdoc />
    public partial class AddDeviceNetworkConfig : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "cellular_enabled",
                table: "devices",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "device_secret_hash",
                table: "devices",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "network_config_revision",
                table: "devices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "wifi_enabled",
                table: "devices",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "wifi_password",
                table: "devices",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "wifi_ssid",
                table: "devices",
                type: "text",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "cellular_enabled",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "device_secret_hash",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "network_config_revision",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "wifi_enabled",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "wifi_password",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "wifi_ssid",
                table: "devices");
        }
    }
}
