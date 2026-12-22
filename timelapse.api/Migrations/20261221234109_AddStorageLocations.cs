using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace timelapse.api.Migrations
{
    /// <inheritdoc />
    public partial class AddStorageLocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "storage_location_id",
                table: "teams",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "storage_location_id",
                table: "sites",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "storage_location_id",
                table: "projects",
                type: "integer",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "blob_uri",
                table: "images",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<string>(
                name: "storage_key",
                table: "images",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "storage_location_id",
                table: "images",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "storage_locations",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    team_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    provider = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    settings = table.Column<string>(type: "jsonb", nullable: false),
                    secrets = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    verified_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_error_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_storage_locations", x => x.id);
                    table.ForeignKey(
                        name: "fk_storage_locations_teams_team_id",
                        column: x => x.team_id,
                        principalTable: "teams",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_teams_storage_location_id",
                table: "teams",
                column: "storage_location_id");

            migrationBuilder.CreateIndex(
                name: "ix_sites_storage_location_id",
                table: "sites",
                column: "storage_location_id");

            migrationBuilder.CreateIndex(
                name: "ix_projects_storage_location_id",
                table: "projects",
                column: "storage_location_id");

            // ix_images_storage_location_id is built in the next migration, concurrently: on the
            // live images table (millions of rows) a plain CREATE INDEX outlasted EF's command
            // timeout and blocks uploads while it runs.

            migrationBuilder.CreateIndex(
                name: "ix_storage_locations_team_id",
                table: "storage_locations",
                column: "team_id");

            // NOT VALID: every existing image has a NULL storage_location_id, so there is nothing to
            // check - this skips the full scan of the images table that validating would do. New
            // and updated rows are still checked.
            migrationBuilder.Sql(
                "ALTER TABLE images ADD CONSTRAINT fk_images_storage_locations_storage_location_id " +
                "FOREIGN KEY (storage_location_id) REFERENCES storage_locations (id) ON DELETE RESTRICT NOT VALID;");

            migrationBuilder.AddForeignKey(
                name: "fk_projects_storage_locations_storage_location_id",
                table: "projects",
                column: "storage_location_id",
                principalTable: "storage_locations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_sites_storage_locations_storage_location_id",
                table: "sites",
                column: "storage_location_id",
                principalTable: "storage_locations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_teams_storage_locations_storage_location_id",
                table: "teams",
                column: "storage_location_id",
                principalTable: "storage_locations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_images_storage_locations_storage_location_id",
                table: "images");

            migrationBuilder.DropForeignKey(
                name: "fk_projects_storage_locations_storage_location_id",
                table: "projects");

            migrationBuilder.DropForeignKey(
                name: "fk_sites_storage_locations_storage_location_id",
                table: "sites");

            migrationBuilder.DropForeignKey(
                name: "fk_teams_storage_locations_storage_location_id",
                table: "teams");

            migrationBuilder.DropTable(
                name: "storage_locations");

            migrationBuilder.DropIndex(
                name: "ix_teams_storage_location_id",
                table: "teams");

            migrationBuilder.DropIndex(
                name: "ix_sites_storage_location_id",
                table: "sites");

            migrationBuilder.DropIndex(
                name: "ix_projects_storage_location_id",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "storage_location_id",
                table: "teams");

            migrationBuilder.DropColumn(
                name: "storage_location_id",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "storage_location_id",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "storage_key",
                table: "images");

            migrationBuilder.DropColumn(
                name: "storage_location_id",
                table: "images");

            migrationBuilder.AlterColumn<string>(
                name: "blob_uri",
                table: "images",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }
    }
}
