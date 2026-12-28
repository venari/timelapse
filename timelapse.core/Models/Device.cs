using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using timelapse.core.Helpers;

namespace timelapse.core.models;

public class Device
{
    public int Id {get; set;}
    [Required]
    public string SerialNumber {get; set;}
    [Required]
    public string Name {get; set;}
    public string ShortDescription {get; set;}
    public string Description {get; set;}

    public bool SupportMode {get; set;} = false;
    public bool MonitoringMode {get; set;} = false;
    public bool Retired {get; set;} = false;
    public bool HibernateMode {get; set;} = false;
    public bool PowerOff {get; set;} = false;
    public bool Service {get; set;} = false;
    public bool WideAngle {get; set;} = false;

    // ESP32 camera config, pushed to the device over the Device object nested in every
    // Image/Telemetry POST response (see ImageController/TelemetryController) - the same
    // mechanism SupportMode etc. above already use. The ESP32 caches these on its SD card
    // and re-applies them each boot, so a change here takes effect next time it phones home.
    public bool SleepDuringNight {get; set;} = false;
    public int DaytimeStartsAtH {get; set;} = 7;
    public int DaytimeEndsAtH {get; set;} = 17;

    // Fixed offset from UTC, in minutes, the ESP32 uses to interpret DaytimeStartsAtH/
    // DaytimeEndsAtH as local wall-clock time (they're a working-day schedule, not sunlight -
    // camera exposure switching is worked out on-device from sunrise/sunset instead, see
    // isNightForExposure() in the .ino). Not a real timezone/DST lookup - just a plain offset -
    // so daylight saving currently means updating this by hand twice a year (NZST +720 / NZDT
    // +780). Defaults to NZST since that's every device deployed so far.
    public int UtcOffsetMinutes {get; set;} = 720;

    public int CameraIntervalS {get; set;} = 300;
    public bool Hflip {get; set;} = false;
    public bool Vflip {get; set;} = false;

    // Whether the ESP32 switches the camera to a slower-clock, fixed-exposure setup at night
    // (isNightForExposure() in the .ino, based on real sunrise/sunset - see UtcOffsetMinutes'
    // comment above for why that's a separate thing from DaytimeStartsAtH/DaytimeEndsAtH).
    // LongExposureXclkHz is the pixel clock (Hz) used while it's active - lower gives a longer
    // max exposure but hasn't been characterised against every OV5640 unit's PLL tolerance yet
    // (see setupCameraNightExposure()'s comment in the .ino).
    public bool EnableLongExposureAtNight {get; set;} = true;
    public int LongExposureXclkHz {get; set;} = 8000000;

    // Infrared night photos, for boards fitted with the IR-cut filter + IR LED board (see
    // esp32/envirocam/ir-driver-stripboard.md); boards without one ignore both.
    // IrMode: "auto" (lit at night), "off", or "night" (always - for testing in daylight).
    // IrFilterDirection: which way round the filter's coil is wired. "auto" leaves it to the board,
    // which measures it on its first night photo after a restart and corrects itself; "normal" or
    // "reversed" fixes it, for a scene the board can't measure (nothing in range of the LEDs).
    public static readonly string[] IrModes = { "auto", "off", "night" };
    public static readonly string[] IrFilterDirections = { "auto", "normal", "reversed" };
    public string IrMode {get; set;} = "auto";
    public string IrFilterDirection {get; set;} = "auto";
    // Leave IR photos in (false) colour instead of making them greyscale.
    public bool IrColour {get; set;} = false;
    // What the board reports about its IR board, in the X-IR-Status header: whether one is fitted
    // (null = not reported, i.e. older firmware), and a line on its wiring and last check. Not sent
    // back to the board.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? IrBoardFitted {get; set;}
    [System.Text.Json.Serialization.JsonIgnore]
    public string? IrStatus {get; set;}

    // How often (in seconds) the device checks GPS position (see updateGeoLocationIfDue() in
    // the .ino) and how often it reconnects to WiFi to sync its clock and upload its backlog
    // (see the needsSync check in setup()) - both pushed down the same way as CameraIntervalS
    // above. GeoIntervalS 0 (the default) means the device never powers its GPS up for routine
    // position checks - the installer sets the position from the setup AP page instead.
    public int GeoIntervalS {get; set;} = 0;
    public int AutoSyncPeriodS {get; set;} = 300;
    // How often the ESP32 just asks for its config (GET api/Devices/Config) between full syncs -
    // so config changes land quickly without pushing telemetry/images every time. 0 = off.
    public int ConfigCheckIntervalS {get; set;} = 0;

    // One-shot trigger, pushed down the same way as the fields above: set this true to clear the
    // ESP32's SD-tracked setup-AP attempt budget (SETUP_AP_ATTEMPTS_FILE in the .ino), letting a
    // technician re-enter setup-AP mode on an already-deployed board without pulling its SD card
    // by hand. The device clears its own copy back to false as soon as it acts on it, so this
    // field only needs to go true -> false -> true again here to fire a second time.
    public bool ResetSetupApAttempts {get; set;} = false;

    // Deliberately blank, not defaulted to a real URL: the ESP32 only overwrites its local
    // apiUrl when this is non-empty (see applyConfigFields in the .ino). A real default here
    // would mean every device - including ones seeded via SD card to point at a different
    // environment - gets redirected back to whatever URL this says the first time it uploads,
    // since a freshly-created Device row would otherwise already have an opinion. Leaving it
    // blank means the API stays silent on this field until someone deliberately sets it here.
    public string ApiUrl {get; set;} = "";

    // Board uplinks and WiFi network ("network config"). Unlike everything above, these can also
    // be changed on the board itself (its setup-AP page), so they sync both ways:
    // - An edit here (DeviceUpdateService) bumps NetworkConfigRevision. The board sees a revision
    //   newer than the one it last applied in its normal config responses, and fetches the values
    //   from GET api/Devices/NetworkConfig.
    // - An edit on the board is pushed to POST api/Devices/NetworkConfig and replaces whatever is
    //   here, even if this side changed too (the board wins: whoever is standing at it knows what
    //   actually works there). That also bumps the revision, which goes back to the board.
    // WifiSsid "" means the board uses the network compiled into its firmware.
    public bool WifiEnabled {get; set;} = true;
    public bool CellularEnabled {get; set;} = true;
    public string WifiSsid {get; set;} = "";
    // Never serialised: every Image/Telemetry/Config response nests this whole Device object, and
    // those endpoints are anonymous, keyed only by the serial number the board broadcasts in its
    // setup network name. The board gets it from NetworkConfig, which checks DeviceSecretHash.
    [System.Text.Json.Serialization.JsonIgnore]
    public string WifiPassword {get; set;} = "";
    public int NetworkConfigRevision {get; set;} = 0;
    // SHA-256 (hex) of a random secret the board generates and keeps in its own flash. Set the
    // first time the board calls NetworkConfig (trust on first use); required from then on. Clear
    // it (set to NULL in the database) to let a replacement board for this serial register again.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? DeviceSecretHash {get; set;}

    // Over-the-air firmware update. Set TargetFirmwareId (from the device edit page) and the board
    // downloads that image the next time it connects, if it isn't already running it - see
    // FirmwareController and otaUpdateIfDue() in the .ino. The version/size/hash are copied here
    // when the target is set, rather than read through the Firmware row, so they ride along in the
    // Device object every Image/Telemetry/Config response already nests without needing an Include.
    // Null/empty = no update wanted; the board stays on whatever it runs.
    public int? TargetFirmwareId {get; set;}
    [System.Text.Json.Serialization.JsonIgnore]
    public Firmware? TargetFirmware {get; set;}
    public string TargetFirmwareVersion {get; set;} = "";
    public long TargetFirmwareSize {get; set;}
    public string TargetFirmwareSha256 {get; set;} = "";
    // Whether the board may download an update over LTE (about 1.2 MB). Over WiFi it always may.
    public bool AllowFirmwareOverCellular {get; set;} = true;

    // What the board says it's running - from the X-Firmware-Version/X-Firmware-Board headers on
    // its API requests. Not sent back to the board.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? FirmwareVersion {get; set;}
    [System.Text.Json.Serialization.JsonIgnore]
    public string? FirmwareBoard {get; set;}
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? FirmwareReportedAt {get; set;}
    // Last update outcome the board reported (installed, rolled back, download failed, ...).
    [System.Text.Json.Serialization.JsonIgnore]
    public string? FirmwareUpdateStatus {get; set;}
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? FirmwareUpdateStatusAt {get; set;}

    // Heartbeat: when the board last reached the API (config check, telemetry or image upload),
    // UTC. Unlike the latest telemetry's timestamp, this is when it arrived, not when it was
    // recorded - a board clearing a backlog sends old readings. Set by DeviceContactHelper.
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? LastSeenAt {get; set;}

    // Ad-hoc capture: a one-off "take a photo and upload it, with telemetry, now" request from the
    // website (POST api/Devices/{id}/AdhocCapture), instead of turning the photo/sync intervals
    // down and back up. Both ride along in every config response, so the board picks the request
    // up at its next config check (or full sync). AdhocCaptureRequestedAt is non-null while a
    // request is outstanding (UTC, when it was made). The board sends AdhocCaptureRequestId back
    // with the image it took for it (ImagePostModel.AdhocRequestId), which clears the request - the
    // id stops a late upload for an old request clearing a newer one.
    public int AdhocCaptureRequestId {get; set;} = 0;
    public DateTime? AdhocCaptureRequestedAt {get; set;}
    // When the outstanding request first went out to the board in a config-bearing response
    // (UTC) - i.e. the board has it, barring that response being lost on the way. Null until
    // then; cleared by each new request. Set by DeviceContactHelper. Not sent to the board.
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? AdhocCaptureDeliveredAt {get; set;}

    // Remote setup-AP window: a one-off request from the website (POST api/Devices/{id}/SetupAp)
    // for the board to open its setup hotspot + page (runSetupApWindow() in the firmware) on its
    // next wake, so an installer on site can re-point it without opening the housing. Same shape
    // as the ad-hoc capture fields above: rides along in every config response, RequestedAt is
    // non-null while outstanding, and the id stops a late acknowledgement clearing a newer request.
    // The board acknowledges once the window has closed (GET api/Devices/Config's setupApDone).
    public int SetupApRequestId {get; set;} = 0;
    public DateTime? SetupApRequestedAt {get; set;}
    // Same as AdhocCaptureDeliveredAt. The window opens on the board's wake after this.
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? SetupApDeliveredAt {get; set;}
    // What the board reported for the last request ("Opened", or why it didn't), and when that
    // arrived (UTC) - roughly when the window closed. Not sent to the board.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? SetupApLastResult {get; set;}
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? SetupApLastResultAt {get; set;}

    // Privacy mask drawn by the camera's owner team: polygons painted out of every photo this
    // camera uploads, wherever it is (combined with its viewpoint's mask - see PrivacyMask in
    // timelapse.api). Burnt in at upload, so it never reaches the board and editing it only
    // affects photos uploaded afterwards. JSON [[[x,y],...],...], x/y as fractions of the image
    // width/height; null = none. Not sent to the board (it would only cost bytes on cellular).
    [System.Text.Json.Serialization.JsonIgnore]
    public string? PrivacyMask {get; set;}

    [System.Text.Json.Serialization.JsonIgnore]
    public List<Telemetry> Telemetries {get;} = new List<Telemetry>();

    [System.Text.Json.Serialization.JsonIgnore]
    public List<Image> Images {get;} = new List<Image>();

    [System.Text.Json.Serialization.JsonIgnore]
    public List<Event> Events {get;} = new List<Event>();

    private Telemetry? latestTelemetry = null;
    [System.Text.Json.Serialization.JsonIgnore]
    public Telemetry? LatestTelemetry {
        get{
            if(latestTelemetry == null){
                latestTelemetry = Telemetries.OrderByDescending(t => t.Timestamp).FirstOrDefault();

                // ESP32S3 voltage to percentage hack
                if(latestTelemetry!=null && latestTelemetry.BatteryPercent == 0 && latestTelemetry.BatteryVoltage > 0){
                    latestTelemetry.BatteryPercent = VoltageToPercentageHelper.VoltageToPercentage(latestTelemetry.BatteryVoltage.Value/1000.0);
                }
            }
            return latestTelemetry;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? LatestTelemetryTimestamp {
        get{
            if(latestTelemetry == null){
                latestTelemetry = Telemetries.OrderByDescending(t => t.Timestamp).FirstOrDefault();
            }
            if(latestTelemetry!=null){
                return latestTelemetry.Timestamp;
            } else {
                return null;
            }
        }
    }

    // [System.Text.Json.Serialization.JsonIgnore]
    // public string HumanizedLatestTelemetryAge {
    //     get{
    //         var latestTelemetry = Telemetries.OrderByDescending(t => t.Timestamp).FirstOrDefault();
    //         if(latestTelemetry!=null){
    //             return $"{(DateTime.UtcNow - latestTelemetry.Timestamp).Humanize()} ago";
    //         }
    //         return "Missing";
    //     }
    // }

    // public string Last24HoursBatteryAsText{
    //     get{
    //         var last24HoursBatteryAsText = "";
    //         // Telemetries.Where(t =>t.Timestamp.Date >= DateTime.UtcNow.AddDays(-1).Date).ToList().ForEach(t => last24HoursBatteryAsText += $"{t.BatteryPercent},");
    //         // var latest24HoursAsArray = Telemetries.Where(t =>t.Timestamp.Date >= DateTime.UtcNow.AddDays(-1).Date).Select(t => new {x = new DateTime(t.Timestamp.ToUniversalTime().Ticks), y = t.BatteryPercent});
    //         // var latest24HoursAsArray = Telemetries.Where(t =>t.Timestamp.Date >= DateTime.UtcNow.AddDays(-1).Date).Select(t => new {x = t.Timestamp, y = t.BatteryPercent});

    //         // last24HoursBatteryAsText = System.Text.Json.JsonSerializer.Serialize(latest24HoursAsArray, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            
    //         last24HoursBatteryAsText = "[";
    //         foreach(var telemetry in Telemetries.Where(t =>t.Timestamp.Date >= DateTime.UtcNow.AddDays(-1).Date)){
    //             last24HoursBatteryAsText += $"{{ x: '{telemetry.Timestamp.ToUniversalTime().ToString("o")}', y: {telemetry.BatteryPercent} }},";
    //         }
    //         last24HoursBatteryAsText = last24HoursBatteryAsText.TrimEnd(',');
    //         last24HoursBatteryAsText += "]";

    //         return last24HoursBatteryAsText;
    //         }
    // }

    [System.Text.Json.Serialization.JsonIgnore]
    public Image? LatestImage {
        get{
            var latestImage = Images.OrderByDescending(i => i.Timestamp).FirstOrDefault();
            return latestImage;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? LatestImageTimestamp {
        get{
            var latestImage = Images.OrderByDescending(i => i.Timestamp).FirstOrDefault();
            if(latestImage!=null){
                return latestImage.Timestamp;
            } else {
                return null;
            }
        }
    }

    // [System.Text.Json.Serialization.JsonIgnore]
    // public string HumanizedLatestImageAge {
    //     get{
    //         var latestImage = Images.OrderByDescending(i => i.Timestamp).FirstOrDefault();
    //         if(latestImage!=null){
    //             return $"{(DateTime.UtcNow - latestImage.Timestamp).Humanize()} ago";
    //         }
    //         return "Missing";
    //     }
    // }
    
    // The team that owns this camera - sees its config, telemetry, logs and all its images. Null =
    // not yet given to a team (e.g. a new board that just registered); only Venari staff see it.
    // Which site it's on (if any) is CameraAssignments, which can be another team's site.
    [System.Text.Json.Serialization.JsonIgnore]
    public int? OwnerTeamId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Team? OwnerTeam { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public List<CameraAssignment> CameraAssignments { get; } = new List<CameraAssignment>();

    // Old hand-entered positions (device_location). No longer written or shown - a camera's
    // position now belongs to the Viewpoint it's assigned to (the latest of these was copied there
    // by the AddTeamsAndSites migration). Kept for its history only.
    [System.Text.Json.Serialization.JsonIgnore]
    public List<DeviceLocation> DeviceLocations { get; } = new List<DeviceLocation>();

    // Raw GPS fixes reported over time - see RecordedLocation's comment. Not serialised:
    // fetched via the dedicated GET /api/Devices/{id}/RecordedLocations
    // endpoint (bounded by a days window) rather than inflating every Device payload.
    [System.Text.Json.Serialization.JsonIgnore]
    public List<RecordedLocation> RecordedLocations { get; } = new List<RecordedLocation>();
}

