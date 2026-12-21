using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using timelapse.api.Helpers;
using timelapse.api.Services;
using timelapse.core.Helpers;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    // Sites and their viewpoints - what users browse. A viewpoint's imagery is whatever camera
    // was assigned to it at the time (CameraAssignmentHelpers.ViewpointImages), so these
    // endpoints never take a device id: swapping a camera doesn't change the URLs or the stream.
    [Route("api")]
    [ApiController]
    [Authorize]
    public class SitesController : ControllerBase {

        public SitesController(AppDbContext appDbContext, AccessService access, ILogger<SitesController> logger){
            _db = appDbContext;
            _access = access;
            _logger = logger;
        }

        private readonly AppDbContext _db;
        private readonly AccessService _access;
        private readonly ILogger<SitesController> _logger;

        // --- Sites ---

        // Every site the user can see, each viewpoint with its current camera (and that camera's
        // battery/last-seen, which a site team sees even for a camera another team owns) and
        // latest image - enough for the dashboard.
        [HttpGet("Sites")]
        public ActionResult<IEnumerable<object>> GetSites([FromQuery] int? teamId = null, [FromQuery] int? projectId = null, [FromQuery] bool includeArchived = false){
            var query = _access.VisibleSites(_db.Sites);
            if(teamId != null) query = query.Where(s => s.TeamId == teamId);
            if(projectId != null) query = query.Where(s => s.ProjectId == projectId);
            if(!includeArchived) query = query.Where(s => !s.Archived);

            var sites = query
                .Include(s => s.Team)
                .Include(s => s.Project)
                .Include(s => s.Viewpoints)
                .OrderBy(s => s.Name)
                .ToList();

            var viewpointIds = sites.SelectMany(s => s.Viewpoints).Select(v => v.Id).ToList();
            var cameras = CurrentCameras(viewpointIds);

            return sites.Select(s => (object)new {
                s.Id, s.Name, s.Description, s.Latitude, s.Longitude, s.Archived,
                s.TeamId, TeamName = s.Team.Name,
                s.ProjectId, ProjectName = s.Project?.Name,
                CanManage = _access.CanManageSite(s),
                Viewpoints = s.Viewpoints
                    .Where(v => includeArchived || !v.Archived)
                    .OrderBy(v => v.SortOrder).ThenBy(v => v.Id)
                    .Select(v => ViewpointSummary(v, cameras.GetValueOrDefault(v.Id), LatestImage(v.Id)))
                    .ToList()
            }).ToList();
        }

        // One site with its viewpoints and each viewpoint's full camera history.
        [HttpGet("Sites/{id}")]
        public ActionResult<object> GetSite(int id){
            var site = _access.VisibleSites(_db.Sites)
                .Include(s => s.Team)
                .Include(s => s.Project)
                .Include(s => s.Viewpoints)
                .FirstOrDefault(s => s.Id == id);
            if(site == null){
                return NotFound();
            }

            var viewpointIds = site.Viewpoints.Select(v => v.Id).ToList();
            var cameras = CurrentCameras(viewpointIds);
            var history = _db.CameraAssignments
                .Where(a => viewpointIds.Contains(a.ViewpointId))
                .OrderBy(a => a.StartTime)
                .Select(a => new {
                    a.Id, a.ViewpointId, a.DeviceId, DeviceName = a.Device.Name,
                    a.StartTime, a.EndTime, a.EndReason
                })
                .ToList();

            return new {
                site.Id, site.Name, site.Description, site.Latitude, site.Longitude, site.Archived, site.CreatedAt,
                site.TeamId, TeamName = site.Team.Name,
                site.ProjectId, ProjectName = site.Project?.Name,
                CanManage = _access.CanManageSite(site),
                Viewpoints = site.Viewpoints
                    .OrderBy(v => v.SortOrder).ThenBy(v => v.Id)
                    .Select(v => new {
                        Summary = ViewpointSummary(v, cameras.GetValueOrDefault(v.Id), LatestImage(v.Id)),
                        Assignments = history.Where(a => a.ViewpointId == v.Id)
                    })
                    .Select(x => MergeAssignments(x.Summary, x.Assignments))
                    .ToList()
            };
        }

        // New site, with one viewpoint ("Main") ready for a camera - most sites only need one.
        [HttpPost("Sites")]
        public ActionResult<object> CreateSite([FromBody] SiteRequest request){
            if(!_db.Teams.Any(t => t.Id == request.TeamId) || !_access.HasTeamRole(request.TeamId, TeamRole.Viewer)){
                return NotFound();
            }
            if(!_access.CanManageTeamContent(request.TeamId)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            if(request.ProjectId != null && !_db.Projects.Any(p => p.Id == request.ProjectId && p.TeamId == request.TeamId)){
                return BadRequest(new { error = "That project belongs to a different team." });
            }

            var site = new Site {
                TeamId = request.TeamId,
                ProjectId = request.ProjectId,
                Name = request.Name.Trim(),
                Description = request.Description ?? "",
                Latitude = request.Latitude,
                Longitude = request.Longitude
            };
            site.Viewpoints.Add(new Viewpoint { Name = "Main" });
            _db.Sites.Add(site);
            _db.SaveChanges();
            return GetSite(site.Id);
        }

        [HttpPut("Sites/{id}")]
        public ActionResult<object> UpdateSite(int id, [FromBody] SiteRequest request){
            var site = _access.VisibleSites(_db.Sites).FirstOrDefault(s => s.Id == id);
            if(site == null){
                return NotFound();
            }
            if(!_access.CanManageSite(site)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            if(request.ProjectId != null && !_db.Projects.Any(p => p.Id == request.ProjectId && p.TeamId == site.TeamId)){
                return BadRequest(new { error = "That project belongs to a different team." });
            }
            site.ProjectId = request.ProjectId;
            site.Name = request.Name.Trim();
            site.Description = request.Description ?? "";
            site.Latitude = request.Latitude;
            site.Longitude = request.Longitude;
            site.Archived = request.Archived;
            _db.SaveChanges();
            return GetSite(site.Id);
        }

        // Only for a site with no history (no camera ever assigned, no events) - e.g. one left
        // empty after moving its assignments elsewhere. Anything with history gets archived.
        [HttpDelete("Sites/{id}")]
        public ActionResult DeleteSite(int id){
            var site = _access.VisibleSites(_db.Sites)
                .Include(s => s.Viewpoints)
                .FirstOrDefault(s => s.Id == id);
            if(site == null){
                return NotFound();
            }
            if(!_access.CanManageSite(site)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            var viewpointIds = site.Viewpoints.Select(v => v.Id).ToList();
            if(_db.CameraAssignments.Any(a => viewpointIds.Contains(a.ViewpointId))
                || _db.Events.Any(e => e.ViewpointId != null && viewpointIds.Contains(e.ViewpointId.Value))){
                return Conflict(new { error = "This site has camera history or events - archive it instead." });
            }
            _db.Viewpoints.RemoveRange(site.Viewpoints);
            _db.Sites.Remove(site);
            _db.SaveChanges();
            return Ok();
        }

        // --- Viewpoints ---

        [HttpPost("Sites/{siteId}/Viewpoints")]
        public ActionResult<object> CreateViewpoint(int siteId, [FromBody] ViewpointRequest request){
            var site = _access.VisibleSites(_db.Sites).FirstOrDefault(s => s.Id == siteId);
            if(site == null){
                return NotFound();
            }
            if(!_access.CanManageSite(site)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            var viewpoint = new Viewpoint { SiteId = siteId };
            ApplyViewpoint(viewpoint, request);
            _db.Viewpoints.Add(viewpoint);
            _db.SaveChanges();
            return ViewpointSummary(viewpoint, null, null);
        }

        [HttpPut("Viewpoints/{id}")]
        public ActionResult<object> UpdateViewpoint(int id, [FromBody] ViewpointRequest request){
            var viewpoint = _access.VisibleViewpoints(_db.Viewpoints).Include(v => v.Site).FirstOrDefault(v => v.Id == id);
            if(viewpoint == null){
                return NotFound();
            }
            if(!_access.CanManageSite(viewpoint.Site)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            ApplyViewpoint(viewpoint, request);
            _db.SaveChanges();
            return ViewpointSummary(viewpoint, CurrentCameras(new List<int> { id }).GetValueOrDefault(id), LatestImage(id));
        }

        // Same rule as DeleteSite: only with no history.
        [HttpDelete("Viewpoints/{id}")]
        public ActionResult DeleteViewpoint(int id){
            var viewpoint = _access.VisibleViewpoints(_db.Viewpoints).Include(v => v.Site).FirstOrDefault(v => v.Id == id);
            if(viewpoint == null){
                return NotFound();
            }
            if(!_access.CanManageSite(viewpoint.Site)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            if(_db.CameraAssignments.Any(a => a.ViewpointId == id) || _db.Events.Any(e => e.ViewpointId == id)){
                return Conflict(new { error = "This viewpoint has camera history or events - archive it instead." });
            }
            _db.Viewpoints.Remove(viewpoint);
            _db.SaveChanges();
            return Ok();
        }

        // --- Privacy masks ---

        // The viewpoint's privacy mask (see Helpers/PrivacyMask), plus the current camera's own mask
        // read-only: the camera may belong to another team, but its masked areas are part of what
        // this spot's photos will show. Only the site's admins change the viewpoint's mask.
        [HttpGet("Viewpoints/{id}/PrivacyMask")]
        public ActionResult<object> GetViewpointPrivacyMask(int id){
            var viewpoint = _access.VisibleViewpoints(_db.Viewpoints).Include(v => v.Site).FirstOrDefault(v => v.Id == id);
            if(viewpoint == null){
                return NotFound();
            }
            return ViewpointPrivacyMaskResult(viewpoint);
        }

        [HttpPut("Viewpoints/{id}/PrivacyMask")]
        public ActionResult<object> SetViewpointPrivacyMask(int id, [FromBody] PrivacyMaskRequest request){
            var viewpoint = _access.VisibleViewpoints(_db.Viewpoints).Include(v => v.Site).FirstOrDefault(v => v.Id == id);
            if(viewpoint == null){
                return NotFound();
            }
            if(!_access.CanManageSite(viewpoint.Site)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            var json = PrivacyMask.Normalise(request.Polygons, request.Style, out var error);
            if(error != null){
                return BadRequest(new { error });
            }
            viewpoint.PrivacyMask = json;
            _db.SaveChanges();
            _logger.LogInformation("Privacy mask for viewpoint {ViewpointId} set to {PolygonCount} area(s), {MaskStyle}, by user {UserId}",
                viewpoint.Id, request.Polygons?.Count ?? 0, request.Style ?? "black", _access.UserId);
            return ViewpointPrivacyMaskResult(viewpoint);
        }

        private object ViewpointPrivacyMaskResult(Viewpoint viewpoint){
            var now = DateTime.UtcNow;
            var cameraMask = _db.CameraAssignments
                .Where(a => a.ViewpointId == viewpoint.Id && a.StartTime <= now && (a.EndTime == null || a.EndTime > now))
                .Select(a => a.Device.PrivacyMask)
                .FirstOrDefault();
            var mask = PrivacyMask.Parse(viewpoint.PrivacyMask);
            var camera = PrivacyMask.Parse(cameraMask);
            return new {
                polygons = mask.Polygons,
                style = PrivacyMask.StyleName(mask.Style),
                cameraPolygons = camera.Polygons,
                cameraStyle = PrivacyMask.StyleName(camera.Style),
                canEdit = _access.CanManageSite(viewpoint.Site),
                latestImageId = _db.ViewpointImageNear(viewpoint.Id, null, forwards: false)?.Id
            };
        }

        // --- Viewpoint imagery ---

        // Each image carries the deviceId that took it, so the UI can mark camera swaps.
        [HttpGet("Viewpoints/{id}/Images")]
        public ActionResult<IEnumerable<object>> GetViewpointImages(int id, [FromQuery] DateTime startDate, [FromQuery] DateTime endDate){
            if(!_access.VisibleViewpoints(_db.Viewpoints).Any(v => v.Id == id)){
                return NotFound();
            }
            var start = startDate.ToUniversalTime();
            var end = endDate.ToUniversalTime();
            return _db.ViewpointImages(id)
                .Where(i => i.Timestamp >= start && i.Timestamp <= end)
                .OrderBy(i => i.Timestamp)
                .Select(i => (object)new { i.Id, i.Timestamp, i.BlobUri, i.DeviceId })
                .ToList();
        }

        // forwards: the first image at or after timestamp; otherwise the last at or before.
        [HttpGet("Viewpoints/{id}/ImageAtOrAround")]
        public ActionResult<object> GetViewpointImageAtOrAround(int id, [FromQuery] DateTime timestamp, [FromQuery] bool forwards = true){
            if(!_access.VisibleViewpoints(_db.Viewpoints).Any(v => v.Id == id)){
                return NotFound();
            }
            var t = timestamp.ToUniversalTime();
            var image = _db.ViewpointImageNear(id, t, forwards);
            if(image == null){
                return NotFound();
            }
            return new { image.Id, image.Timestamp, image.BlobUri, image.DeviceId };
        }

        // Ad-hoc photo from whichever camera is at the viewpoint now - the site page's "Request photo
        // now". Same request as POST/DELETE api/Devices/{id}/AdhocCapture (see
        // Device.AdhocCaptureRequestId), but allowed for the site's team (see CanRequestPhoto), who
        // may not be able to manage - or even see - a camera leased in from another team.
        [HttpPost("Viewpoints/{id}/AdhocCapture")]
        public ActionResult<object> RequestViewpointPhoto(int id) => ViewpointPhotoRequest(id, request: true);

        [HttpDelete("Viewpoints/{id}/AdhocCapture")]
        public ActionResult<object> CancelViewpointPhoto(int id) => ViewpointPhotoRequest(id, request: false);

        private ActionResult<object> ViewpointPhotoRequest(int viewpointId, bool request){
            var viewpoint = _access.VisibleViewpoints(_db.Viewpoints).Include(v => v.Site).FirstOrDefault(v => v.Id == viewpointId);
            if(viewpoint == null){
                return NotFound();
            }
            var now = DateTime.UtcNow;
            var device = _db.CameraAssignments
                .Where(a => a.ViewpointId == viewpointId && a.StartTime <= now && (a.EndTime == null || a.EndTime > now))
                .Select(a => a.Device)
                .FirstOrDefault();
            if(device == null){
                return Conflict(new { error = "There's no camera at this viewpoint." });
            }
            if(!CanRequestPhoto(viewpoint.Site.TeamId, device.OwnerTeamId)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            if(_db.ExternalFeeds.Any(f => f.DeviceId == device.Id)){
                return Conflict(new { error = "This viewpoint's camera is an external feed - it can't be asked for a photo." });
            }
            var via = $"viewpoint {viewpointId}";
            if(request){
                var previous = device.AdhocCaptureRequestedAt;
                device.AdhocCaptureRequestId++;
                device.AdhocCaptureRequestedAt = now;
                device.AdhocCaptureDeliveredAt = null;
                _db.SaveChanges();
                AdhocCaptureLog.Requested(_logger, device, via, previous);
            } else if(device.AdhocCaptureRequestedAt != null){
                AdhocCaptureLog.Cancelled(_logger, device, via);
                device.AdhocCaptureRequestedAt = null;
                _db.SaveChanges();
            }
            return new { device.AdhocCaptureRequestId, device.AdhocCaptureRequestedAt, device.AdhocCaptureDeliveredAt };
        }

        // --- Helpers ---

        private static void ApplyViewpoint(Viewpoint viewpoint, ViewpointRequest request){
            viewpoint.Name = request.Name.Trim();
            viewpoint.Description = request.Description ?? "";
            viewpoint.SortOrder = request.SortOrder;
            viewpoint.Latitude = request.Latitude;
            viewpoint.Longitude = request.Longitude;
            viewpoint.Heading = request.Heading;
            viewpoint.Pitch = request.Pitch;
            viewpoint.HeightMM = request.HeightMM;
            viewpoint.Archived = request.Archived;
        }

        private record CurrentCamera(int AssignmentId, int DeviceId, string Name, DateTime Since,
            DateTime? LastSeenAt, int? BatteryPercent, DateTime? TelemetryAt, bool WideAngle,
            bool CanRequestPhoto, DateTime? AdhocCaptureRequestedAt, DateTime? AdhocCaptureDeliveredAt);

        // Asking the camera at a viewpoint for a photo now: the site's team from Member up (it's the
        // site team's everyday "what does it look like right now?"), or whoever manages the camera.
        private bool CanRequestPhoto(int siteTeamId, int? deviceOwnerTeamId) =>
            _access.HasTeamRole(siteTeamId, TeamRole.Member) || _access.HasTeamRole(deviceOwnerTeamId, TeamRole.Admin);

        // The camera assigned to each viewpoint right now, with the bits of status a site team
        // needs (is it alive, is the battery OK) - not its config.
        private Dictionary<int, CurrentCamera> CurrentCameras(List<int> viewpointIds){
            var now = DateTime.UtcNow;
            var current = _db.CameraAssignments
                .Where(a => viewpointIds.Contains(a.ViewpointId) && a.StartTime <= now && (a.EndTime == null || a.EndTime > now))
                .Select(a => new { a.Id, a.ViewpointId, a.DeviceId, a.Device.Name, a.StartTime, a.Device.LastSeenAt, a.Device.WideAngle,
                    a.Device.OwnerTeamId, SiteTeamId = a.Viewpoint.Site.TeamId,
                    a.Device.AdhocCaptureRequestedAt, a.Device.AdhocCaptureDeliveredAt,
                    IsFeed = _db.ExternalFeeds.Any(f => f.DeviceId == a.DeviceId) })
                .ToList();

            var deviceIds = current.Select(c => c.DeviceId).ToList();
            var telemetry = LatestTelemetryHelper.ForDevices(_db, deviceIds);

            return current.ToDictionary(c => c.ViewpointId, c => {
                var t = telemetry.GetValueOrDefault(c.DeviceId);
                int? battery = t?.BatteryPercent;
                // Same ESP32 voltage-to-percentage fallback as Device.LatestTelemetry.
                if(t != null && t.BatteryPercent == 0 && t.BatteryVoltage > 0){
                    battery = VoltageToPercentageHelper.VoltageToPercentage(t.BatteryVoltage.Value / 1000.0);
                }
                return new CurrentCamera(c.Id, c.DeviceId, c.Name, c.StartTime, c.LastSeenAt, battery, t?.Timestamp, c.WideAngle,
                    // An external feed has no board to take one.
                    !c.IsFeed && CanRequestPhoto(c.SiteTeamId, c.OwnerTeamId), c.AdhocCaptureRequestedAt, c.AdhocCaptureDeliveredAt);
            });
        }

        private object? LatestImage(int viewpointId) =>
            _db.ViewpointImageNear(viewpointId, null, forwards: false) is Image i
                ? new { i.Id, i.Timestamp, i.DeviceId }
                : null;

        private static Dictionary<string, object?> ViewpointSummary(Viewpoint v, CurrentCamera? camera, object? latestImage) => new() {
            ["id"] = v.Id,
            ["siteId"] = v.SiteId,
            ["name"] = v.Name,
            ["description"] = v.Description,
            ["sortOrder"] = v.SortOrder,
            ["latitude"] = v.Latitude,
            ["longitude"] = v.Longitude,
            ["heading"] = v.Heading,
            ["pitch"] = v.Pitch,
            ["heightMM"] = v.HeightMM,
            ["archived"] = v.Archived,
            ["currentCamera"] = camera,
            ["latestImage"] = latestImage
        };

        private static Dictionary<string, object?> MergeAssignments(Dictionary<string, object?> summary, object assignments){
            summary["assignments"] = assignments;
            return summary;
        }
    }
}
