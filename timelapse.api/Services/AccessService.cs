using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using timelapse.api.Data;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.Services
{
    // Who can see and change what, for the logged-in user making this request. Every
    // user-facing endpoint goes through this - the board-facing ones (anonymous, keyed by serial
    // number) don't.
    //
    // - Venari staff (Identity role "Admin") can see and do everything.
    // - Otherwise access comes from team membership (TeamMember.Role, Viewer < Member < Admin <
    //   Owner):
    //   - A camera's owner team (Device.OwnerTeamId) sees the camera itself - config, telemetry,
    //     logs - and all of its images. Changing it needs Admin.
    //   - A site's team sees the site, its viewpoints, the imagery of whatever camera was
    //     assigned to each viewpoint *during that assignment* (so a camera leased in from another
    //     team shows nothing from before or after), and the events there.
    //   - An event on a camera that was in maintenance (no viewpoint) belongs to the owner team.
    //
    // Checks return false rather than throwing; controllers turn that into 404 (not 403), so
    // ids of other teams' things don't confirm they exist.
    public class AccessService
    {
        public AccessService(AppDbContext db, IHttpContextAccessor httpContextAccessor)
        {
            _db = db;
            _user = httpContextAccessor.HttpContext?.User ?? new ClaimsPrincipal();
        }

        private readonly AppDbContext _db;
        private readonly ClaimsPrincipal _user;
        private Dictionary<int, TeamRole>? _teamRoles;

        public string? UserId => _user.FindFirstValue(ClaimTypes.NameIdentifier);

        public bool IsStaff => _user.IsInRole(DbInitializer.RoleName_Admin);

        // Team id -> this user's role there. Loaded once per request.
        public IReadOnlyDictionary<int, TeamRole> TeamRoles
        {
            get
            {
                if (_teamRoles == null)
                {
                    var userId = UserId;
                    _teamRoles = userId == null
                        ? new Dictionary<int, TeamRole>()
                        : _db.TeamMembers
                            .Where(m => m.UserId == userId && !m.Team.Archived)
                            .ToDictionary(m => m.TeamId, m => m.Role);
                }
                return _teamRoles;
            }
        }

        // Teams where the user has at least this role - for use inside LINQ queries.
        public List<int> TeamIds(TeamRole atLeast = TeamRole.Viewer) =>
            TeamRoles.Where(kv => kv.Value >= atLeast).Select(kv => kv.Key).ToList();

        public bool HasTeamRole(int? teamId, TeamRole atLeast) =>
            IsStaff || (teamId != null && TeamRoles.TryGetValue(teamId.Value, out var role) && role >= atLeast);

        // --- Devices (the camera itself: config, telemetry, logs, all its images) ---

        public IQueryable<Device> VisibleDevices(IQueryable<Device> devices)
        {
            if (IsStaff) return devices;
            var teamIds = TeamIds();
            return devices.Where(d => d.OwnerTeamId != null && teamIds.Contains(d.OwnerTeamId.Value));
        }

        public bool CanViewDevice(Device device) => HasTeamRole(device.OwnerTeamId, TeamRole.Viewer);
        public bool CanManageDevice(Device device) => HasTeamRole(device.OwnerTeamId, TeamRole.Admin);

        // Loads the device only if the user may see it (null otherwise - treat as not found).
        public Device? FindVisibleDevice(int deviceId) =>
            VisibleDevices(_db.Devices).FirstOrDefault(d => d.Id == deviceId);

        // --- Sites, viewpoints, projects ---

        public IQueryable<Site> VisibleSites(IQueryable<Site> sites)
        {
            if (IsStaff) return sites;
            var teamIds = TeamIds();
            return sites.Where(s => teamIds.Contains(s.TeamId));
        }

        public IQueryable<Viewpoint> VisibleViewpoints(IQueryable<Viewpoint> viewpoints)
        {
            if (IsStaff) return viewpoints;
            var teamIds = TeamIds();
            return viewpoints.Where(v => teamIds.Contains(v.Site.TeamId));
        }

        public IQueryable<Project> VisibleProjects(IQueryable<Project> projects)
        {
            if (IsStaff) return projects;
            var teamIds = TeamIds();
            return projects.Where(p => teamIds.Contains(p.TeamId));
        }

        public bool CanManageSite(Site site) => HasTeamRole(site.TeamId, TeamRole.Admin);
        public bool CanManageTeamContent(int teamId) => HasTeamRole(teamId, TeamRole.Admin);

        // --- Camera assignments ---

        // Putting a camera on (or taking it off) a viewpoint: needs Admin in the site's team AND
        // control of the camera (Admin in its owner team). For a camera leased into another
        // team's site that's normally Venari staff.
        public bool CanAssign(Device device, Site site) =>
            IsStaff || (CanManageDevice(device) && CanManageSite(site));

        // --- Images ---

        // An image is visible to the camera's owner team, or to the team of a site whose
        // assignment (for that camera) covers the image's timestamp.
        public bool CanViewImage(Image image)
        {
            if (IsStaff) return true;
            var teamIds = TeamIds();
            if (teamIds.Count == 0) return false;
            return _db.Devices.Any(d => d.Id == image.DeviceId && d.OwnerTeamId != null && teamIds.Contains(d.OwnerTeamId.Value))
                || _db.CameraAssignments.Any(a => a.DeviceId == image.DeviceId
                    && a.StartTime <= image.Timestamp
                    && (a.EndTime == null || a.EndTime > image.Timestamp)
                    && teamIds.Contains(a.Viewpoint.Site.TeamId));
        }

        // --- Events ---

        public IQueryable<Event> VisibleEvents(IQueryable<Event> events)
        {
            if (IsStaff) return events;
            var teamIds = TeamIds();
            return events.Where(e =>
                (e.ViewpointId != null && teamIds.Contains(e.Viewpoint!.Site.TeamId))
                || (e.ViewpointId == null && e.Device.OwnerTeamId != null && teamIds.Contains(e.Device.OwnerTeamId.Value)));
        }

        // The team an event belongs to: its viewpoint's site's team, or for an event with no
        // viewpoint (camera in maintenance), the camera's owner team.
        public int? EventTeamId(int? viewpointId, int deviceId)
        {
            if (viewpointId != null)
            {
                return _db.Viewpoints.Where(v => v.Id == viewpointId).Select(v => (int?)v.Site.TeamId).FirstOrDefault();
            }
            return _db.Devices.Where(d => d.Id == deviceId).Select(d => d.OwnerTeamId).FirstOrDefault();
        }

        public bool CanEditEvent(int? viewpointId, int deviceId) =>
            HasTeamRole(EventTeamId(viewpointId, deviceId), TeamRole.Member);
    }
}
