using timelapse.core.models;

namespace timelapse.api.Services;

public class DeviceUpdateResult
{
    public bool Success { get; set; }
    public Dictionary<string, string> Errors { get; } = new();
}

// Single source of truth for applying a device settings/camera-config/location edit.
// Used by both the legacy DeviceEdit Razor page and the PUT /api/Devices/{id} endpoint
// so the two can't drift out of sync with each other.
public class DeviceUpdateService
{
    private readonly FirmwareService _firmwareService;

    public DeviceUpdateService(FirmwareService firmwareService)
    {
        _firmwareService = firmwareService;
    }

    public DeviceUpdateResult ApplyUpdate(Device device, DeviceUpdateRequest request)
    {
        var result = new DeviceUpdateResult();
        var loc = request.Location;

        if (loc != null)
        {
            if (loc.Latitude.HasValue != loc.Longitude.HasValue)
            {
                result.Errors["Location"] = "Latitude and Longitude must both be provided together";
            }
            else if (loc.Latitude.HasValue && string.IsNullOrEmpty(loc.Description))
            {
                result.Errors["Location.Description"] = "Location Description is required";
            }
        }

        var wifiEnabled = request.WifiEnabled ?? device.WifiEnabled;
        var cellularEnabled = request.CellularEnabled ?? device.CellularEnabled;
        var wifiSsid = request.WifiSsid ?? device.WifiSsid ?? "";
        var wifiPassword = request.WifiPassword ?? device.WifiPassword ?? "";
        bool networkChanged = wifiEnabled != device.WifiEnabled || cellularEnabled != device.CellularEnabled
            || wifiSsid != (device.WifiSsid ?? "") || wifiPassword != (device.WifiPassword ?? "");

        if (networkChanged && request.NetworkConfigRevision.HasValue
            && request.NetworkConfigRevision.Value != device.NetworkConfigRevision)
        {
            result.Errors["WifiSsid"] = "The network settings have changed since this page was loaded (probably from the board's setup page). Reload the page and make your change again.";
        }
        else if (networkChanged)
        {
            // Turning both off from here would leave the board unable to ever connect again to be
            // told otherwise - only someone at the board (its setup page) can do that.
            if (!wifiEnabled && !cellularEnabled)
            {
                result.Errors["CellularEnabled"] = "WiFi and cellular can't both be turned off from here - the board would never connect again to pick up a change. Use the board's setup page if you really mean it.";
            }
            // Same limits the board's setup page uses (802.11 SSID, WPA2 passphrase).
            if (wifiSsid.Length > 32)
            {
                result.Errors["WifiSsid"] = "WiFi network name can be at most 32 characters";
            }
            if (wifiPassword.Length > 0 && (wifiPassword.Length < 8 || wifiPassword.Length > 64))
            {
                result.Errors["WifiPassword"] = "WiFi password must be empty (open network) or 8-64 characters";
            }
        }

        // OTA target: null = unchanged, 0 = no update, otherwise a Firmware id. Checked (and
        // applied) alongside the validation above - nothing is saved if anything fails.
        if (request.TargetFirmwareId.HasValue)
        {
            var targetId = request.TargetFirmwareId.Value > 0 ? request.TargetFirmwareId : null;
            var firmwareError = _firmwareService.SetTarget(device, targetId);
            if (firmwareError != null)
            {
                result.Errors["TargetFirmwareId"] = firmwareError;
            }
        }

        if (result.Errors.Count > 0)
        {
            return result;
        }

        if (networkChanged)
        {
            device.WifiEnabled = wifiEnabled;
            device.CellularEnabled = cellularEnabled;
            device.WifiSsid = wifiSsid;
            device.WifiPassword = wifiPassword;
            device.NetworkConfigRevision++;
        }

        device.Name = request.Name;
        device.Description = request.Description;
        device.ShortDescription = request.ShortDescription;
        device.SupportMode = request.SupportMode;
        device.MonitoringMode = request.MonitoringMode;
        device.HibernateMode = request.HibernateMode;
        device.PowerOff = request.PowerOff;
        device.Service = request.Service;
        device.WideAngle = request.WideAngle;
        device.Retired = request.Retired;
        device.SleepDuringNight = request.SleepDuringNight;
        device.DaytimeStartsAtH = request.DaytimeStartsAtH;
        device.DaytimeEndsAtH = request.DaytimeEndsAtH;
        device.UtcOffsetMinutes = request.UtcOffsetMinutes;
        device.CameraIntervalS = request.CameraIntervalS;
        device.ApiUrl = request.ApiUrl;
        device.Hflip = request.Hflip;
        device.Vflip = request.Vflip;
        device.EnableLongExposureAtNight = request.EnableLongExposureAtNight;
        device.LongExposureXclkHz = request.LongExposureXclkHz;
        device.GeoIntervalS = request.GeoIntervalS;
        device.AutoSyncPeriodS = request.AutoSyncPeriodS;
        device.ConfigCheckIntervalS = request.ConfigCheckIntervalS;
        device.ResetSetupApAttempts = request.ResetSetupApAttempts;
        if (request.AllowFirmwareOverCellular.HasValue)
        {
            device.AllowFirmwareOverCellular = request.AllowFirmwareOverCellular.Value;
        }

        if (loc?.Latitude != null && loc.Longitude != null)
        {
            var deviceLocation = device.CurrentLocation;

            if (deviceLocation == null || loc.LocationMoved)
            {
                deviceLocation = new DeviceLocation();
                device.DeviceLocations.Add(deviceLocation);
            }

            deviceLocation.Latitude = loc.Latitude.Value;
            deviceLocation.Longitude = loc.Longitude.Value;
            deviceLocation.Heading = loc.Heading;
            deviceLocation.Pitch = loc.Pitch;
            deviceLocation.HeightMM = loc.HeightMM;
            deviceLocation.Timestamp = DateTime.UtcNow;
            deviceLocation.Description = loc.Description;
        }

        result.Success = true;
        return result;
    }
}
