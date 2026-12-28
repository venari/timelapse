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

        public DevicesController(AppDbContext appDbContext, ILogger<DevicesController> logger, DeviceUpdateService deviceUpdateService, AccessService access){
            _appDbContext = appDbContext;
            _logger = logger;
            _deviceUpdateService = deviceUpdateService;
            _access = access;
        }

        private AccessService _access;

        private AppDbContext _appDbContext;
        private ILogger _logger;
        private DeviceUpdateService _deviceUpdateService;

        // Retired cameras are left out unless asked for (the Cameras page's "Retired" tab). Still
        // scoped: only cameras the user could open by id anyway.
        [HttpGet]
        // Async with the request's cancellation token: the dashboard polls this, and a browser that
        // gives up on a slow call shouldn't leave the query running (and holding a connection).
        public async Task<ActionResult<IEnumerable<object>>> GetDevices([FromQuery] bool includeRetired = false,
                CancellationToken cancellationToken = default){
            _logger.LogInformation("Get all devices");
            var devices = await _access.VisibleDevices(_appDbContext.Devices)
                .Include(d => d.OwnerTeam)
                .Where(d => includeRetired || !d.Retired)
                .ToListAsync(cancellationToken);
            var deviceIds = devices.Select(d => d.Id).ToList();
            var placements = GetPlacements(deviceIds);
            // Which of them are external feeds rather than boards (see ExternalFeed).
            var feedIds = await _appDbContext.ExternalFeeds
                .Where(f => deviceIds.Contains(f.DeviceId))
                .ToDictionaryAsync(f => f.DeviceId, f => f.Id, cancellationToken);

            // Latest telemetry per device, from the last 7 days.
            var latestTelemetries = await LatestTelemetryHelper.ForDevicesAsync(_appDbContext, deviceIds,
                cancellationToken: cancellationToken);

            // Latest image per device, however old (retired cameras' last images matter too). One
            // query per device on the (device_id, timestamp) index - cheap, unlike pulling a week
            // of images and grouping them in memory.
            var latestImages = new Dictionary<int, Image>();
            foreach(var deviceId in deviceIds){
                var image = await _appDbContext.Images
                    .Where(i => i.DeviceId == deviceId)
                    .OrderByDescending(i => i.Timestamp)
                    .FirstOrDefaultAsync(cancellationToken);
                if(image != null){
                    latestImages[deviceId] = image;
                }
            }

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
                d.OwnerTeamId,
                OwnerTeamName = d.OwnerTeam?.Name,
                CurrentAssignment = placements.GetValueOrDefault(d.Id).Current,
                LastAssignment = placements.GetValueOrDefault(d.Id).Last,
                CanManage = _access.CanManageDevice(d),
                ExternalFeedId = feedIds.TryGetValue(d.Id, out var feedId) ? feedId : (int?)null,
                LatestTelemetry = latestTelemetries.ContainsKey(d.Id) ? latestTelemetries[d.Id] : null,
                LatestImage = latestImages.ContainsKey(d.Id) ? latestImages[d.Id] : null
            }).ToList();

            return result;
        }

        [HttpGet("{id}")]
        public ActionResult<object> GetDevice(int id){
            _logger.LogInformation("Get device {DeviceId}", id);
            var device = _access.FindVisibleDevice(id);
            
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

            var canManage = _access.CanManageDevice(device);
            var placement = GetPlacements(new List<int> { id }).GetValueOrDefault(id);
            var ownerTeamName = device.OwnerTeamId == null ? null
                : _appDbContext.Teams.Where(t => t.Id == device.OwnerTeamId).Select(t => t.Name).FirstOrDefault();
            var externalFeedId = _appDbContext.ExternalFeeds.Where(f => f.DeviceId == id).Select(f => (int?)f.Id).FirstOrDefault();
            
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
                device.IrMode,
                device.IrFilterDirection,
                device.IrColour,
                device.IrBoardFitted,
                device.IrStatus,
                device.GeoIntervalS,
                device.AutoSyncPeriodS,
                device.ConfigCheckIntervalS,
                device.ResetSetupApAttempts,
                // Network config - see Device.WifiEnabled. The password is included for people who
                // can edit the camera, so the edit page can show it.
                device.WifiEnabled,
                device.CellularEnabled,
                device.WifiSsid,
                WifiPassword = canManage ? device.WifiPassword : "",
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
                device.OwnerTeamId,
                OwnerTeamName = ownerTeamName,
                CurrentAssignment = placement.Current,
                LastAssignment = placement.Last,
                CanManage = canManage,
                ExternalFeedId = externalFeedId,
                LatestTelemetry = latestTelemetry,
                LatestImage = latestImage
            };

            return result;
        }

        // Everywhere this camera has been, for its camera page: its site placements (with each
        // viewpoint's position and direction, where the user can see that site), every GPS fix it
        // has reported, and the hand-entered positions from before sites existed (device_location).
        // Placements on a site the user can't see (e.g. leased to another team) keep their dates
        // but not where they were.
        [HttpGet("{id}/LocationHistory")]
        public ActionResult<object> GetLocationHistory(int id){
            if(_access.FindVisibleDevice(id) == null){
                return new NotFoundResult();
            }
            var visibleSiteIds = _access.VisibleSites(_appDbContext.Sites).Select(s => s.Id).ToHashSet();

            var placements = _appDbContext.CameraAssignments
                .Where(a => a.DeviceId == id)
                .OrderBy(a => a.StartTime)
                .Select(a => new {
                    a.Id, a.StartTime, a.EndTime, a.EndReason,
                    a.ViewpointId, ViewpointName = a.Viewpoint.Name, a.Viewpoint.SiteId, SiteName = a.Viewpoint.Site.Name,
                    a.Viewpoint.Latitude, a.Viewpoint.Longitude, a.Viewpoint.Heading
                })
                .ToList()
                .Select(a => {
                    var visible = visibleSiteIds.Contains(a.SiteId);
                    return new {
                        AssignmentId = a.Id, a.StartTime, a.EndTime, a.EndReason,
                        SiteId = visible ? a.SiteId : (int?)null,
                        SiteName = visible ? a.SiteName : null,
                        ViewpointId = visible ? a.ViewpointId : (int?)null,
                        ViewpointName = visible ? a.ViewpointName : null,
                        Latitude = visible ? a.Latitude : null,
                        Longitude = visible ? a.Longitude : null,
                        Heading = visible ? a.Heading : null
                    };
                })
                .ToList();

            var gpsFixes = _appDbContext.RecordedLocations
                .Where(r => r.DeviceId == id)
                .OrderBy(r => r.Timestamp)
                .Select(r => new { r.Latitude, r.Longitude, r.Timestamp })
                .ToList();

            var manualPositions = _appDbContext.Set<DeviceLocation>()
                .Where(l => l.DeviceId == id)
                .OrderBy(l => l.Timestamp)
                .Select(l => new { l.Latitude, l.Longitude, l.Heading, l.Pitch, l.HeightMM, l.Description, l.Timestamp })
                .ToList();

            return new { Placements = placements, GpsFixes = gpsFixes, ManualPositions = manualPositions };
        }

        // Raw GPS fixes (see RecordedLocation) for the last `days` days, newest first - shown on the
        // camera edit page and the viewpoint map (click one to put the viewpoint there).
        [HttpGet("{id}/RecordedLocations")]
        public ActionResult<IEnumerable<RecordedLocation>> GetRecordedLocations(int id, [FromQuery] int days = 3){
            _logger.LogInformation("Get recorded locations for device {DeviceId}, last {Days} days", id, days);
            if(_access.FindVisibleDevice(id) == null){
                return new NotFoundResult();
            }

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
            _logger.LogInformation("Update device {DeviceId}", id);

            var device = _appDbContext.Devices.FirstOrDefault(d => d.Id == id);

            if(device == null || !_access.CanViewDevice(device)){
                return new NotFoundResult();
            }
            if(!_access.CanManageDevice(device)){
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }

            // Where the camera reports to and what firmware it runs are Venari's call: a wrong
            // ApiUrl hands the camera (and its device secret) to another server, and firmware is
            // arbitrary code. Team admins' edits leave both as they are.
            if(!_access.IsStaff){
                request.ApiUrl = device.ApiUrl;
                request.TargetFirmwareId = null;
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
        // An external feed's device (see ExternalFeed) is not a board - nothing would pick a request up.
        private bool IsFeed(int deviceId) => _appDbContext.ExternalFeeds.Any(f => f.DeviceId == deviceId);

        [HttpPost("{id}/AdhocCapture")]
        public ActionResult<object> RequestAdhocCapture(int id){
            var device = _access.FindVisibleDevice(id);
            if(device == null){
                return new NotFoundResult();
            }
            if(!_access.CanManageDevice(device)){
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }
            if(IsFeed(id)){
                return new ConflictObjectResult(new { error = "An external feed has no camera to ask for a photo - use Poll now on its feed page." });
            }
            var previous = device.AdhocCaptureRequestedAt;
            device.AdhocCaptureRequestId++;
            device.AdhocCaptureRequestedAt = DateTime.UtcNow;
            device.AdhocCaptureDeliveredAt = null;
            _appDbContext.SaveChanges();
            AdhocCaptureLog.Requested(_logger, device, "device", previous);
            return AdhocCaptureResult(device);
        }

        [HttpDelete("{id}/AdhocCapture")]
        public ActionResult<object> CancelAdhocCapture(int id){
            var device = _access.FindVisibleDevice(id);
            if(device == null){
                return new NotFoundResult();
            }
            if(!_access.CanManageDevice(device)){
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }
            if(device.AdhocCaptureRequestedAt != null){
                AdhocCaptureLog.Cancelled(_logger, device, "device");
                device.AdhocCaptureRequestedAt = null;
                _appDbContext.SaveChanges();
            }
            return AdhocCaptureResult(device);
        }

        private static object AdhocCaptureResult(Device device) => new {
            device.AdhocCaptureRequestId,
            device.AdhocCaptureRequestedAt,
            device.AdhocCaptureDeliveredAt
        };

        // The camera's own privacy mask - see Helpers/PrivacyMask. Anyone who can see the camera can
        // see the mask; only its owner team's admins change it. latestImageId is the photo to draw on.
        [HttpGet("{id}/PrivacyMask")]
        public ActionResult<object> GetPrivacyMask(int id){
            var device = _access.FindVisibleDevice(id);
            if(device == null){
                return new NotFoundResult();
            }
            return PrivacyMaskResult(device);
        }

        [HttpPut("{id}/PrivacyMask")]
        public ActionResult<object> SetPrivacyMask(int id, [FromBody] PrivacyMaskRequest request){
            var device = _access.FindVisibleDevice(id);
            if(device == null){
                return new NotFoundResult();
            }
            if(!_access.CanManageDevice(device)){
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }
            var json = PrivacyMask.Normalise(request.Polygons, request.Style, out var error);
            if(error != null){
                return new BadRequestObjectResult(new { error });
            }
            device.PrivacyMask = json;
            _appDbContext.SaveChanges();
            _logger.LogInformation("Privacy mask for device {DeviceId} set to {PolygonCount} area(s), {MaskStyle}, by user {UserId}",
                device.Id, request.Polygons?.Count ?? 0, request.Style ?? "black", _access.UserId);
            return PrivacyMaskResult(device);
        }

        private object PrivacyMaskResult(Device device){
            var mask = PrivacyMask.Parse(device.PrivacyMask);
            return new {
                polygons = mask.Polygons,
                style = PrivacyMask.StyleName(mask.Style),
                canEdit = _access.CanManageDevice(device),
                latestImageId = _appDbContext.Images
                    .Where(i => i.DeviceId == device.Id)
                    .OrderByDescending(i => i.Timestamp)
                    .Select(i => (int?)i.Id)
                    .FirstOrDefault()
            };
        }

        // Remote setup-AP window - see Device.SetupApRequestId. POST asks the board to open its
        // setup hotspot on its next wake; asking again while one is outstanding replaces it.
        // DELETE withdraws an outstanding request (not a window that's already open).
        [HttpPost("{id}/SetupAp")]
        public ActionResult<object> RequestSetupAp(int id){
            var device = _access.FindVisibleDevice(id);
            if(device == null){
                return new NotFoundResult();
            }
            if(!_access.CanManageDevice(device)){
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }
            if(IsFeed(id)){
                return new ConflictObjectResult(new { error = "An external feed has no camera to open a setup hotspot." });
            }
            device.SetupApRequestId++;
            device.SetupApRequestedAt = DateTime.UtcNow;
            device.SetupApDeliveredAt = null;
            _appDbContext.SaveChanges();
            _logger.LogInformation("Setup AP request {SetupApRequestId} for device {DeviceId}", device.SetupApRequestId, id);
            return SetupApResult(device);
        }

        [HttpDelete("{id}/SetupAp")]
        public ActionResult<object> CancelSetupAp(int id){
            var device = _access.FindVisibleDevice(id);
            if(device == null){
                return new NotFoundResult();
            }
            if(!_access.CanManageDevice(device)){
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }
            if(device.SetupApRequestedAt != null){
                device.SetupApRequestedAt = null;
                _appDbContext.SaveChanges();
                _logger.LogInformation("Setup AP request {SetupApRequestId} for device {DeviceId} cancelled", device.SetupApRequestId, id);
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
                [FromHeader(Name = FirmwareReportHelper.BoardHeader)] string? firmwareBoard,
                [FromHeader(Name = IrReportHelper.Header)] string? irStatus){
            Device? device = _appDbContext.Devices.FirstOrDefault(d => d.SerialNumber == serialNumber);
            if(device == null){
                if(!string.IsNullOrEmpty(serialNumber) && !_appDbContext.UnregisteredDevices.Any(d => d.SerialNumber == serialNumber)){
                    _appDbContext.UnregisteredDevices.Add(new UnregisteredDevice(){ SerialNumber = serialNumber });
                    _appDbContext.SaveChanges();
                }
                return new NotFoundResult();
            }
            // Also the board's heartbeat - see Device.LastSeenAt.
            DeviceContactHelper.Record(device, _logger, firmwareVersion, firmwareBoard, irStatus);
            if(setupApDone.HasValue && setupApDone.Value == device.SetupApRequestId){
                device.SetupApLastResult = setupApOpened == true ? "Opened" : "Not opened - see the device log";
                device.SetupApLastResultAt = DateTime.UtcNow;
                device.SetupApRequestedAt = null;
                _logger.LogInformation("Device {DeviceId} setup AP request {SetupApRequestId}: {SetupApResult}", device.Id, setupApDone, device.SetupApLastResult);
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
            _logger.LogInformation("Device {DeviceId} pushed network config, now revision {NetworkConfigRevision}", device.Id, device.NetworkConfigRevision);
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

        // Where each camera is now (its open assignment) and, if it's in maintenance, where it was
        // last. Site/viewpoint names are only given for sites the user can see - a camera leased
        // into another team's site just shows as "assigned" to its owner team.
        private Dictionary<int, (object? Current, object? Last)> GetPlacements(List<int> deviceIds){
            var visibleSiteIds = _access.VisibleSites(_appDbContext.Sites).Select(s => s.Id).ToHashSet();
            var latest = _appDbContext.CameraAssignments
                .Where(a => deviceIds.Contains(a.DeviceId))
                .Select(a => new {
                    a.Id, a.DeviceId, a.ViewpointId, ViewpointName = a.Viewpoint.Name,
                    a.Viewpoint.SiteId, SiteName = a.Viewpoint.Site.Name,
                    a.StartTime, a.EndTime, a.EndReason
                })
                .ToList()
                .GroupBy(a => a.DeviceId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.StartTime).First());

            var result = new Dictionary<int, (object? Current, object? Last)>();
            foreach(var (deviceId, a) in latest){
                bool visible = visibleSiteIds.Contains(a.SiteId);
                object summary = new {
                    a.Id,
                    ViewpointId = visible ? a.ViewpointId : (int?)null,
                    ViewpointName = visible ? a.ViewpointName : null,
                    SiteId = visible ? a.SiteId : (int?)null,
                    SiteName = visible ? a.SiteName : null,
                    a.StartTime,
                    a.EndTime,
                    a.EndReason
                };
                result[deviceId] = a.EndTime == null || a.EndTime > DateTime.UtcNow ? (summary, null) : (null, summary);
            }
            return result;
        }

        // Give the camera to another team (or none). Its assignments, images and history are
        // unchanged - this only changes who sees the camera itself.
        [HttpPut("{id}/Owner")]
        [Authorize(Roles = timelapse.api.Data.DbInitializer.RoleName_Admin)]
        public ActionResult<object> SetOwner(int id, [FromBody] DeviceOwnerRequest request){
            var device = _appDbContext.Devices.FirstOrDefault(d => d.Id == id);
            if(device == null){
                return new NotFoundResult();
            }
            if(request.TeamId != null && !_appDbContext.Teams.Any(t => t.Id == request.TeamId)){
                return new BadRequestObjectResult(new { error = "No such team." });
            }
            _logger.LogInformation("Device {DeviceId} owner team {FromTeamId} -> {ToTeamId}", id, device.OwnerTeamId, request.TeamId);
            device.OwnerTeamId = request.TeamId;
            _appDbContext.SaveChanges();
            return GetDevice(id);
        }

        [HttpGet("UnregisteredDevices")]
        [Authorize(Roles = timelapse.api.Data.DbInitializer.RoleName_Admin)]
        public ActionResult<IEnumerable<UnregisteredDevice>> GetUnregisteredDecices(){
            _logger.LogInformation("Get unregistered devices");
            return _appDbContext.UnregisteredDevices.ToList();
        }

        [HttpPost]
        [Authorize(Roles = timelapse.api.Data.DbInitializer.RoleName_Admin)]
        public ActionResult<Device> Post([FromForm] DevicePostModel model){
            _logger.LogInformation("Add device");
            
            Device device = new Device(){
                Name = model.Name,
                SerialNumber = model.SerialNumber,
                ShortDescription = model.ShortDescription,
                Description = model.Description,
                OwnerTeamId = model.OwnerTeamId
            };
            
            _appDbContext.Devices.Add(device);
            _appDbContext.SaveChanges();
            return device;
        }
    }
}
