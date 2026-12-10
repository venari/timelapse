using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using timelapse.api.Helpers;
using timelapse.api.Services;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    // Which camera is at which viewpoint when (see CameraAssignment). The database rejects
    // overlaps (a camera in two places, a viewpoint with two cameras) - those come back as 409
    // with a message, as do ends before starts.
    [Route("api/Assignments")]
    [ApiController]
    [Authorize]
    public class AssignmentsController : ControllerBase {

        public AssignmentsController(AppDbContext appDbContext, AccessService access, ILogger<AssignmentsController> logger){
            _db = appDbContext;
            _access = access;
            _logger = logger;
        }

        private readonly AppDbContext _db;
        private readonly AccessService _access;
        private readonly ILogger _logger;

        // A camera's history (owner team / staff), or a viewpoint's (site team / staff). Site
        // names are blanked for sites the user can't see - e.g. the owner team looking at where
        // a camera leased to another team has been.
        [HttpGet]
        public ActionResult<IEnumerable<object>> GetAssignments([FromQuery] int? deviceId = null, [FromQuery] int? viewpointId = null){
            IQueryable<CameraAssignment> query;
            if(deviceId != null){
                if(_access.FindVisibleDevice(deviceId.Value) == null) return NotFound();
                query = _db.CameraAssignments.Where(a => a.DeviceId == deviceId);
            } else if(viewpointId != null){
                if(!_access.VisibleViewpoints(_db.Viewpoints).Any(v => v.Id == viewpointId)) return NotFound();
                query = _db.CameraAssignments.Where(a => a.ViewpointId == viewpointId);
            } else {
                return BadRequest(new { error = "Give a deviceId or a viewpointId." });
            }

            var visibleSiteIds = _access.VisibleSites(_db.Sites).Select(s => s.Id).ToHashSet();
            return query
                .OrderByDescending(a => a.StartTime)
                .Select(a => new {
                    a.Id, a.DeviceId, DeviceName = a.Device.Name, a.ViewpointId, ViewpointName = a.Viewpoint.Name,
                    a.Viewpoint.SiteId, SiteName = a.Viewpoint.Site.Name,
                    a.StartTime, a.EndTime, a.EndReason, a.CreatedAt
                })
                .ToList()
                .Select(a => {
                    bool visible = visibleSiteIds.Contains(a.SiteId);
                    return (object)new {
                        a.Id, a.DeviceId, a.DeviceName,
                        ViewpointId = visible ? a.ViewpointId : (int?)null,
                        ViewpointName = visible ? a.ViewpointName : null,
                        SiteId = visible ? a.SiteId : (int?)null,
                        SiteName = visible ? a.SiteName : null,
                        a.StartTime, a.EndTime, a.EndReason, a.CreatedAt
                    };
                })
                .ToList();
        }

        // Put a camera at a viewpoint from At (default now). In one go:
        // - whatever assignment the camera had at At ends there (it's moving),
        // - whatever camera the viewpoint had at At ends there (it's being swapped out - it goes
        //   to maintenance),
        // - the new assignment runs until the camera's or the viewpoint's next assignment after
        //   At, if either has one (so a back-dated insert fits into existing history), else
        //   open-ended.
        [HttpPost("Assign")]
        public ActionResult<object> Assign([FromBody] AssignRequest request){
            var device = _access.FindVisibleDevice(request.DeviceId);
            var viewpoint = _db.Viewpoints.Include(v => v.Site).FirstOrDefault(v => v.Id == request.ViewpointId);
            if(device == null || viewpoint == null || !_access.VisibleViewpoints(_db.Viewpoints).Any(v => v.Id == viewpoint.Id)){
                return NotFound();
            }
            if(!_access.CanAssign(device, viewpoint.Site)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            var at = (request.At ?? DateTime.UtcNow).ToUniversalTime();
            var reason = (request.EndReason ?? "").Trim();

            using var tx = _db.Database.BeginTransaction();

            var (assignment, conflict) = _db.AddAssignment(device, viewpoint, at, reason, _access.UserId);
            if(conflict != null) return Conflict(new { error = conflict });

            var error = TrySave();
            if(error != null) return error;
            tx.Commit();

            _logger.LogInformation("Camera {DeviceId} assigned to viewpoint {ViewpointId} (site {SiteId}) from {At:o} by {UserId}", device.Id, viewpoint.Id, viewpoint.SiteId, at, _access.UserId);
            return Summary(assignment!.Id);
        }

        // Take the camera off its viewpoint at At (default now) - it goes to maintenance.
        [HttpPost("{id}/End")]
        public ActionResult<object> End(int id, [FromBody] EndAssignmentRequest request){
            var (assignment, forbidden) = FindManageable(id);
            if(forbidden != null) return forbidden;

            var at = (request.At ?? DateTime.UtcNow).ToUniversalTime();
            if(assignment!.EndTime != null && assignment.EndTime <= at){
                return Conflict(new { error = "That assignment had already ended by then." });
            }
            assignment.EndTime = at;
            assignment.EndReason = (request.EndReason ?? "").Trim();

            var error = TrySave();
            if(error != null) return error;
            _logger.LogInformation("Assignment {AssignmentId} (camera {DeviceId}) ended at {At:o} by {UserId}", id, assignment.DeviceId, at, _access.UserId);
            return Summary(id);
        }

        // Correct an assignment after the fact. Moving it to another viewpoint needs the same
        // rights over the destination site.
        [HttpPut("{id}")]
        public ActionResult<object> Update(int id, [FromBody] UpdateAssignmentRequest request){
            var (assignment, forbidden) = FindManageable(id);
            if(forbidden != null) return forbidden;

            if(request.ViewpointId != assignment!.ViewpointId){
                var target = _db.Viewpoints.Include(v => v.Site).FirstOrDefault(v => v.Id == request.ViewpointId);
                if(target == null || !_access.VisibleViewpoints(_db.Viewpoints).Any(v => v.Id == target.Id)){
                    return NotFound();
                }
                var device = _db.Devices.First(d => d.Id == assignment.DeviceId);
                if(!_access.CanAssign(device, target.Site)){
                    return StatusCode(StatusCodes.Status403Forbidden);
                }
                assignment.ViewpointId = target.Id;
            }
            assignment.StartTime = request.StartTime.ToUniversalTime();
            assignment.EndTime = request.EndTime?.ToUniversalTime();
            assignment.EndReason = (request.EndReason ?? "").Trim();

            var error = TrySave();
            if(error != null) return error;
            _logger.LogInformation("Assignment {AssignmentId} corrected by {UserId}: viewpoint {ViewpointId}, {StartTime:o} - {EndTime:o}", id, _access.UserId, assignment.ViewpointId, assignment.StartTime, assignment.EndTime);
            return Summary(id);
        }

        // For an assignment made by mistake. Its images drop off the site (back to maintenance
        // for that period); events already logged there stay.
        [HttpDelete("{id}")]
        public ActionResult Delete(int id){
            var (assignment, forbidden) = FindManageable(id);
            if(forbidden != null) return forbidden;
            _db.CameraAssignments.Remove(assignment!);
            _db.SaveChanges();
            _logger.LogInformation("Assignment {AssignmentId} (camera {DeviceId}, viewpoint {ViewpointId}) deleted by {UserId}", id, assignment!.DeviceId, assignment.ViewpointId, _access.UserId);
            return Ok();
        }

        // --- Helpers ---

        private (CameraAssignment?, ActionResult?) FindManageable(int id){
            var assignment = _db.CameraAssignments
                .Include(a => a.Device)
                .Include(a => a.Viewpoint).ThenInclude(v => v.Site)
                .FirstOrDefault(a => a.Id == id);
            if(assignment == null){
                return (null, NotFound());
            }
            bool canSee = _access.CanViewDevice(assignment.Device)
                || _access.VisibleSites(_db.Sites).Any(s => s.Id == assignment.Viewpoint.SiteId);
            if(!canSee){
                return (null, NotFound());
            }
            if(!_access.CanAssign(assignment.Device, assignment.Viewpoint.Site)){
                return (null, StatusCode(StatusCodes.Status403Forbidden));
            }
            return (assignment, null);
        }

        // Overlap / end-before-start violations from the database's constraints -> 409.
        private ActionResult? TrySave(){
            var error = _db.SaveAssignmentChanges();
            return error == null ? null : Conflict(new { error });
        }

        private object Summary(int id) =>
            _db.CameraAssignments
                .Where(a => a.Id == id)
                .Select(a => new {
                    a.Id, a.DeviceId, DeviceName = a.Device.Name, a.ViewpointId, ViewpointName = a.Viewpoint.Name,
                    a.Viewpoint.SiteId, SiteName = a.Viewpoint.Site.Name,
                    a.StartTime, a.EndTime, a.EndReason, a.CreatedAt
                })
                .First();
    }
}
