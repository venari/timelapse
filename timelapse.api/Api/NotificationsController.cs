using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using timelapse.api.Services;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    // None: no emails. All: every event in the team. Sites: only events at SiteIds.
    public enum EventSubscriptionMode { None, All, Sites }

    public record EventSubscriptionRequest(EventSubscriptionMode Mode, List<int>? SiteIds);

    // The signed-in user's event email subscriptions (see EventSubscription), one setting per team
    // they belong to. Only their own - nobody can subscribe someone else.
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class NotificationsController : ControllerBase{

        public NotificationsController(AppDbContext db, AccessService access, ILogger<NotificationsController> logger){
            _db = db;
            _access = access;
            _logger = logger;
        }

        private readonly AppDbContext _db;
        private readonly AccessService _access;
        private readonly ILogger _logger;

        [HttpGet("EventSubscriptions")]
        public async Task<ActionResult<IEnumerable<object>>> GetEventSubscriptions(){
            var userId = _access.UserId;
            if(userId == null) return Unauthorized();

            var teams = await _db.TeamMembers
                .Where(m => m.UserId == userId && !m.Team.Archived)
                .Select(m => new { m.Team.Id, m.Team.Name })
                .OrderBy(t => t.Name)
                .ToListAsync();
            var teamIds = teams.Select(t => t.Id).ToList();
            var subscriptions = await _db.EventSubscriptions
                .Where(s => s.UserId == userId && teamIds.Contains(s.TeamId))
                .ToListAsync();
            var subscribedSiteIds = subscriptions.Where(s => s.SiteId != null).Select(s => s.SiteId!.Value).ToHashSet();
            // Live sites, plus any archived one still subscribed to, so it can be unticked.
            var sites = await _db.Sites
                .Where(s => teamIds.Contains(s.TeamId) && (!s.Archived || subscribedSiteIds.Contains(s.Id)))
                .OrderBy(s => s.Name)
                .Select(s => new { s.Id, s.TeamId, s.Name, s.Archived })
                .ToListAsync();

            return teams.Select(t => {
                var mine = subscriptions.Where(s => s.TeamId == t.Id).ToList();
                var mode = mine.Any(s => s.SiteId == null) ? EventSubscriptionMode.All
                    : mine.Count > 0 ? EventSubscriptionMode.Sites
                    : EventSubscriptionMode.None;
                return (object)new {
                    TeamId = t.Id,
                    TeamName = t.Name,
                    Mode = mode,
                    SiteIds = mine.Where(s => s.SiteId != null).Select(s => s.SiteId!.Value).ToList(),
                    Sites = sites.Where(s => s.TeamId == t.Id).Select(s => new { s.Id, s.Name, s.Archived }).ToList(),
                };
            }).ToList();
        }

        // Replaces the user's subscriptions for one team.
        [HttpPut("EventSubscriptions/{teamId}")]
        public async Task<ActionResult> SetEventSubscription(int teamId, EventSubscriptionRequest request){
            var userId = _access.UserId;
            if(userId == null) return Unauthorized();
            if(!await _db.TeamMembers.AnyAsync(m => m.TeamId == teamId && m.UserId == userId && !m.Team.Archived)){
                return NotFound();
            }

            var siteIds = (request.SiteIds ?? new()).Distinct().ToList();
            if(request.Mode == EventSubscriptionMode.Sites){
                if(siteIds.Count == 0){
                    return BadRequest(new { error = "Choose at least one site, or turn notifications off." });
                }
                var teamSiteCount = await _db.Sites.CountAsync(s => s.TeamId == teamId && siteIds.Contains(s.Id));
                if(teamSiteCount != siteIds.Count){
                    return BadRequest(new { error = "Some of those sites aren't in this team." });
                }
            }

            _db.EventSubscriptions.RemoveRange(_db.EventSubscriptions.Where(s => s.UserId == userId && s.TeamId == teamId));
            switch(request.Mode){
                case EventSubscriptionMode.All:
                    _db.EventSubscriptions.Add(new EventSubscription { UserId = userId, TeamId = teamId });
                    break;
                case EventSubscriptionMode.Sites:
                    _db.EventSubscriptions.AddRange(siteIds.Select(id => new EventSubscription { UserId = userId, TeamId = teamId, SiteId = id }));
                    break;
            }
            await _db.SaveChangesAsync();
            _logger.LogInformation("Event notifications for team {TeamId} set to {SubscriptionMode} ({SiteCount} sites)",
                teamId, request.Mode, request.Mode == EventSubscriptionMode.Sites ? siteIds.Count : 0);
            return NoContent();
        }
    }
}
