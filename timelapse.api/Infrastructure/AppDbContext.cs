using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using timelapse.core.models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
// using Microsoft.Extensions.Logging;
using timelapse.api.Areas.Identity.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace timelapse.infrastructure
{
    public class AppDbContext : IdentityDbContext<AppUser>
    {
        private IConfiguration _configuration;
        public AppDbContext(DbContextOptions<AppDbContext> options, IConfiguration configuration, ILogger<AppDbContext> logger)
            : base(options)
        {
            _configuration = configuration;
            _logger = logger;
        }

        private ILogger _logger;

        public DbSet<Device> Devices { get; set; }
        public DbSet<UnregisteredDevice> UnregisteredDevices { get; set; }
        public DbSet<Telemetry> Telemetry { get; set; }
        public DbSet<Image> Images { get; set; }
        public DbSet<Team> Teams { get; set; }
        public DbSet<TeamMember> TeamMembers { get; set; }
        public DbSet<TeamInvite> TeamInvites { get; set; }
        public DbSet<Project> Projects { get; set; }
        public DbSet<Site> Sites { get; set; }
        public DbSet<Viewpoint> Viewpoints { get; set; }
        public DbSet<CameraAssignment> CameraAssignments { get; set; }

        public DbSet<Event> Events { get; set; }
        public DbSet<EventType> EventTypes { get; set; }
        public DbSet<EventSubscription> EventSubscriptions { get; set; }
        public DbSet<DeviceClaim> DeviceClaims { get; set; }
        public DbSet<RecordedLocation> RecordedLocations { get; set; }
        public DbSet<Firmware> Firmware { get; set; }
        public DbSet<ExternalFeed> ExternalFeeds { get; set; }
        public DbSet<StorageLocation> StorageLocations { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Explicitly map entity names to plural table names to match existing database
            modelBuilder.Entity<Device>().ToTable("devices");
            modelBuilder.Entity<UnregisteredDevice>().ToTable("unregistered_devices");
            modelBuilder.Entity<Telemetry>().ToTable("telemetry");
            modelBuilder.Entity<Image>().ToTable("images");
            modelBuilder.Entity<Team>().ToTable("teams");
            modelBuilder.Entity<TeamMember>().ToTable("team_members");
            modelBuilder.Entity<TeamInvite>().ToTable("team_invites");
            modelBuilder.Entity<Project>().ToTable("projects");
            modelBuilder.Entity<Site>().ToTable("sites");
            modelBuilder.Entity<Viewpoint>().ToTable("viewpoints");
            modelBuilder.Entity<CameraAssignment>().ToTable("camera_assignments");
            modelBuilder.Entity<Event>().ToTable("events");
            modelBuilder.Entity<EventType>().ToTable("event_types");
            modelBuilder.Entity<RecordedLocation>().ToTable("recorded_locations");
            modelBuilder.Entity<Firmware>().ToTable("firmware");

            // One image per board + version - the board decides whether to update by comparing
            // version strings, so two different images under one name would never both install.
            modelBuilder.Entity<Firmware>()
                .HasIndex(e => new { e.Board, e.Version })
                .IsUnique();

            // Deleting a firmware image just clears any device targeting it.
            modelBuilder.Entity<Device>()
                .HasOne(d => d.TargetFirmware)
                .WithMany()
                .HasForeignKey(d => d.TargetFirmwareId)
                .OnDelete(DeleteBehavior.SetNull);

            // --- Teams, sites and camera assignments ---

            modelBuilder.Entity<TeamMember>()
                .HasKey(m => new { m.TeamId, m.UserId });
            modelBuilder.Entity<TeamMember>()
                .HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(m => m.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<TeamMember>()
                .HasIndex(m => m.UserId);
            // Stored as text so the database reads sensibly and reordering the enum is harmless.
            modelBuilder.Entity<TeamMember>()
                .Property(m => m.Role)
                .HasConversion<string>();

            modelBuilder.Entity<TeamInvite>()
                .HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(i => i.InvitedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<TeamInvite>()
                .HasOne(i => i.Team)
                .WithMany(t => t.Invites)
                .HasForeignKey(i => i.TeamId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<TeamInvite>()
                .HasIndex(i => i.TokenHash)
                .IsUnique();
            modelBuilder.Entity<TeamInvite>()
                .HasIndex(i => new { i.TeamId, i.Email });
            modelBuilder.Entity<TeamInvite>()
                .Property(i => i.Role)
                .HasConversion<string>();

            // Restrict throughout: deleting a team, site or viewpoint that still has history
            // should fail rather than quietly take imagery links and events with it - archive
            // instead.
            modelBuilder.Entity<Project>()
                .HasOne(p => p.Team).WithMany(t => t.Projects)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Site>()
                .HasOne(s => s.Team).WithMany(t => t.Sites)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Site>()
                .HasOne(s => s.Project).WithMany(p => p.Sites)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Viewpoint>()
                .HasOne(v => v.Site).WithMany(s => s.Viewpoints)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Viewpoint>().Property(v => v.PrivacyMask).HasColumnType("jsonb");
            modelBuilder.Entity<Device>().Property(d => d.PrivacyMask).HasColumnType("jsonb");
            modelBuilder.Entity<CameraAssignment>()
                .HasOne(a => a.Viewpoint).WithMany(v => v.CameraAssignments)
                .OnDelete(DeleteBehavior.Restrict);
            // Deleting a device already cascades to its images, so its assignments go too.
            modelBuilder.Entity<CameraAssignment>()
                .HasOne(a => a.Device).WithMany(d => d.CameraAssignments)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<CameraAssignment>()
                .HasIndex(a => new { a.DeviceId, a.StartTime });
            modelBuilder.Entity<CameraAssignment>()
                .HasIndex(a => new { a.ViewpointId, a.StartTime });
            // The no-overlap exclusion constraints and EndTime > StartTime check are raw SQL in
            // the AddTeamsAndSites migration - EF can't model them.

            // Event notification subscriptions: gone with the user, team or site.
            modelBuilder.Entity<EventSubscription>().ToTable("event_subscriptions");
            modelBuilder.Entity<EventSubscription>()
                .HasOne<AppUser>().WithMany()
                .HasForeignKey(s => s.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<EventSubscription>()
                .HasOne(s => s.Team).WithMany()
                .HasForeignKey(s => s.TeamId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<EventSubscription>()
                .HasOne(s => s.Site).WithMany()
                .HasForeignKey(s => s.SiteId)
                .OnDelete(DeleteBehavior.Cascade);
            // One whole-team row per user and team, and one row per user and site. Two filtered
            // indexes, as a plain unique index treats every null SiteId as different.
            modelBuilder.Entity<EventSubscription>()
                .HasIndex(s => new { s.UserId, s.TeamId })
                .IsUnique()
                .HasFilter("site_id IS NULL");
            modelBuilder.Entity<EventSubscription>()
                .HasIndex(s => new { s.UserId, s.SiteId })
                .IsUnique()
                .HasFilter("site_id IS NOT NULL");
            // Finding who to email for a new event.
            modelBuilder.Entity<EventSubscription>()
                .HasIndex(s => s.TeamId);

            // Camera claim codes (see DeviceClaim): gone with the team; a deleted viewpoint or
            // device just leaves the code's history without it.
            modelBuilder.Entity<DeviceClaim>().ToTable("device_claims");
            modelBuilder.Entity<DeviceClaim>()
                .HasIndex(c => c.Code)
                .IsUnique();
            modelBuilder.Entity<DeviceClaim>()
                .HasIndex(c => new { c.TeamId, c.CreatedAt });
            modelBuilder.Entity<DeviceClaim>()
                .HasOne(c => c.Team).WithMany()
                .HasForeignKey(c => c.TeamId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<DeviceClaim>()
                .HasOne(c => c.Viewpoint).WithMany()
                .HasForeignKey(c => c.ViewpointId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<DeviceClaim>()
                .HasOne(c => c.Device).WithMany()
                .HasForeignKey(c => c.DeviceId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<DeviceClaim>()
                .HasOne<AppUser>().WithMany()
                .HasForeignKey(c => c.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Device>()
                .HasOne(d => d.OwnerTeam).WithMany(t => t.Devices)
                .HasForeignKey(d => d.OwnerTeamId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Event>()
                .HasOne(e => e.Viewpoint).WithMany(v => v.Events)
                .HasForeignKey(e => e.ViewpointId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Event>()
                .HasMany(e => e.EventTypes)
                .WithMany(e => e.Events);

            modelBuilder.Entity<Telemetry>()
                .HasIndex(e => e.Timestamp);

            modelBuilder.Entity<Image>()
                .HasIndex(e => e.Timestamp);

            // Viewpoint imagery is "this device's images between these times" per assignment.
            modelBuilder.Entity<Image>()
                .HasIndex(e => new { e.DeviceId, e.Timestamp });

            // Backs both TelemetryController.Post()'s dedupe lookup (latest fix per device) and
            // DevicesController's "last N days" listing.
            modelBuilder.Entity<RecordedLocation>()
                .HasIndex(e => new { e.DeviceId, e.Timestamp });

            // External imagery feeds (see ExternalFeed): one per backing device, gone with it. No
            // navigation back from Device: with one, EFCore.NamingConventions trips over the
            // one-to-one while the model is built ("The object has been removed from the model").
            modelBuilder.Entity<ExternalFeed>().ToTable("external_feeds");
            modelBuilder.Entity<ExternalFeed>()
                .HasOne(f => f.Device).WithOne()
                .HasForeignKey<ExternalFeed>(f => f.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<ExternalFeed>().Property(f => f.Settings).HasColumnType("jsonb");
            modelBuilder.Entity<ExternalFeed>().Property(f => f.SourceType).HasMaxLength(64);
            // The worker's "what's due" query.
            modelBuilder.Entity<ExternalFeed>()
                .HasIndex(f => new { f.Enabled, f.NextPollAt });

            // Teams' own storage (see StorageLocation). Restrict everywhere: a location can't be
            // deleted while a team, project or site points at it, or any photo is stored in it.
            modelBuilder.Entity<StorageLocation>().ToTable("storage_locations");
            modelBuilder.Entity<StorageLocation>()
                .HasOne(l => l.Team).WithMany()
                .HasForeignKey(l => l.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<StorageLocation>().Property(l => l.Settings).HasColumnType("jsonb");
            modelBuilder.Entity<StorageLocation>().Property(l => l.Provider).HasMaxLength(64);
            modelBuilder.Entity<StorageLocation>().Property(l => l.Name).HasMaxLength(200);
            modelBuilder.Entity<Team>().HasOne<StorageLocation>().WithMany()
                .HasForeignKey(t => t.StorageLocationId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Project>().HasOne<StorageLocation>().WithMany()
                .HasForeignKey(p => p.StorageLocationId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Site>().HasOne<StorageLocation>().WithMany()
                .HasForeignKey(s => s.StorageLocationId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Image>().HasOne<StorageLocation>().WithMany()
                .HasForeignKey(i => i.StorageLocationId).OnDelete(DeleteBehavior.Restrict);
            // Partial: nearly every image is in platform storage, so this stays small - it's for
            // "is anything still stored here?".
            modelBuilder.Entity<Image>().HasIndex(i => i.StorageLocationId).HasFilter("storage_location_id IS NOT NULL");
            modelBuilder.Entity<Image>().Property(i => i.StorageKey).HasMaxLength(1024);

            // modelBuilder.Entity<Event>()
            //     .HasOne(e => e.EventType);
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            // _logger.LogInformation("OnConfiguring 4");
            // _logger.LogInformation("_configuration[\"ConnectionStrings:DefaultConnection\"]");
            // _logger.LogInformation(_configuration["ConnectionStrings:DefaultConnection"]);
            // _logger.LogInformation("_configuration.GetConnectionString(\"DefaultConnection\")");
            // _logger.LogInformation(_configuration.GetConnectionString("DefaultConnection"));

            // _logger.LogInformation("_configuration[\"POSTGRESQLCONNSTR_DefaultConnection\"]");
            // _logger.LogInformation(_configuration["POSTGRESQLCONNSTR_DefaultConnection"]);
            // _logger.LogInformation("_configuration[\"KeyVaultName\"]");
            // _logger.LogInformation(_configuration["KeyVaultName"]);

            var connectionString = WithPoolCap(_configuration.GetConnectionString("DefaultConnection"));
            // _logger.LogInformation(connectionString);
            // Under the EF tools (database update), an hour per command: index builds on the images
            // table take longer than the 30 s default. The app itself keeps the default.
            optionsBuilder.UseNpgsql(connectionString, npgsqlOptions => npgsqlOptions.CommandTimeout(EF.IsDesignTime ? 3600 : null))
            .UseSnakeCaseNamingConvention();
        }

        // Npgsql pools up to 100 connections per process by default. The Burstable B1ms database
        // allows about 50 in total, and during a deploy the old and new app processes overlap - so
        // uncapped, the two can use them all up and every query fails ("too many clients") until
        // the old one exits. A connection string that sets its own Maximum Pool Size keeps it.
        private const int DefaultMaxPoolSize = 20;
        private static readonly string[] MaxPoolSizeKeys = { "Maximum Pool Size", "Max Pool Size", "MaxPoolSize" };

        private static string? WithPoolCap(string? connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                return connectionString;
            }
            // NpgsqlConnectionStringBuilder.ContainsKey is true for any keyword Npgsql knows, set or
            // not - so check the raw keys (case-insensitive) for each way of spelling it.
            var raw = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
            if (MaxPoolSizeKeys.Any(raw.ContainsKey))
            {
                return connectionString;
            }
            var builder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString) { MaxPoolSize = DefaultMaxPoolSize };
            return builder.ConnectionString;
        }
    }
}