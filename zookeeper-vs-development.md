# Changes from `release/zookeeper` to `development`

As of 9 December 2026.

`release/zookeeper` (what enviroeyes-dev deploys from) was last changed on 18 July 2025. `development` has every commit it has, plus 265 more (281 counting merges): about 17 months of work. Overall that is 1,105 files changed, much of it vendored libraries (NimBLE for the ESP32) and the built web bundle.

`release/zookeeper-prod` is `release/zookeeper` plus 3 commits of its own (August 2025): production config, slow log retrieval, and email subjects and bodies read from configuration. Those email changes were made to the Razor account pages, which `development` has since removed. See [Upgrade impact](#upgrade-impact).

## At a glance

- **New web app.** A React app replaces the Razor pages, including sign-in and account pages.
- **Teams, sites and viewpoints.** Access is now per team: Team → (Project) → Site → Viewpoint, with cameras assigned to viewpoints over time.
- **New camera hardware.** An ESP32 camera ("EnviroCam") with WiFi and LTE uplinks, GPS, a setup hotspot and over-the-air updates.
- **Raspberry Pi cameras.** PiJuice support replaced by PvPi, with Pi 5 support.
- **Operations.** Grafana Cloud logging, branded emails, event notification emails, remote photo and setup-hotspot requests, and performance fixes.

## Upgrade impact

Read this before moving enviroeyes-dev or enviroeyes-prod to `development`.

1. **.NET 10.** The API moved from .NET 8 to .NET 10. The enviroeyes-dev app was created with the `DOTNETCORE:8.0` runtime (`azure-helpers/create-enviroeyes-dev.sh`), so the App Service runtime needs changing to .NET 10. There is no GitHub workflow for the enviroeyes apps in `development` (only timelapse-dev's), so whichever one deploys them needs .NET 10 too.
2. **17 database migrations**, applied in order:
   - `AddDeviceCameraConfig`, `AddDeviceCameraFlip`, `AddDeviceGeoSyncConfig`, `AddDeviceUtcOffset`, `AddDeviceLongExposureConfig` (Aug 2026)
   - `AddDeviceResetSetupApAttempts`, `AddRecordedLocations` (Sep 2026)
   - `AddDeviceConfigCheckInterval` (Nov 2026)
   - `AddDeviceNetworkConfig`, `AddFirmwareOta`, `AddDeviceLastSeenAt`, `AddDeviceAdhocCapture`, `AddDeviceSetupApRequest`, `AddDeviceRequestDeliveredAt`, `AddTeamsAndSites`, `AddTeamInvites`, `AddEventSubscriptions` (Dec 2026)
3. **`AddTeamsAndSites` rewrites the access model, and is a data migration.**
   - It drops the old organisation/project/contract tables.
   - It puts every existing user into one team named **"Venari"**, with Identity admins as Owners, and that team owns every camera.
   - It gives each camera with images its own site, viewpoint and assignment, so the old per-camera view carries over. Retired cameras' sites are archived.
   - On a Zealandia install the team should be renamed (for example to "Zealandia") straight after migrating, and members and roles reviewed.
   - Take a database backup first.
4. **Razor UI removed.** All Razor pages, the Identity UI pages and `wwwroot/lib` (Bootstrap and so on) are gone. Old account links in people's inboxes (`/Identity/Account/...`) redirect to the React equivalents. Bookmarks to other old Razor pages will no longer work.
5. **`release/zookeeper-prod`'s email settings no longer apply.** `WelcomeEmailSubject`/`WelcomeEmailBody`, `ChangeEmailSubject`/`ChangeEmailBody` and the like were read by the Razor pages. Emails now come from a shared branded template configured through the `Email` section (below). Its 3 commits would need reconciling, or dropping, when prod moves to `development`.
6. **New settings.** All are optional, but a Zealandia install should set the email ones.

   | Setting | Purpose |
   |---|---|
   | `Email:ProductName`, `Email:Wordmark`, `Email:Tagline`, `Email:CompanyName`, `Email:WebsiteUrl`, `Email:AccentColour`, `Email:LogoUrl` | Email branding. The defaults are neutral placeholders; Zealandia's values are in `create-enviroeyes-dev.sh` and the README. |
   | `Email:TimeZone` | Time zone for times shown in emails (`Pacific/Auckland`). Defaults to UTC. |
   | `PublicBaseUrl` | Base URL for links in emails (otherwise taken from the request). |
   | `Grafana:Loki:*`, `Grafana:Faro:Url`, `Grafana:Environment` | Grafana Cloud logging. Off unless the Loki token is set. |
   | `InitialAdmin:Email`, `InitialAdmin:Password` | First staff account on an empty database. |

7. **Raspberry Pi cameras.** The Pi scripts changed a lot (PiJuice removed in favour of PvPi, home directory no longer assumed to be `/home/pi`, systemd timer changes, logging via journalctl). Check any Pi cameras on these installs against `install.sh` before updating them.

## Changes by area

### Web app (React)
- **New front end.** A React + TypeScript app (`timelapse.web`), built into `timelapse.api/wwwroot/dist`, replaces the Razor pages.
- **Sites first.** The dashboard lists sites, with viewpoint tabs, camera status (battery, last heard from), camera swaps with assignment history, and a viewpoint map.
- **Image player.** Frames load on demand, with Load then Play, flexible time windows, event markers and a footage-coverage timeline.
- **Telemetry graphs.** Zooming, a full-detail option, smoothed battery percentage, aggregated telemetry for long ranges, and uptime in seconds for short wakes.
- **Events.** Event pages are in React and use the image player.
- **Cameras page.** Active and retired tabs, location history, firmware version, and when each camera was last heard from.
- **Other pages.** Teams, members and invitations; account settings; firmware updates (staff only); device logs viewer; a public `/locate` page that copies a phone's GPS position for the camera setup page.

### Teams, access and accounts
- **Access model.** Team-scoped access throughout the API, with roles Viewer < Member < Admin < Owner. Venari staff see everything.
- **Invitations.** Team invitations go out by email. Accounts are only created by accepting an invite, so there is no open registration.
- **Account pages.** Sign-in, password reset, email confirmation and change of email are React pages backed by `AuthController`/`AccountController`.
- **Sending emails.** Failures are handled and logged rather than crashing the request.

### Emails and notifications
- **Branded emails.** A branded HTML template with a plain-text part, configured per install (see Upgrade impact).
- **Event notifications.** Users subscribe on their Account page, per team, to all events or to events at chosen sites. When an event is recorded, subscribers get an email with its details, up to three photos from the event, and a link to it.

### Camera control from the website
- **Remote requests.** "Request photo now" asks a camera for one photo and a telemetry upload at its next config check. "Open setup hotspot" asks it to open its setup window once. Both can be cancelled while outstanding.
- **Network settings.** A camera's WiFi and uplink settings can be edited on the website or on the camera's setup page, and stay in sync both ways.
- **Firmware updates.** Over-the-air updates: upload firmware, then target cameras individually. Updates can go over WiFi or LTE, and a camera rolls back if it can't reach the API after updating.

### ESP32 camera firmware (new)
- **Hardware.** LilyGo T-SIM7670G-S3 and Waveshare ESP32-S3-SIM7670G boards: camera, SD card, GPS and a SIM7670G LTE modem.
- **Uplinks.**
  - WiFi, with LTE fallback.
  - Batch telemetry upload.
  - Images, logs and crash dumps uploaded to the API.
  - Quick config-only checks between full syncs.
- **Setup.** A setup hotspot and page: WiFi networks, camera location, clock, uplink settings, sync settings and API URL. It opens for 10 minutes and only after a deliberate reset.
- **Scheduling.** Capture on a schedule with sync-only wakes, overnight check-ins aligned to the hour, support mode, and low-battery behaviour.
- **Reliability.**
  - Modem power-down handling, and boot-time cleanup of a modem left on.
  - Clock sessions and retro-dating of images taken before the clock synced.
  - Lower JPEG quality on a retry if a capture fails.
  - A crashed-setup-window limit.
  - Bluetooth advertising is disabled, after crashes.

### Raspberry Pi cameras
- **Power board.** PiJuice replaced by PvPi: watchdog and alarm wake-ups, battery detected by voltage, charge state and solar voltage telemetry.
- **Pi 5.** Support and time zone handling.
- **Install script.** `install.sh` now checks the OS version, removes PiJuice and installs `uhubctl` for USB power control.
- **Other.** SIM7600 4G troubleshooting and power-down, disk space reporting fixed, logging via journalctl.

### API, performance and operations
- **Grafana Cloud.** Logs from the API (Serilog) and the React app (Faro) go to Grafana Cloud, with structured log properties and trace ids on error responses.
- **Performance fixes.**
  - Dashboard timeouts: a viewpoint's nearest image is now found one camera assignment at a time.
  - Device list: picks the latest telemetry per camera in the database.
  - Photo-request polling no longer piles up requests on the server.
- **Endpoints.** API endpoints re-secured; device secret checks for network config and firmware.
- **Fixes.** Event save at a viewpoint; a trailing CRLF on the last multipart field (the WiFi password); React route collisions.

### Docs
- Installer guides (PDF + Markdown): connecting an EnviroCam to an iPhone hotspot, and setting the camera location.
- Notes on ESP-IDF, PlatformIO, the Waveshare and LilyGo boards, and IR circuitry.
