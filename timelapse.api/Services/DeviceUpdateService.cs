using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.Services;

public class DeviceUpdateResult
{
    public bool Success { get; set; }
    public Dictionary<string, string> Errors { get; } = new();
}

// Applies a device settings/camera-config/network edit (PUT /api/Devices/{id}). Changes are
// tracked on the request's DbContext; the caller saves.
public class DeviceUpdateService
{
    private readonly FirmwareService _firmwareService;
    private readonly AppDbContext _db;

    public DeviceUpdateService(FirmwareService firmwareService, AppDbContext db)
    {
        _firmwareService = firmwareService;
        _db = db;
    }

    public DeviceUpdateResult ApplyUpdate(Device device, DeviceUpdateRequest request)
    {
        var result = new DeviceUpdateResult();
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

        if (request.IrMode != null && !Device.IrModes.Contains(request.IrMode))
        {
            result.Errors["IrMode"] = "Infrared must be one of: " + string.Join(", ", Device.IrModes);
        }
        if (request.IrFilterDirection != null && !Device.IrFilterDirections.Contains(request.IrFilterDirection))
        {
            result.Errors["IrFilterDirection"] = "Filter direction must be one of: " + string.Join(", ", Device.IrFilterDirections);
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
        var retiring = request.Retired && !device.Retired;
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
        device.IrMode = request.IrMode ?? device.IrMode;
        device.IrFilterDirection = request.IrFilterDirection ?? device.IrFilterDirection;
        device.IrColour = request.IrColour ?? device.IrColour;
        device.GeoIntervalS = request.GeoIntervalS;
        device.AutoSyncPeriodS = request.AutoSyncPeriodS;
        device.ConfigCheckIntervalS = request.ConfigCheckIntervalS;
        device.ResetSetupApAttempts = request.ResetSetupApAttempts;
        if (request.AllowFirmwareOverCellular.HasValue)
        {
            device.AllowFirmwareOverCellular = request.AllowFirmwareOverCellular.Value;
        }

        // A retired camera is off whatever site it was on, from now - otherwise the site would go
        // on showing it as the current camera (and it would vanish from every camera list).
        if (retiring && result.Errors.Count == 0)
        {
            var now = DateTime.UtcNow;
            foreach (var open in _db.CameraAssignments.Where(a => a.DeviceId == device.Id && a.EndTime == null && a.StartTime < now))
            {
                open.EndTime = now;
                open.EndReason = "Camera retired";
            }
        }

        result.Success = true;
        return result;
    }
}
