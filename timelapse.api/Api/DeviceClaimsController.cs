using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using timelapse.api.Helpers;
using timelapse.api.Services;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    // Camera claim codes (see DeviceClaim). Team admins make and cancel codes here; the camera
    // redeems one through Redeem, the only anonymous endpoint, which needs its device secret.
    [Route("api/DeviceClaims")]
    [ApiController]
    [Authorize]
    public class DeviceClaimsController : ControllerBase {

        // Long enough for a code made in the office to still work after the drive to site and a
        // camera with patchy signal getting its first connection in; short enough not to linger.
        static readonly TimeSpan ClaimLifetime = TimeSpan.FromHours(24);
        // Wrong codes a serial number may send before it's turned away for the rest of the hour.
        const int MaxFailuresPerSerialPerHour = 10;

        public DeviceClaimsController(AppDbContext db, AccessService access, IMemoryCache cache, ILogger<DeviceClaimsController> logger){
            _db = db;
            _access = access;
            _cache = cache;
            _logger = logger;
        }

        private readonly AppDbContext _db;
        private readonly AccessService _access;
        private readonly IMemoryCache _cache;
        private readonly ILogger _logger;

        // A team's codes from the last week (newest first), or one viewpoint's - for the website
        // to show what's waiting and what happened. Team admins and staff only.
        [HttpGet]
        public ActionResult<IEnumerable<object>> GetClaims([FromQuery] int teamId, [FromQuery] int? viewpointId = null){
            if(!_access.CanManageTeamContent(teamId)) return NotFound();
            var since = DateTime.UtcNow.AddDays(-7);
            var query = _db.DeviceClaims.Where(c => c.TeamId == teamId && c.CreatedAt >= since);
            if(viewpointId != null) query = query.Where(c => c.ViewpointId == viewpointId);
            var ids = query.OrderByDescending(c => c.CreatedAt).Select(c => c.Id).Take(50).ToList();
            return ids.Select(Summary).ToList();
        }

        [HttpGet("{id}")]
        public ActionResult<object> GetClaim(int id){
            var claim = _db.DeviceClaims.FirstOrDefault(c => c.Id == id);
            if(claim == null || !_access.CanManageTeamContent(claim.TeamId)) return NotFound();
            return Summary(id);
        }

        // New code for the team, optionally for a viewpoint on one of its sites. Needs Admin in
        // the team (the same as putting a camera on a viewpoint by hand).
        [HttpPost]
        public ActionResult<object> Create([FromBody] CreateDeviceClaimRequest request){
            var team = _db.Teams.FirstOrDefault(t => t.Id == request.TeamId);
            if(team == null || !_access.HasTeamRole(team.Id, TeamRole.Viewer)) return NotFound();
            if(!_access.CanManageTeamContent(team.Id)) return StatusCode(StatusCodes.Status403Forbidden);
            if(team.Archived) return BadRequest(new { error = "That team is archived." });

            if(request.ViewpointId != null){
                var viewpoint = _db.Viewpoints.Include(v => v.Site).FirstOrDefault(v => v.Id == request.ViewpointId);
                if(viewpoint == null || viewpoint.Site.TeamId != team.Id) return NotFound();
                if(!_access.CanManageSite(viewpoint.Site)) return StatusCode(StatusCodes.Status403Forbidden);
                if(viewpoint.Archived || viewpoint.Site.Archived){
                    return BadRequest(new { error = "That viewpoint or its site is archived." });
                }
            }

            // Codes are never reused, even long-expired ones, so a stale one can't come back to life.
            string code;
            do { code = DeviceClaimCode.Generate(); } while(_db.DeviceClaims.Any(c => c.Code == code));

            var now = DateTime.UtcNow;
            var claim = new DeviceClaim {
                Code = code,
                TeamId = team.Id,
                ViewpointId = request.ViewpointId,
                CreatedByUserId = _access.UserId,
                CreatedByStaff = _access.IsStaff,
                CreatedAt = now,
                ExpiresAt = now + ClaimLifetime,
            };
            _db.DeviceClaims.Add(claim);
            _db.SaveChanges();
            _logger.LogInformation("Device claim {ClaimId} created for team {TeamId}, viewpoint {ViewpointId}, by {UserId}", claim.Id, team.Id, claim.ViewpointId, _access.UserId);
            return Summary(claim.Id);
        }

        [HttpDelete("{id}")]
        public ActionResult<object> Cancel(int id){
            var claim = _db.DeviceClaims.FirstOrDefault(c => c.Id == id);
            if(claim == null || !_access.CanManageTeamContent(claim.TeamId)) return NotFound();
            if(claim.UsedAt != null) return Conflict(new { error = "A camera has already used that code." });
            if(claim.CancelledAt == null){
                claim.CancelledAt = DateTime.UtcNow;
                _db.SaveChanges();
                _logger.LogInformation("Device claim {ClaimId} cancelled by {UserId}", id, _access.UserId);
            }
            return Summary(id);
        }

        // The camera's side: it sends the code the installer typed on its setup page, with its
        // serial number and device secret. On success the camera is the team's (created if new),
        // on the code's viewpoint if it has one, and the response is the same {"device": ...} as a
        // config check, so the board applies its config straight away.
        //
        // Sending a code that this same camera has already used succeeds again - the board may
        // not have seen the first reply. Errors are {"error": "..."} for the board to show on its
        // setup page: 400 malformed, 404 unknown code, 410 expired/cancelled, 409 used by another
        // camera / camera belongs to another team / assignment clash, 401/403 device secret,
        // 429 too many wrong codes.
        [AllowAnonymous]
        [HttpPost("Redeem")]
        public ActionResult<object> Redeem([FromForm] RedeemDeviceClaimModel model,
                [FromHeader(Name = DeviceSecretHelper.Header)] string? deviceSecret,
                [FromHeader(Name = FirmwareReportHelper.VersionHeader)] string? firmwareVersion,
                [FromHeader(Name = FirmwareReportHelper.BoardHeader)] string? firmwareBoard){
            var serial = (model.SerialNumber ?? "").Trim();
            if(serial.Length == 0) return BadRequest(new { error = "No serial number." });

            var failureKey = "device-claim-failures:" + serial;
            if(_cache.TryGetValue(failureKey, out int failures) && failures >= MaxFailuresPerSerialPerHour){
                _logger.LogWarning("Device claim from {SerialNumber} refused - too many wrong codes", serial);
                return StatusCode(StatusCodes.Status429TooManyRequests, new { error = "Too many wrong codes - try again in an hour." });
            }

            var code = DeviceClaimCode.Normalise(model.Code);
            var claim = code == null ? null : _db.DeviceClaims
                .Include(c => c.Team)
                .Include(c => c.Viewpoint).ThenInclude(v => v!.Site)
                .FirstOrDefault(c => c.Code == code);
            if(claim == null){
                _cache.Set(failureKey, failures + 1, TimeSpan.FromHours(1));
                _logger.LogInformation("Device claim from {SerialNumber}: unknown code", serial);
                return code == null
                    ? BadRequest(new { error = "That isn't a valid code - it's 8 letters and numbers." })
                    : NotFound(new { error = "Unknown code - check it against the website." });
            }

            var device = _db.Devices.FirstOrDefault(d => d.SerialNumber == serial);

            if(device != null){
                var denied = DeviceSecretHelper.Check(device, deviceSecret, _logger, "DeviceClaims/Redeem");
                if(denied != null){
                    var message = denied is UnauthorizedResult
                        ? "The camera didn't send its device secret."
                        : "This serial number belongs to a different board (device secret mismatch).";
                    return Refuse(claim, serial, StatusCodes.Status403Forbidden, message);
                }
            } else if(string.IsNullOrEmpty(deviceSecret) || deviceSecret.Length < 32){
                return Refuse(claim, serial, StatusCodes.Status401Unauthorized, "The camera didn't send its device secret.");
            }

            // Already used by this camera: the board probably missed the reply - answer again.
            if(claim.UsedAt != null){
                if(device != null && claim.DeviceId == device.Id){
                    _db.SaveChanges();
                    return Success(device, claim);
                }
                return Refuse(claim, serial, StatusCodes.Status409Conflict, "That code has already been used by another camera.");
            }
            if(claim.CancelledAt != null){
                return Refuse(claim, serial, StatusCodes.Status410Gone, "That code was cancelled on the website.");
            }
            if(claim.ExpiresAt <= DateTime.UtcNow){
                return Refuse(claim, serial, StatusCodes.Status410Gone, "That code has expired - make a new one on the website.");
            }
            if(claim.Team.Archived){
                return Refuse(claim, serial, StatusCodes.Status410Gone, "That code's team has been archived.");
            }
            if(claim.Viewpoint != null && (claim.Viewpoint.Archived || claim.Viewpoint.Site.Archived)){
                return Refuse(claim, serial, StatusCodes.Status410Gone, "That code's viewpoint or site has been archived.");
            }
            if(device != null && device.OwnerTeamId != null && device.OwnerTeamId != claim.TeamId && !claim.CreatedByStaff){
                return Refuse(claim, serial, StatusCodes.Status409Conflict,
                    "This camera belongs to another team. Ask Venari to move it.");
            }

            var now = DateTime.UtcNow;
            using(var tx = _db.Database.BeginTransaction()){
                bool created = device == null;
                if(device == null){
                    device = new Device {
                        SerialNumber = serial,
                        Name = serial,
                        ShortDescription = "",
                        Description = "",
                    };
                    _db.Devices.Add(device);
                    _db.SaveChanges();   // for its Id
                    DeviceSecretHelper.Check(device, deviceSecret, _logger, "DeviceClaims/Redeem");
                }
                int? previousOwner = device.OwnerTeamId;
                device.OwnerTeamId = claim.TeamId;
                if(device.Retired){
                    device.Retired = false;
                    _logger.LogInformation("Device {DeviceId} un-retired by claim {ClaimId}", device.Id, claim.Id);
                }
                _db.UnregisteredDevices.RemoveRange(_db.UnregisteredDevices.Where(u => u.SerialNumber == serial));

                if(claim.Viewpoint != null){
                    var (_, conflict) = _db.AddAssignment(device, claim.Viewpoint, now, "", claim.CreatedByUserId);
                    var error = conflict ?? _db.SaveAssignmentChanges();
                    if(error != null){
                        tx.Rollback();
                        _db.ChangeTracker.Clear();
                        claim = _db.DeviceClaims.First(c => c.Id == claim.Id);
                        return Refuse(claim, serial, StatusCodes.Status409Conflict, error);
                    }
                }

                claim.UsedAt = now;
                claim.DeviceId = device.Id;
                DeviceContactHelper.Record(device, _logger, firmwareVersion, firmwareBoard);
                _db.SaveChanges();
                tx.Commit();

                _logger.LogInformation("Device claim {ClaimId} redeemed by {SerialNumber}: device {DeviceId} ({Created}), owner team {FromTeamId} -> {ToTeamId}, viewpoint {ViewpointId}",
                    claim.Id, serial, device.Id, created ? "new" : "existing", previousOwner, claim.TeamId, claim.ViewpointId);
            }
            return Success(device, claim);
        }

        // --- Helpers ---

        // Turned away with the code found - recorded on it, so the website can show why.
        private ObjectResult Refuse(DeviceClaim claim, string serial, int status, string error){
            claim.LastError = error;
            claim.LastErrorAt = DateTime.UtcNow;
            claim.LastErrorSerialNumber = serial;
            _db.SaveChanges();
            _logger.LogInformation("Device claim {ClaimId} refused for {SerialNumber}: {Error}", claim.Id, serial, error);
            return StatusCode(status, new { error });
        }

        private ActionResult<object> Success(Device device, DeviceClaim claim) => new {
            device,
            claim = new {
                TeamName = claim.Team.Name,
                SiteName = claim.Viewpoint?.Site.Name,
                ViewpointName = claim.Viewpoint?.Name,
            }
        };

        private object Summary(int id){
            var now = DateTime.UtcNow;
            var c = _db.DeviceClaims
                .Where(c => c.Id == id)
                .Select(c => new {
                    c.Id, c.Code, c.TeamId, TeamName = c.Team.Name,
                    c.ViewpointId, ViewpointName = c.Viewpoint != null ? c.Viewpoint.Name : null,
                    SiteId = c.Viewpoint != null ? (int?)c.Viewpoint.SiteId : null,
                    SiteName = c.Viewpoint != null ? c.Viewpoint.Site.Name : null,
                    c.CreatedAt, c.ExpiresAt, c.CancelledAt, c.UsedAt,
                    c.DeviceId, DeviceName = c.Device != null ? c.Device.Name : null,
                    c.LastError, c.LastErrorAt, c.LastErrorSerialNumber,
                })
                .First();
            var status = c.UsedAt != null ? "Used"
                : c.CancelledAt != null ? "Cancelled"
                : c.ExpiresAt <= now ? "Expired"
                : "Waiting";
            return new {
                c.Id, Code = DeviceClaimCode.Display(c.Code), Status = status,
                c.TeamId, c.TeamName, c.ViewpointId, c.ViewpointName, c.SiteId, c.SiteName,
                c.CreatedAt, c.ExpiresAt, c.CancelledAt, c.UsedAt, c.DeviceId, c.DeviceName,
                c.LastError, c.LastErrorAt, c.LastErrorSerialNumber,
            };
        }
    }

    public class CreateDeviceClaimRequest {
        public int TeamId {get; set;}
        public int? ViewpointId {get; set;}
    }

    // No [Required]: a missing field should get the {"error": ...} body the board shows, not
    // [ApiController]'s validation response.
    public class RedeemDeviceClaimModel {
        public string? SerialNumber {get; set;}
        public string? Code {get; set;}
    }
}
