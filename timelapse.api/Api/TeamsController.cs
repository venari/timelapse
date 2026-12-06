using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using timelapse.api.Data;
using timelapse.api.Services;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    // Teams and their projects. Member management (invites, roles) comes with the team admin UI.
    [Route("api")]
    [ApiController]
    [Authorize]
    public class TeamsController : ControllerBase {

        public TeamsController(AppDbContext appDbContext, AccessService access){
            _db = appDbContext;
            _access = access;
        }

        private readonly AppDbContext _db;
        private readonly AccessService _access;

        // The user's teams (Venari staff: every team), with their role in each.
        [HttpGet("Teams")]
        public ActionResult<IEnumerable<object>> GetTeams([FromQuery] bool includeArchived = false){
            var teamIds = _access.TeamIds();
            var teams = _db.Teams
                .Where(t => _access.IsStaff || teamIds.Contains(t.Id))
                .Where(t => includeArchived || !t.Archived)
                .OrderBy(t => t.Name)
                .Select(t => new {
                    t.Id, t.Name, t.Archived, t.CreatedAt,
                    MemberCount = t.Members.Count,
                    SiteCount = t.Sites.Count(s => !s.Archived),
                    DeviceCount = t.Devices.Count(d => !d.Retired)
                })
                .ToList();
            return teams.Select(t => (object)new {
                t.Id, t.Name, t.Archived, t.CreatedAt, t.MemberCount, t.SiteCount, t.DeviceCount,
                MyRole = _access.TeamRoles.TryGetValue(t.Id, out var role) ? role.ToString() : null
            }).ToList();
        }

        [HttpPost("Teams")]
        [Authorize(Roles = DbInitializer.RoleName_Admin)]
        public ActionResult<object> CreateTeam([FromBody] TeamRequest request){
            var team = new Team { Name = request.Name.Trim() };
            _db.Teams.Add(team);
            _db.SaveChanges();
            return new { team.Id, team.Name, team.Archived, team.CreatedAt };
        }

        [HttpPut("Teams/{id}")]
        public ActionResult<object> UpdateTeam(int id, [FromBody] TeamRequest request){
            var team = _db.Teams.FirstOrDefault(t => t.Id == id);
            if(team == null || !_access.HasTeamRole(id, TeamRole.Viewer)){
                return NotFound();
            }
            if(!_access.HasTeamRole(id, TeamRole.Owner)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            team.Name = request.Name.Trim();
            team.Archived = request.Archived;
            _db.SaveChanges();
            return new { team.Id, team.Name, team.Archived, team.CreatedAt };
        }

        // --- Projects ---

        [HttpGet("Projects")]
        public ActionResult<IEnumerable<object>> GetProjects([FromQuery] int? teamId = null, [FromQuery] bool includeArchived = false){
            var query = _access.VisibleProjects(_db.Projects);
            if(teamId != null){
                query = query.Where(p => p.TeamId == teamId);
            }
            var projects = query
                .Where(p => includeArchived || !p.Archived)
                .OrderBy(p => p.Name)
                .Select(p => new {
                    p.Id, p.TeamId, TeamName = p.Team.Name, p.Name, p.Description, p.Archived,
                    SiteCount = p.Sites.Count(s => !s.Archived)
                })
                .ToList();
            return projects.Select(p => (object)new {
                p.Id, p.TeamId, p.TeamName, p.Name, p.Description, p.Archived, p.SiteCount,
                CanManage = _access.CanManageTeamContent(p.TeamId)
            }).ToList();
        }

        [HttpPost("Projects")]
        public ActionResult<object> CreateProject([FromBody] ProjectRequest request){
            if(!_db.Teams.Any(t => t.Id == request.TeamId) || !_access.HasTeamRole(request.TeamId, TeamRole.Viewer)){
                return NotFound();
            }
            if(!_access.CanManageTeamContent(request.TeamId)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            var project = new Project {
                TeamId = request.TeamId,
                Name = request.Name.Trim(),
                Description = request.Description ?? ""
            };
            _db.Projects.Add(project);
            _db.SaveChanges();
            return new { project.Id, project.TeamId, project.Name, project.Description, project.Archived };
        }

        [HttpPut("Projects/{id}")]
        public ActionResult<object> UpdateProject(int id, [FromBody] ProjectRequest request){
            var project = _access.VisibleProjects(_db.Projects).FirstOrDefault(p => p.Id == id);
            if(project == null){
                return NotFound();
            }
            if(!_access.CanManageTeamContent(project.TeamId)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            project.Name = request.Name.Trim();
            project.Description = request.Description ?? "";
            project.Archived = request.Archived;
            _db.SaveChanges();
            return new { project.Id, project.TeamId, project.Name, project.Description, project.Archived };
        }

        // Its sites stay, just ungrouped (sites.project_id is ON DELETE SET NULL).
        [HttpDelete("Projects/{id}")]
        public ActionResult DeleteProject(int id){
            var project = _access.VisibleProjects(_db.Projects).FirstOrDefault(p => p.Id == id);
            if(project == null){
                return NotFound();
            }
            if(!_access.CanManageTeamContent(project.TeamId)){
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            _db.Projects.Remove(project);
            _db.SaveChanges();
            return Ok();
        }
    }
}
