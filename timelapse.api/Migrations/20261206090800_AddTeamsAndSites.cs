using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace timelapse.api.Migrations
{
    /// <inheritdoc />
    public partial class AddTeamsAndSites : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The earlier, never-finished organisations attempt. Its rows are test data (confirmed
            // 2026-12-06), and its tables have drifted between environments (dev has a stray
            // projects.container_overide_id -> containers FK no migration created), so drop them
            // outright rather than let EF rename projects in place.
            migrationBuilder.Sql(@"
                DROP TABLE IF EXISTS device_project_contracts CASCADE;
                DROP TABLE IF EXISTS organisation_user_join_entry CASCADE;
                DROP TABLE IF EXISTS projects CASCADE;
                DROP TABLE IF EXISTS organisations CASCADE;
                DELETE FROM ""AspNetRoles"" WHERE name = 'OrganisationAdmin';
            ");

            // Covered by ix_images_device_id_timestamp below.
            migrationBuilder.DropIndex(
                name: "ix_images_device_id",
                table: "images");

            migrationBuilder.AddColumn<int>(
                name: "viewpoint_id",
                table: "events",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "owner_team_id",
                table: "devices",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "teams",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    archived = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_teams", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "projects",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    team_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    archived = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_projects", x => x.id);
                    table.ForeignKey(
                        name: "fk_projects_teams_team_id",
                        column: x => x.team_id,
                        principalTable: "teams",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_projects_team_id",
                table: "projects",
                column: "team_id");

            migrationBuilder.CreateTable(
                name: "sites",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    team_id = table.Column<int>(type: "integer", nullable: false),
                    project_id = table.Column<int>(type: "integer", nullable: true),
                    name = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    latitude = table.Column<double>(type: "double precision", nullable: true),
                    longitude = table.Column<double>(type: "double precision", nullable: true),
                    archived = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sites", x => x.id);
                    table.ForeignKey(
                        name: "fk_sites_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_sites_teams_team_id",
                        column: x => x.team_id,
                        principalTable: "teams",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "team_members",
                columns: table => new
                {
                    team_id = table.Column<int>(type: "integer", nullable: false),
                    user_id = table.Column<string>(type: "text", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_team_members", x => new { x.team_id, x.user_id });
                    table.ForeignKey(
                        name: "fk_team_members_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalTable: "AspNetUsers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_team_members_teams_team_id",
                        column: x => x.team_id,
                        principalTable: "teams",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "viewpoints",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    site_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    latitude = table.Column<double>(type: "double precision", nullable: true),
                    longitude = table.Column<double>(type: "double precision", nullable: true),
                    heading = table.Column<int>(type: "integer", nullable: true),
                    pitch = table.Column<int>(type: "integer", nullable: true),
                    height_mm = table.Column<int>(type: "integer", nullable: true),
                    archived = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_viewpoints", x => x.id);
                    table.ForeignKey(
                        name: "fk_viewpoints_sites_site_id",
                        column: x => x.site_id,
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "camera_assignments",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    viewpoint_id = table.Column<int>(type: "integer", nullable: false),
                    device_id = table.Column<int>(type: "integer", nullable: false),
                    start_time = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    end_time = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    end_reason = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_camera_assignments", x => x.id);
                    table.ForeignKey(
                        name: "fk_camera_assignments_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_camera_assignments_viewpoints_viewpoint_id",
                        column: x => x.viewpoint_id,
                        principalTable: "viewpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_images_device_id_timestamp",
                table: "images",
                columns: new[] { "device_id", "timestamp" });

            migrationBuilder.CreateIndex(
                name: "ix_events_viewpoint_id",
                table: "events",
                column: "viewpoint_id");

            migrationBuilder.CreateIndex(
                name: "ix_devices_owner_team_id",
                table: "devices",
                column: "owner_team_id");

            migrationBuilder.CreateIndex(
                name: "ix_camera_assignments_device_id_start_time",
                table: "camera_assignments",
                columns: new[] { "device_id", "start_time" });

            migrationBuilder.CreateIndex(
                name: "ix_camera_assignments_viewpoint_id_start_time",
                table: "camera_assignments",
                columns: new[] { "viewpoint_id", "start_time" });

            migrationBuilder.CreateIndex(
                name: "ix_sites_project_id",
                table: "sites",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_sites_team_id",
                table: "sites",
                column: "team_id");

            migrationBuilder.CreateIndex(
                name: "ix_team_members_user_id",
                table: "team_members",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_viewpoints_site_id",
                table: "viewpoints",
                column: "site_id");

            migrationBuilder.AddForeignKey(
                name: "fk_devices_team_owner_team_id",
                table: "devices",
                column: "owner_team_id",
                principalTable: "teams",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_events_viewpoints_viewpoint_id",
                table: "events",
                column: "viewpoint_id",
                principalTable: "viewpoints",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // --- Constraints EF can't model ---
            // A camera is in at most one place at a time, and a viewpoint has at most one camera.
            // Half-open ranges, so a swap can end one assignment at the instant the next starts; a
            // NULL end_time is an unbounded upper end (still there).
            migrationBuilder.Sql(@"
                CREATE EXTENSION IF NOT EXISTS btree_gist;

                ALTER TABLE camera_assignments
                    ADD CONSTRAINT ck_camera_assignments_end_after_start
                    CHECK (end_time IS NULL OR end_time > start_time);

                ALTER TABLE camera_assignments
                    ADD CONSTRAINT ex_camera_assignments_device_no_overlap
                    EXCLUDE USING gist (device_id WITH =, tstzrange(start_time, end_time, '[)') WITH &&);

                ALTER TABLE camera_assignments
                    ADD CONSTRAINT ex_camera_assignments_viewpoint_no_overlap
                    EXCLUDE USING gist (viewpoint_id WITH =, tstzrange(start_time, end_time, '[)') WITH &&);
            ");

            // --- Existing data ---
            // One team, "Venari", that owns every camera and has every existing user in it (Identity
            // Admins as Owner, everyone else as Member) - the same visibility everyone has today.
            // Real customer teams get split out afterwards in the UI.
            //
            // Every camera that has ever uploaded an image gets its own site (named after the
            // camera, archived if the camera is retired) with one viewpoint, and an assignment
            // from its first image - open-ended, or ending just after its last image if retired.
            // That reproduces today's per-camera view exactly; past swaps are then fixed in the UI
            // by moving assignments into the right site. Cameras with no images (test rows) get
            // no site, i.e. they're in maintenance.
            //
            // The latest DeviceLocation becomes the site pin and the viewpoint's position. Events
            // move to their camera's viewpoint.
            migrationBuilder.Sql(@"
                INSERT INTO teams (name, created_at, archived) VALUES ('Venari', now(), false);

                INSERT INTO team_members (team_id, user_id, role, created_at)
                SELECT t.id, u.id,
                       CASE WHEN EXISTS (
                           SELECT 1 FROM ""AspNetUserRoles"" ur
                           JOIN ""AspNetRoles"" r ON r.id = ur.role_id
                           WHERE ur.user_id = u.id AND r.name = 'Admin')
                       THEN 'Owner' ELSE 'Member' END,
                       now()
                FROM ""AspNetUsers"" u
                CROSS JOIN teams t
                WHERE t.name = 'Venari';

                UPDATE devices SET owner_team_id = (SELECT id FROM teams WHERE name = 'Venari');

                ALTER TABLE sites ADD COLUMN migrated_from_device_id integer;

                INSERT INTO sites (team_id, name, description, latitude, longitude, archived, created_at, migrated_from_device_id)
                SELECT t.id, d.name, coalesce(d.short_description, ''), loc.latitude, loc.longitude, d.retired, now(), d.id
                FROM devices d
                CROSS JOIN teams t
                LEFT JOIN LATERAL (
                    SELECT l.latitude, l.longitude FROM device_location l
                    WHERE l.device_id = d.id ORDER BY l.timestamp DESC LIMIT 1
                ) loc ON true
                WHERE t.name = 'Venari'
                  AND EXISTS (SELECT 1 FROM images i WHERE i.device_id = d.id)
                ORDER BY d.id;

                INSERT INTO viewpoints (site_id, name, description, sort_order, latitude, longitude, heading, pitch, height_mm, archived)
                SELECT s.id, 'Main', '', 0, loc.latitude, loc.longitude, loc.heading, loc.pitch, loc.height_mm, false
                FROM sites s
                LEFT JOIN LATERAL (
                    SELECT l.latitude, l.longitude, l.heading, l.pitch, l.height_mm FROM device_location l
                    WHERE l.device_id = s.migrated_from_device_id ORDER BY l.timestamp DESC LIMIT 1
                ) loc ON true
                WHERE s.migrated_from_device_id IS NOT NULL;

                INSERT INTO camera_assignments (viewpoint_id, device_id, start_time, end_time, end_reason, created_at, created_by_user_id)
                SELECT v.id, d.id,
                       (SELECT min(i.timestamp) FROM images i WHERE i.device_id = d.id),
                       CASE WHEN d.retired
                            THEN (SELECT max(i.timestamp) FROM images i WHERE i.device_id = d.id) + interval '1 millisecond'
                       END,
                       CASE WHEN d.retired THEN 'Camera retired' ELSE '' END,
                       now(), NULL
                FROM viewpoints v
                JOIN sites s ON s.id = v.site_id
                JOIN devices d ON d.id = s.migrated_from_device_id;

                UPDATE events e SET viewpoint_id = a.viewpoint_id
                FROM camera_assignments a
                WHERE a.device_id = e.device_id;

                ALTER TABLE sites DROP COLUMN migrated_from_device_id;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Schema only: the old organisation/project rows were test data and aren't restored,
            // and sites/viewpoints/assignments/teams are discarded (events keep their device_id).
            migrationBuilder.DropForeignKey(name: "fk_devices_team_owner_team_id", table: "devices");
            migrationBuilder.DropForeignKey(name: "fk_events_viewpoints_viewpoint_id", table: "events");

            migrationBuilder.DropTable(name: "camera_assignments");
            migrationBuilder.DropTable(name: "team_members");
            migrationBuilder.DropTable(name: "viewpoints");
            migrationBuilder.DropTable(name: "sites");
            migrationBuilder.DropTable(name: "projects");
            migrationBuilder.DropTable(name: "teams");

            migrationBuilder.DropIndex(name: "ix_images_device_id_timestamp", table: "images");
            migrationBuilder.DropIndex(name: "ix_events_viewpoint_id", table: "events");
            migrationBuilder.DropIndex(name: "ix_devices_owner_team_id", table: "devices");
            migrationBuilder.DropColumn(name: "viewpoint_id", table: "events");
            migrationBuilder.DropColumn(name: "owner_team_id", table: "devices");

            migrationBuilder.CreateIndex(name: "ix_images_device_id", table: "images", column: "device_id");

            migrationBuilder.CreateTable(
                name: "organisations",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    soft_delete_flag = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table => table.PrimaryKey("pk_organisations", x => x.id));

            migrationBuilder.CreateTable(
                name: "projects",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    organisation_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_projects", x => x.id);
                    table.ForeignKey(
                        name: "fk_projects_organisation_organisation_id",
                        column: x => x.organisation_id,
                        principalTable: "organisations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "organisation_user_join_entry",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<string>(type: "text", nullable: false),
                    organisation_id = table.Column<int>(type: "integer", nullable: false),
                    creation_date = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    organisation_admin = table.Column<bool>(type: "boolean", nullable: false),
                    organisation_owner = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_organisation_user_join_entry", x => x.id);
                    table.ForeignKey(
                        name: "fk_organisation_user_join_entry_organisation_organisation_id",
                        column: x => x.organisation_id,
                        principalTable: "organisations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "device_project_contracts",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    start_date = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    end_date = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    project_id = table.Column<int>(type: "integer", nullable: false),
                    device_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_project_contracts", x => x.id);
                    table.ForeignKey(
                        name: "fk_device_project_contracts_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_device_project_contracts_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(name: "ix_projects_organisation_id", table: "projects", column: "organisation_id");
            migrationBuilder.CreateIndex(name: "ix_organisation_user_join_entry_organisation_id", table: "organisation_user_join_entry", column: "organisation_id");
            migrationBuilder.CreateIndex(name: "ix_device_project_contracts_device_id", table: "device_project_contracts", column: "device_id");
            migrationBuilder.CreateIndex(name: "ix_device_project_contracts_project_id", table: "device_project_contracts", column: "project_id");
        }
    }
}
