using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace timelapse.api.Migrations
{
    /// <summary>
    /// The images.storage_location_id index, built CONCURRENTLY so camera uploads carry on while it
    /// builds (CONCURRENTLY can't run in a transaction, hence a migration of its own). If a build is
    /// interrupted it leaves an INVALID index behind, so it's dropped first: re-running this is safe.
    /// Partial, so it stays tiny - only photos in teams' own storage have a value.
    /// </summary>
    public partial class AddImagesStorageLocationIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX CONCURRENTLY IF EXISTS ix_images_storage_location_id;", suppressTransaction: true);
            migrationBuilder.Sql(
                "CREATE INDEX CONCURRENTLY ix_images_storage_location_id ON images (storage_location_id) WHERE storage_location_id IS NOT NULL;",
                suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX CONCURRENTLY IF EXISTS ix_images_storage_location_id;", suppressTransaction: true);
        }
    }
}
