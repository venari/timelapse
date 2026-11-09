# Data model

The timelapse API's database model: PostgreSQL via EF Core (`timelapse.api/Infrastructure/AppDbContext.cs`), with entity classes in `timelapse.core/Models/`. Table and column names are snake_case (`UseSnakeCaseNamingConvention()`). This diagram was taken from `AppDbContextModelSnapshot.cs`.

```mermaid
erDiagram
    organisations ||--o{ projects : "has"
    organisations ||--o{ organisation_user_join_entry : "has members"
    AspNetUsers ||..o{ organisation_user_join_entry : "user_id (no FK)"

    projects ||--o{ device_project_contracts : "contracts"
    devices  ||--o{ device_project_contracts : "contracted to"

    devices ||--o{ telemetry : "reports"
    devices ||--o{ images : "captures"
    devices ||--o{ recorded_locations : "GPS fixes"
    devices ||--o{ device_location : "installed at"
    devices ||--o{ events : "has"

    images ||--o{ events : "start_image"
    images ||--o{ events : "end_image"
    events ||--o{ event_event_type : ""
    event_types ||--o{ event_event_type : ""
    events ||--o{ event_comment : "comments"
    AspNetUsers ||..o{ events : "created_by / last_edited_by (no FK)"
    AspNetUsers ||..o{ event_comment : "user_id (no FK)"

    organisations {
        int id PK
        string name
        bool soft_delete_flag
    }
    organisation_user_join_entry {
        int id PK
        string user_id "AspNetUsers.Id"
        int organisation_id FK
        datetime creation_date
        bool organisation_admin
        bool organisation_owner
    }
    projects {
        int id PK
        string name
        int organisation_id FK
    }
    device_project_contracts {
        int id PK
        int project_id FK
        int device_id FK
        datetime start_date
        datetime end_date
    }
    devices {
        int id PK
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
        string blob_uri "Azure blob"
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

- **Device is the hub.** Telemetry, images, GPS fixes (`recorded_locations`), installed positions (`device_location`) and events all hang off `devices`. Every FK is required and cascades on delete, so deleting a device removes all of its history.
- **Tenancy chain:** Organisation → Project → DeviceProjectContract → Device. A device belongs to a project through a date-ranged contract (`start_date`/`end_date`), not a direct FK, so it can be moved between projects over time.
- **Users** come from ASP.NET Core Identity (`AspNetUsers`, `AppUser` has no extra fields). Every reference to a user (`organisation_user_join_entry.user_id`, `events.created_by_user_id` / `last_edited_by_user_id`, `event_comment.user_id`) is a plain string with **no database FK**. The other Identity tables (`AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, and so on) are left off the diagram.
- **`recorded_locations` vs `device_location`:** `recorded_locations` holds GPS fixes the device reports itself (deduped per device in `TelemetryController.Post()`). `device_location` holds the installed position entered by a person, with heading, pitch and height. `Device.CurrentLocation` is the latest `device_location`.
- **`telemetry.status`** stores the device's raw status JSON (PiJuice format on the Pi units, a different set of keys on the ESP32). Battery voltage and current, IO voltage, geo, WiFi/internet state and charge state are **computed properties** parsed from that JSON in `Telemetry.cs`. They are not columns.
- **`unregistered_devices`** stands alone: these are serial numbers seen by the API that don't yet match a `devices` row.
- **`event_comment`** comes from the abstract `Comment` / `EventComment` classes. EF finds it through `Event.Comments`; it has no `DbSet` of its own.
- **Not in the database:** image binaries (in Azure blob storage, referenced by `images.blob_uri`), device log chunks and core dumps (sent straight to append/blob storage by `LogController`), and `AggregatedTelemetry` (a query-time DTO that holds min/max/avg per time bucket).
