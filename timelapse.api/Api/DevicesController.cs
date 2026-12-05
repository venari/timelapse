using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using timelapse.api.Helpers;
using timelapse.api.Services;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class DevicesController{

        public DevicesController(AppDbContext appDbContext, ILogger<DevicesController> logger, DeviceUpdateService deviceUpdateService){
            _appDbContext = appDbContext;
            _logger = logger;
            _deviceUpdateService = deviceUpdateService;
        }

        private AppDbContext _appDbContext;
        private ILogger _logger;
        private DeviceUpdateService _deviceUpdateService;

        [HttpGet]
        public ActionResult<IEnumerable<object>> GetDevices(){
            _logger.LogInformation("Get all devices");
            var devices = _appDbContext.Devices
                .Where(d => !d.Retired)
                .ToList();
            var deviceIds = devices.Select(d => d.Id).ToList();

            // Only look at recent telemetry (last 7 days) to avoid loading too much data
            var recentCutoff = DateTime.UtcNow.AddDays(-7);

            // Get latest telemetry per device (only from last 7 days)
            var latestTelemetries = _appDbContext.Telemetry
                .Where(t => deviceIds.Contains(t.DeviceId) && t.Timestamp >= recentCutoff)
                .ToList()
                .GroupBy(t => t.DeviceId)
                .Select(g => g.OrderByDescending(t => t.Timestamp).First())
                .ToDictionary(t => t.DeviceId);

            // Get latest image per device (only from last 7 days)
            var latestImages = _appDbContext.Images
                .Where(i => deviceIds.Contains(i.DeviceId) && i.Timestamp >= recentCutoff)
                .ToList()
                .GroupBy(i => i.DeviceId)
                .Select(g => g.OrderByDescending(i => i.Timestamp).First())
                .ToDictionary(i => i.DeviceId);

            // Build result
            var result = devices.Select(d => new {
                d.Id,
                d.SerialNumber,
                d.Name,
                d.ShortDescription,
                d.Description,
                d.SupportMode,
                d.MonitoringMode,
                d.Retired,
                d.HibernateMode,
                d.PowerOff,
                d.Service,
                d.WideAngle,
                d.LastSeenAt,
                d.AdhocCaptureRequestId,
                d.AdhocCaptureRequestedAt,
                d.AdhocCaptureDeliveredAt,
                d.SetupApRequestId,
                d.SetupApRequestedAt,
                d.SetupApDeliveredAt,
                d.SetupApLastResult,
                d.SetupApLastResultAt,
                LatestTelemetry = latestTelemetries.ContainsKey(d.Id) ? latestTelemetries[d.Id] : null,
                LatestImage = latestImages.ContainsKey(d.Id) ? latestImages[d.Id] : null,
                DeviceLocations = new List<DeviceLocation>()
            }).ToList();

            return result;
        }

        [HttpGet("{id}")]
        public ActionResult<object> GetDevice(int id){
            _logger.LogInformation($"Get device {id}");
            var device = _appDbContext.Devices.FirstOrDefault(d => d.Id == id);
            
            if (device == null){
                return new NotFoundResult();
            }

            // Get latest telemetry for this device
            var latestTelemetry = _appDbContext.Telemetry
                .Where(t => t.DeviceId == id)
                .OrderByDescending(t => t.Timestamp)
                .FirstOrDefault();

            // Get latest image for this device
            var latestImage = _appDbContext.Images
                .Where(i => i.DeviceId == id)
                .OrderByDescending(i => i.Timestamp)
                .FirstOrDefault();

            // Get device locations
            var deviceLocations = _appDbContext.Set<DeviceLocation>()
                .Where(dl => dl.DeviceId == id)
                .ToList();
            
            var result = new {
                device.Id,
                device.SerialNumber,
                device.Name,
                device.ShortDescription,
                device.Description,
                device.SupportMode,
                device.MonitoringMode,
                device.Retired,
                device.HibernateMode,
                device.PowerOff,
                device.Service,
                device.WideAngle,
                device.SleepDuringNight,
                device.DaytimeStartsAtH,
                device.DaytimeEndsAtH,
                device.UtcOffsetMinutes,
                device.CameraIntervalS,
                device.ApiUrl,
                device.Hflip,
                device.Vflip,
                device.EnableLongExposureAtNight,
                device.LongExposureXclkHz,
                device.GeoIntervalS,
                device.AutoSyncPeriodS,
                device.ConfigCheckIntervalS,
                device.ResetSetupApAttempts,
                // Network config - see Device.WifiEnabled. The password is included here (this
                // endpoint needs a login) so the edit page can show it.
                device.WifiEnabled,
                device.CellularEnabled,
                device.WifiSsid,
                device.WifiPassword,
                device.NetworkConfigRevision,
                // Over-the-air updates - see Device.TargetFirmwareId. The Firmware* report fields
                // are JsonIgnore'd on the entity (kept out of the board's config), so listed here.
                device.TargetFirmwareId,
                device.TargetFirmwareVersion,
                device.AllowFirmwareOverCellular,
                device.FirmwareVersion,
                device.FirmwareBoard,
                device.FirmwareReportedAt,
                device.FirmwareUpdateStatus,
                device.FirmwareUpdateStatusAt,
                device.LastSeenAt,
                device.AdhocCaptureRequestId,
                device.AdhocCaptureRequestedAt,
                device.AdhocCaptureDeliveredAt,
                device.SetupApRequestId,
                device.SetupApRequestedAt,
                device.SetupApDeliveredAt,
                device.SetupApLastResult,
                device.SetupApLastResultAt,
                LatestTelemetry = latestTelemetry,
                LatestImage = latestImage,
                DeviceLocations = deviceLocations
            };

            return result;
        }

        // Raw GPS fixes (see RecordedLocation) for the last `days` days, newest first - the
        // DeviceEdit page's "recent recorded locations" list, which a technician can promote into
        // a proper DeviceLocation via PUT above. Not nested inside GetDevice() since it's a
        // separate, time-bounded query rather than part of the device's own state.
        [HttpGet("{id}/RecordedLocations")]
        public ActionResult<IEnumerable<RecordedLocation>> GetRecordedLocations(int id, [FromQuery] int days = 3){
            _logger.LogInformation($"Get recorded locations for device {id}, last {days} days");

            var cutoff = DateTime.UtcNow.AddDays(-days);

            var recordedLocations = _appDbContext.RecordedLocations
                .Where(r => r.DeviceId == id && r.Timestamp >= cutoff)
                .OrderByDescending(r => r.Timestamp)
                .ToList();

            return recordedLocations;
        }

        // This class doesn't inherit ControllerBase (matches ImageController's style
        // elsewhere in this file), so no NotFound()/Ok()/ModelState helpers are
        // available here - results are constructed explicitly instead.
        [HttpPut("{id}")]
        public async Task<ActionResult<object>> UpdateDevice(int id, [FromBody] DeviceUpdateRequest request){
            _logger.LogInformation($"Update device {id}");

            var device = _appDbContext.Devices
                .Include(d => d.DeviceLocations)
                .FirstOrDefault(d => d.Id == id);

            if(device == null){
                return new NotFoundResult();
            }

            var result = _deviceUpdateService.ApplyUpdate(device, request);

            if(!result.Success){
                return new BadRequestObjectResult(result.Errors);
            }

            await _appDbContext.SaveChangesAsync();

            return GetDevice(id);
        }

        // Ad-hoc capture - see Device.AdhocCaptureRequestId. POST asks the board for one photo plus
        // a telemetry upload at its next config check (or sync); asking again while one is still
        // outstanding just replaces it. DELETE withdraws an outstanding request.
        [HttpPost("{id}/AdhocCapture")]
        public ActionResult<object> RequestAdhocCapture(int id){
            var device = _appDbContext.Devices.FirstOrDefault(d => d.Id == id);
            if(device == null){
                return new NotFoundResult();
            }
            device.AdhocCaptureRequestId++;
            device.AdhocCaptureRequestedAt = DateTime.UtcNow;
            device.AdhocCaptureDeliveredAt = null;
            _appDbContext.SaveChanges();
            _logger.LogInformation($"Ad-hoc capture request {device.AdhocCaptureRequestId} for device {id}");
            return AdhocCaptureResult(device);
        }

        [HttpDelete("{id}/AdhocCapture")]
        public ActionResult<object> CancelAdhocCapture(int id){
            var device = _appDbContext.Devices.FirstOrDefault(d => d.Id == id);
            if(device == null){
                return new NotFoundResult();
            }
            if(device.AdhocCaptureRequestedAt != null){
                device.AdhocCaptureRequestedAt = null;
                _appDbContext.SaveChanges();
                _logger.LogInformation($"Ad-hoc capture request {device.AdhocCaptureRequestId} for device {id} cancelled");
            }
            return AdhocCaptureResult(device);
        }

        private static object AdhocCaptureResult(Device device) => new {
            device.AdhocCaptureRequestId,
            device.AdhocCaptureRequestedAt,
            device.AdhocCaptureDeliveredAt
        };

        // Remote setup-AP window - see Device.SetupApRequestId. POST asks the board to open its
        // setup hotspot on its next wake; asking again while one is outstanding replaces it.
        // DELETE withdraws an outstanding request (not a window that's already open).
        [HttpPost("{id}/SetupAp")]
        public ActionResult<object> RequestSetupAp(int id){
            var device = _appDbContext.Devices.FirstOrDefault(d => d.Id == id);
            if(device == null){
                return new NotFoundResult();
            }
            device.SetupApRequestId++;
            device.SetupApRequestedAt = DateTime.UtcNow;
            device.SetupApDeliveredAt = null;
            _appDbContext.SaveChanges();
            _logger.LogInformation($"Setup AP request {device.SetupApRequestId} for device {id}");
            return SetupApResult(device);
        }

        [HttpDelete("{id}/SetupAp")]
        public ActionResult<object> CancelSetupAp(int id){
            var device = _appDbContext.Devices.FirstOrDefault(d => d.Id == id);
            if(device == null){
                return new NotFoundResult();
            }
            if(device.SetupApRequestedAt != null){
                device.SetupApRequestedAt = null;
                _appDbContext.SaveChanges();
                _logger.LogInformation($"Setup AP request {device.SetupApRequestId} for device {id} cancelled");
            }
            return SetupApResult(device);
        }

        private static object SetupApResult(Device device) => new {
            device.SetupApRequestId,
            device.SetupApRequestedAt,
            device.SetupApDeliveredAt,
            device.SetupApLastResult,
            device.SetupApLastResultAt
        };

        // The ESP32's config-only check (DeviceConfig::configCheckIntervalS in the firmware) -
        // between full syncs it asks for just its config here instead of pushing telemetry to get
        // it back. Same {"device": ...} shape as the Telemetry/Image responses, so the firmware
        // applies it the same way. Anonymous like those endpoints: devices are identified by
        // serial number, not a login.
        // setupApDone/setupApOpened: the board acknowledging a remote setup-AP request (see
        // Device.SetupApRequestId) once its window has closed, and whether it actually opened.
        [AllowAnonymous]
        [HttpGet("Config")]
        public ActionResult<object> GetConfig([FromQuery] string serialNumber,
                [FromQuery] int? setupApDone, [FromQuery] bool? setupApOpened,
                [FromHeader(Name = FirmwareReportHelper.VersionHeader)] string? firmwareVersion,
                [FromHeader(Name = FirmwareReportHelper.BoardHeader)] string? firmwareBoard){
            Device? device = _appDbContext.Devices.FirstOrDefault(d => d.SerialNumber == serialNumber);
            if(device == null){
                if(!string.IsNullOrEmpty(serialNumber) && !_appDbContext.UnregisteredDevices.Any(d => d.SerialNumber == serialNumber)){
                    _appDbContext.UnregisteredDevices.Add(new UnregisteredDevice(){ SerialNumber = serialNumber });
                    _appDbContext.SaveChanges();
                }
                return new NotFoundResult();
            }
            // Also the board's heartbeat - see Device.LastSeenAt.
            DeviceContactHelper.Record(device, firmwareVersion, firmwareBoard);
            if(setupApDone.HasValue && setupApDone.Value == device.SetupApRequestId){
                device.SetupApLastResult = setupApOpened == true ? "Opened" : "Not opened - see the device log";
                device.SetupApLastResultAt = DateTime.UtcNow;
                device.SetupApRequestedAt = null;
                _logger.LogInformation($"Device {device.Id} setup AP request {setupApDone}: {device.SetupApLastResult}");
            }
            _appDbContext.SaveChanges();
            return new { device };
        }

        // The board's half of the two-way network config sync - see Device.WifiEnabled. Both need
        // the board's secret in the X-Device-Secret header: the first secret presented for a
        // serial number is remembered (its hash), and from then on only that board gets through.
        const string DeviceSecretHeader = DeviceSecretHelper.Header;

        [AllowAnonymous]
        [HttpGet("NetworkConfig")]
        public ActionResult<object> GetNetworkConfig([FromQuery] string serialNumber,
                [FromHeader(Name = DeviceSecretHeader)] string? deviceSecret){
            Device? device = _appDbContext.Devices.FirstOrDefault(d => d.SerialNumber == serialNumber);
            if(device == null){
                return new NotFoundResult();
            }
            var denied = CheckDeviceSecret(device, deviceSecret);
            if(denied != null){
                return denied;
            }
            _appDbContext.SaveChanges();   // in case the secret was just registered
            return NetworkConfigResult(device);
        }

        // A change made on the board's setup page. The board wins - this replaces whatever is
        // stored even if it was edited here since (see Device.WifiEnabled for why), and isn't
        // held to the both-off rule DeviceUpdateService applies to edits from the website: it's
        // a report of how the board is actually set up.
        [AllowAnonymous]
        [HttpPost("NetworkConfig")]
        public ActionResult<object> PostNetworkConfig([FromForm] NetworkConfigPostModel model,
                [FromHeader(Name = DeviceSecretHeader)] string? deviceSecret){
            Device? device = _appDbContext.Devices.FirstOrDefault(d => d.SerialNumber == model.SerialNumber);
            if(device == null){
                return new NotFoundResult();
            }
            var denied = CheckDeviceSecret(device, deviceSecret);
            if(denied != null){
                return denied;
            }
            device.WifiEnabled = model.WifiEnabled;
            device.CellularEnabled = model.CellularEnabled;
            // CR/LF stripped: board firmware before 2026-12-02 sent its last multipart field (the
            // password) with a stray trailing "\r\n". Never valid in an SSID or WPA passphrase.
            device.WifiSsid = StripCrLf(model.WifiSsid);
            device.WifiPassword = StripCrLf(model.WifiPassword);
            device.NetworkConfigRevision++;
            _appDbContext.SaveChanges();
            _logger.LogInformation($"Device {device.Id} pushed network config, now revision {device.NetworkConfigRevision}");
            return NetworkConfigResult(device);
        }

        private static string StripCrLf(string? value) => (value ?? "").Replace("\r", "").Replace("\n", "");

        private static object NetworkConfigResult(Device device) => new {
            device.WifiEnabled,
            device.CellularEnabled,
            // Stripped on the way out too, for rows stored before the push handler did it.
            WifiSsid = StripCrLf(device.WifiSsid),
            WifiPassword = StripCrLf(device.WifiPassword),
            device.NetworkConfigRevision
        };

        private ActionResult? CheckDeviceSecret(Device device, string? deviceSecret) =>
            DeviceSecretHelper.Check(device, deviceSecret, _logger, "NetworkConfig");

        [HttpGet("UnregisteredDevices")]
        public ActionResult<IEnumerable<UnregisteredDevice>> GetUnregisteredDecices(){
            _logger.LogInformation("Get unregistered devices");
            return _appDbContext.UnregisteredDevices.ToList();
        }

        [HttpPost]
        public ActionResult<Device> Post([FromForm] DevicePostModel model){
            _logger.LogInformation("Add device");
            
            Device device = new Device(){
                Name = model.Name,
                SerialNumber = model.SerialNumber,
                ShortDescription = model.ShortDescription,
                Description = model.Description
            };
            
            _appDbContext.Devices.Add(device);
            _appDbContext.SaveChanges();
            return device;
        }
    }
}
