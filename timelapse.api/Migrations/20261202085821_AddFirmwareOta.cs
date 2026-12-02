using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace timelapse.api.Migrations
{
    /// <inheritdoc />
    public partial class AddFirmwareOta : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "allow_firmware_over_cellular",
                table: "devices",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "firmware_board",
                table: "devices",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "firmware_reported_at",
                table: "devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "firmware_update_status",
                table: "devices",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "firmware_update_status_at",
                table: "devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "firmware_version",
                table: "devices",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "target_firmware_id",
                table: "devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "target_firmware_sha256",
                table: "devices",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "target_firmware_size",
                table: "devices",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "target_firmware_version",
                table: "devices",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "firmware",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    version = table.Column<string>(type: "text", nullable: false),
                    board = table.Column<string>(type: "text", nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    sha256 = table.Column<string>(type: "text", nullable: false),
                    blob_name = table.Column<string>(type: "text", nullable: false),
                    notes = table.Column<string>(type: "text", nullable: false),
                    uploaded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    uploaded_by = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_firmware", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_devices_target_firmware_id",
                table: "devices",
                column: "target_firmware_id");

            migrationBuilder.CreateIndex(
                name: "ix_firmware_board_version",
                table: "firmware",
                columns: new[] { "board", "version" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_devices_firmware_target_firmware_id",
                table: "devices",
                column: "target_firmware_id",
                principalTable: "firmware",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_devices_firmware_target_firmware_id",
                table: "devices");

            migrationBuilder.DropTable(
                name: "firmware");

            migrationBuilder.DropIndex(
                name: "ix_devices_target_firmware_id",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "allow_firmware_over_cellular",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "firmware_board",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "firmware_reported_at",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "firmware_update_status",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "firmware_update_status_at",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "firmware_version",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "target_firmware_id",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "target_firmware_sha256",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "target_firmware_size",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "target_firmware_version",
                table: "devices");
        }
    }
}
