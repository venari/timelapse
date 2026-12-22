# Data model

The timelapse API's database model: PostgreSQL via EF Core (`timelapse.api/Infrastructure/AppDbContext.cs`), with entity classes in `timelapse.core/Models/`. Table and column names are snake_case (`UseSnakeCaseNamingConvention()`). This diagram was taken from `AppDbContextModelSnapshot.cs`.

```mermaid
erDiagram
    teams ||--o{ team_members : "has members"
    AspNetUsers ||--o{ team_members : "user_id"
    teams ||--o{ team_invites : "pending invitations"
    AspNetUsers |o--o{ team_invites : "invited_by_user_id"
    teams ||--o{ projects : "has"
    teams ||--o{ sites : "has"
    projects |o--o{ sites : "groups (optional)"
    sites ||--o{ viewpoints : "has"
    viewpoints ||--o{ camera_assignments : "cameras over time"
    devices ||--o{ camera_assignments : "assigned to"
    teams |o--o{ devices : "owns (owner_team_id)"
    viewpoints |o--o{ events : "where it happened"

    devices ||--o{ telemetry : "reports"
    devices ||--o| external_feeds : "fetched from (feed cameras only)"
    teams ||--o{ storage_locations : "own storage"
    storage_locations |o--o{ teams : "chosen by (storage_location_id)"
    storage_locations |o--o{ projects : "chosen by"
    storage_locations |o--o{ sites : "chosen by"
    storage_locations |o--o{ images : "stored in"
    devices ||--o{ images : "captures"
    devices ||--o{ recorded_locations : "GPS fixes"
    devices ||--o{ device_location : "legacy installed position"
    devices ||--o{ events : "has"

    images ||--o{ events : "start_image"
    images ||--o{ events : "end_image"
    events ||--o{ event_event_type : ""
    event_types ||--o{ event_event_type : ""
    events ||--o{ event_comment : "comments"
    AspNetUsers ||..o{ events : "created_by / last_edited_by (no FK)"
    AspNetUsers ||..o{ event_comment : "user_id (no FK)"

    teams {
        int id PK
        string name
        datetime created_at
        bool archived
    }
    team_members {
        int team_id PK, FK
        string user_id PK, FK "AspNetUsers.Id"
        string role "Viewer | Member | Admin | Owner"
        datetime created_at
    }
    team_invites {
        int id PK
        int team_id FK
        string email
        string role "Viewer | Member | Admin | Owner"
        string token_hash UK "SHA-256 of the emailed token"
        string invited_by_user_id FK "nullable, SET NULL"
        datetime created_at
        datetime expires_at
        datetime accepted_at "nullable"
        datetime revoked_at "nullable"
    }
    projects {
        int id PK
        int team_id FK
        string name
        string description
        bool archived
    }
    sites {
        int id PK
        int team_id FK
        int project_id FK "nullable"
        string name
        string description
        double latitude "nullable"
        double longitude "nullable"
        bool archived
    }
    viewpoints {
        int id PK
        int site_id FK
        string name
        int sort_order
        double latitude "nullable"
        double longitude "nullable"
        int heading "nullable"
        int pitch "nullable"
        int height_mm "nullable"
        bool archived
    }
    camera_assignments {
        int id PK
        int viewpoint_id FK
        int device_id FK
        datetime start_time
        datetime end_time "nullable = still there"
        string end_reason
        string created_by_user_id "nullable"
    }
    devices {
        int id PK
        int owner_team_id FK "nullable"
        string serial_number "required"
        string name "required"
        string short_description
        string description
        bool support_mode
        bool monitoring_mode
        bool retired
        bool hibernate_mode
        bool power_off
        bool service
        bool wide_angle
        bool sleep_during_night
        int daytime_starts_at_h "default 7"
        int daytime_ends_at_h "default 17"
        int utc_offset_minutes "default 720"
        int camera_interval_s "default 300"
        bool hflip
        bool vflip
        bool enable_long_exposure_at_night "default true"
        int long_exposure_xclk_hz "default 8000000"
        int geo_interval_s "default 3600"
        int auto_sync_period_s "default 300"
        bool reset_setup_ap_attempts
        string api_url
    }
    external_feeds {
        int id PK
        int device_id FK "unique, CASCADE - the feed's camera"
        string source_type "IImagerySource type, e.g. http"
        jsonb settings "source's non-secret fields"
        string secrets "source's secret fields, Data Protection encrypted"
        string state "source's cursor (ETag, hash...)"
        int poll_interval_s
        bool enabled
        datetime next_poll_at "schedule + worker claim; index (enabled, next_poll_at)"
        datetime last_poll_at "nullable"
        datetime last_success_at "nullable"
        datetime last_image_at "nullable"
        string last_error "nullable"
        int consecutive_failures
        datetime created_at
    }
    unregistered_devices {
        int id PK
        string serial_number
    }
    telemetry {
        int id PK
        int device_id FK
        datetime timestamp "indexed"
        int temperature_c
        int battery_percent
        string status "raw JSON blob, parsed in code"
        int disk_space_free "nullable"
        int uptime_seconds "nullable"
        int pending_images "nullable"
        int uploaded_images "nullable"
        int pending_telemetry "nullable"
        int uploaded_telemetry "nullable"
    }
    images {
        int id PK
        int device_id FK
        datetime timestamp "indexed"
        string blob_uri "platform Azure blob; null when in a team's storage"
        int storage_location_id FK "nullable, RESTRICT; partial index"
        string storage_key "key within that location"
    }
    storage_locations {
        int id PK
        int team_id FK "RESTRICT"
        string name
        string provider "IStorageProvider type: s3, azure-blob"
        jsonb settings "provider's non-secret fields (bucket, endpoint...)"
        string secrets "keys, Data Protection encrypted"
        datetime verified_at "last successful write+read check"
        datetime last_error_at "nullable - last failed photo write"
        string last_error "nullable"
        datetime created_at
    }
    recorded_locations {
        int id PK
        int device_id FK "index (device_id, timestamp)"
        double latitude
        double longitude
        datetime timestamp
    }
    device_location {
        int id PK
        int device_id FK
        double latitude
        double longitude
        datetime timestamp
        int heading "nullable"
        int pitch "nullable"
        int height_mm "nullable"
        string description
    }
    events {
        int id PK
        int device_id FK
        int viewpoint_id FK "nullable"
        int start_image_id FK
        int end_image_id FK
        datetime start_time
        datetime end_time
        datetime created_date
        string created_by_user_id
        datetime last_edited_date
        string last_edited_by_user_id
        string description
    }
    event_types {
        int id PK
        string name
        string description
    }
    event_event_type {
        int events_id PK, FK
        int event_types_id PK, FK
    }
    event_comment {
        int id PK
        int event_id FK
        string user_id
        datetime created_date
        string text
    }
    AspNetUsers {
        string id PK
        string user_name
        string email
        string etc "standard ASP.NET Identity columns"
    }
```

## Notes

- **Device is the hub.** Telemetry, images, GPS fixes (`recorded_locations`), legacy installed positions (`device_location`) and events all hang off `devices`. Every FK is required and cascades on delete, so deleting a device removes all of its history.
- **Tenancy:** Team → (optional) Project → Site → Viewpoint. Users join teams through `team_members` with a role (Viewer < Member < Admin < Owner). Identity role `Admin` = Venari staff, who see everything.
- **Invitations (`team_invites`):** only for people without an account (existing accounts are added to `team_members` straight away). The emailed link carries a random token; only its SHA-256 is stored. An invite is pending while `accepted_at` and `revoked_at` are null and `expires_at` (14 days) hasn't passed; resending replaces the token. Accepting creates the account with its email confirmed. Accounts are no longer created any other way - the Identity Register page is gone.
- **Sites, not devices, are what users browse.** A viewpoint (one camera position on a site, e.g. "North end") gets its imagery from `camera_assignments`: "device X was here from `start_time` until `end_time`", half-open `[start, end)`. Images stay keyed to the device that took them; a viewpoint's imagery is its cameras' images within their assignments, so swapping a camera or correcting an assignment's dates needs no data rewrite. Exclusion constraints (`btree_gist`) stop a device being in two places at once or a viewpoint having two cameras at once.
- **Maintenance:** a device with no open assignment isn't on any site; its images show only on its own camera page.
- **Ownership:** `devices.owner_team_id` is the team that owns the camera (sees its config, telemetry, logs). It can be assigned to another team's site (leasing); that team sees imagery only within the assignment.
- **Users** come from ASP.NET Core Identity (`AspNetUsers`, `AppUser` has no extra fields). `team_members.user_id` has a real FK; the other user references (`events.created_by_user_id` / `last_edited_by_user_id`, `event_comment.user_id`, `camera_assignments.created_by_user_id`) are plain strings with **no database FK**. The other Identity tables (`AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, and so on) are left off the diagram.
- **`recorded_locations` vs `device_location`:** `recorded_locations` holds GPS fixes the device reports itself (deduped per device in `TelemetryController.Post()`). `device_location` held the installed position entered by a person, with heading, pitch and height. Since the teams/sites migration the position and direction belong on `viewpoints` (the migration copied each device's latest `device_location` there, and the site page sets them on a map). `device_location` is no longer written or read; it's kept only for its history.
- **`telemetry.status`** stores the device's raw status JSON (PiJuice format on the Pi units, a different set of keys on the ESP32). Battery voltage and current, IO voltage, geo, WiFi/internet state and charge state are **computed properties** parsed from that JSON in `Telemetry.cs`. They are not columns.
- **`unregistered_devices`** stands alone: these are serial numbers seen by the API that don't yet match a `devices` row.
- **`event_comment`** comes from the abstract `Comment` / `EventComment` classes. EF finds it through `Event.Comments`; it has no `DbSet` of its own.
- **Photo storage (`storage_locations`):** a team can keep photos in its own storage (S3-compatible or Azure) instead of the platform's. `teams`, `projects` and `sites` each have a nullable `storage_location_id`; a photo goes to its site's choice, else the project's, else the site team's (a camera not on any site: its owner team's), else platform storage. Each image records where it went (`storage_location_id` + `storage_key`, or `blob_uri` for platform storage), so changing a site's storage only affects new photos. Locations are RESTRICT-referenced: one in use, or holding photos, can't be deleted, and once it holds photos only its name and credentials can change.
- **Not in the database:** image binaries (in the platform's Azure blob storage, referenced by `images.blob_uri`, or in a team's storage location), device log chunks and core dumps (sent straight to append/blob storage by `LogController`), and `AggregatedTelemetry` (a query-time DTO that holds min/max/avg per time bucket).
