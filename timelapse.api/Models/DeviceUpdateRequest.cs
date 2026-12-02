using System.ComponentModel.DataAnnotations;

namespace timelapse.api{

    public class DeviceUpdateRequest
    {
        [Required]
        public string Name {get; set;}
        public string? Description {get; set;}
        public string? ShortDescription {get; set;}

        public bool SupportMode {get; set;}
        public bool MonitoringMode {get; set;}
        public bool HibernateMode {get; set;}
        public bool PowerOff {get; set;}
        public bool Service {get; set;}
        public bool WideAngle {get; set;}
        public bool Retired {get; set;}

        public bool SleepDuringNight {get; set;}
        public int DaytimeStartsAtH {get; set;}
        public int DaytimeEndsAtH {get; set;}
        public int UtcOffsetMinutes {get; set;}
        public int CameraIntervalS {get; set;}
        public string ApiUrl {get; set;} = "";
        public bool Hflip {get; set;}
        public bool Vflip {get; set;}
        public bool EnableLongExposureAtNight {get; set;}
        public int LongExposureXclkHz {get; set;}
        public int GeoIntervalS {get; set;}
        public int AutoSyncPeriodS {get; set;}
        public int ConfigCheckIntervalS {get; set;}
        public bool ResetSetupApAttempts {get; set;}

        // Network config - see Device.WifiEnabled. Null leaves that field unchanged (an older
        // client that doesn't send them can't wipe the WiFi settings).
        public bool? WifiEnabled {get; set;}
        public bool? CellularEnabled {get; set;}
        public string? WifiSsid {get; set;}
        public string? WifiPassword {get; set;}
        // The NetworkConfigRevision the form was loaded at - if the board has pushed a change
        // since, saving different network values is refused rather than silently undoing it.
        public int? NetworkConfigRevision {get; set;}

        // See Device.AllowFirmwareOverCellular. Null leaves it unchanged.
        public bool? AllowFirmwareOverCellular {get; set;}
        // Over-the-air update target: null leaves it unchanged, 0 clears it (no update), any other
        // value is a Firmware id - see FirmwareService.SetTarget.
        public int? TargetFirmwareId {get; set;}

        public DeviceLocationUpdateRequest? Location {get; set;}
    }

    public class DeviceLocationUpdateRequest
    {
        public bool LocationMoved {get; set;}
        public string? Description {get; set;}
        public double? Latitude {get; set;}
        public double? Longitude {get; set;}
        public int? Heading {get; set;}
        public int? Pitch {get; set;}
        public int? HeightMM {get; set;}
    }
}
