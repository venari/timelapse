using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using timelapse.api.Areas.Identity.Data;
using timelapse.api.Helpers;
using timelapse.api.Services;
using timelapse.Services;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    // A team's people: members and their roles, and invitations.
    //
    // Who can change whom (staff count as Owner everywhere):
    // - Owners can do anything, including making other owners.
    // - Admins manage Members and Viewers: invite as, promote/demote between, and remove them -
    //   not other Admins or Owners, and they can't make anyone an Admin.
    // - Anyone can leave a team.
    // - A team never loses its last Owner (promote someone else first).
    //
    // Inviting someone who already has an account adds them at once and emails them; otherwise
    // they get an emailed link to set a password. The link is never shown to the inviter - it
    // creates an account for that address, so only whoever reads that inbox may use it.
    [Route("api")]
    [ApiController]
    [Authorize]
    public class TeamMembersController : ControllerBase {

        public TeamMembersController(AppDbContext db, AccessService access, UserManager<AppUser> userManager,
            SignInManager<AppUser> signInManager, IEmailSender emailSender, IConfiguration configuration,
            IWebHostEnvironment environment, ILogger<TeamMembersController> logger){
            _db = db;
            _access = access;
            _userManager = userManager;
            _signInManager = signInManager;
            _emailSender = emailSender;
            _configuration = configuration;
            _environment = environment;
            _logger = logger;
        }

        private static readonly TimeSpan InviteLifetime = TimeSpan.FromDays(14);

        private readonly AppDbContext _db;
        private readonly AccessService _access;
        private readonly UserManager<AppUser> _userManager;
        private readonly SignInManager<AppUser> _signInManager;
        private readonly IEmailSender _emailSender;
        private readonly IConfiguration _configuration;
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger _logger;

        // --- Rules ---

        private TeamRole? MyRole(int teamId) =>
            _access.IsStaff ? TeamRole.Owner : _access.TeamRoles.TryGetValue(teamId, out var r) ? r : null;

        // May the current user hand out / take away / change someone holding `role`?
        private bool CanManageRole(int teamId, TeamRole role) => MyRole(teamId) switch {
            TeamRole.Owner => true,
            TeamRole.Admin => role < TeamRole.Admin,
            _ => false
        };

        private IEnumerable<TeamRole> AssignableRoles(int teamId) =>
            Enum.GetValues<TeamRole>().Where(r => CanManageRole(teamId, r));

        private bool IsLastOwner(int teamId, TeamMember member) =>
            member.Role == TeamRole.Owner &&
            !_db.TeamMembers.Any(m => m.TeamId == teamId && m.UserId != member.UserId && m.Role == TeamRole.Owner);

        private ActionResult? TeamNotVisible(int teamId, out Team? team){
            team = _db.Teams.FirstOrDefault(t => t.Id == teamId);
            return team == null || MyRole(teamId) == null ? NotFound() : null;
        }

        // --- Team page ---

        // Everything the team page needs: the team, its members, and (for those who manage
        // members) pending invites and which roles they can give.
        [HttpGet("Teams/{id}")]
        public ActionResult<object> GetTeam(int id){
            if(TeamNotVisible(id, out var team) is { } notFound) return notFound;

            var me = _access.UserId;
            var members = _db.TeamMembers
                .Where(m => m.TeamId == id)
                .Join(_db.Set<AppUser>(), m => m.UserId, u => u.Id, (m, u) => new { m.UserId, u.Email, m.Role, m.CreatedAt })
                .ToList()
                .OrderByDescending(m => m.Role).ThenBy(m => m.Email)
                .Select(m => new {
                    m.UserId, m.Email, Role = m.Role.ToString(), m.CreatedAt,
                    IsMe = m.UserId == me,
                    CanManage = m.UserId != me && CanManageRole(id, m.Role)
                })
                .ToList();

            var canManageMembers = AssignableRoles(id).Any();
            var now = DateTime.UtcNow;
            var invites = canManageMembers
                ? _db.TeamInvites
                    .Where(i => i.TeamId == id && i.AcceptedAt == null && i.RevokedAt == null)
                    .OrderBy(i => i.Email)
                    .ToList()
                    .Select(i => (object)new {
                        i.Id, i.Email, Role = i.Role.ToString(), i.CreatedAt, i.ExpiresAt,
                        Expired = i.ExpiresAt <= now,
                        CanManage = CanManageRole(id, i.Role)
                    })
                    .ToList()
                : new List<object>();

            return new {
                team!.Id, team.Name, team.Archived, team.CreatedAt,
                MyRole = _access.TeamRoles.TryGetValue(id, out var role) ? role.ToString() : null,
                CanRename = MyRole(id) == TeamRole.Owner,
                CanManageMembers = canManageMembers,
                // Team admins (and staff) can make camera claim codes - see DeviceClaimsController.
                CanAddCameras = _access.CanManageTeamContent(id) && !team.Archived,
                // Choosing where photos are stored, with the credentials that takes (see StorageLocation).
                CanManageStorage = _access.CanManageTeamContent(id),
                AssignableRoles = AssignableRoles(id).Select(r => r.ToString()),
                Members = members,
                Invites = invites,
                SiteCount = _db.Sites.Count(s => s.TeamId == id && !s.Archived),
                DeviceCount = _db.Devices.Count(d => d.OwnerTeamId == id && !d.Retired)
            };
        }

        // --- Members ---

        [HttpPut("Teams/{id}/Members/{userId}")]
        public ActionResult ChangeRole(int id, string userId, [FromBody] MemberRoleRequest request){
            if(TeamNotVisible(id, out _) is { } notFound) return notFound;
            var member = _db.TeamMembers.FirstOrDefault(m => m.TeamId == id && m.UserId == userId);
            if(member == null) return NotFound();
            if(member.Role == request.Role) return NoContent();

            if(!CanManageRole(id, member.Role) || !CanManageRole(id, request.Role)){
                return Problem403("You can't change this person's role to that.");
            }
            if(IsLastOwner(id, member)){
                return Conflict(new { error = "A team needs at least one owner - make someone else an owner first." });
            }
            member.Role = request.Role;
            _db.SaveChanges();
            _logger.LogInformation("Team {TeamId}: {UserId} role -> {Role} by {By}", id, userId, request.Role, _access.UserId);
            return NoContent();
        }

        // Remove someone - or yourself (leave the team).
        [HttpDelete("Teams/{id}/Members/{userId}")]
        public ActionResult RemoveMember(int id, string userId){
            if(TeamNotVisible(id, out _) is { } notFound) return notFound;
            var member = _db.TeamMembers.FirstOrDefault(m => m.TeamId == id && m.UserId == userId);
            if(member == null) return NotFound();

            if(userId != _access.UserId && !CanManageRole(id, member.Role)){
                return Problem403("You can't remove this person.");
            }
            if(IsLastOwner(id, member)){
                return Conflict(new { error = "A team needs at least one owner - make someone else an owner first." });
            }
            _db.TeamMembers.Remove(member);
            _db.SaveChanges();
            _logger.LogInformation("Team {TeamId}: removed {UserId} by {By}", id, userId, _access.UserId);
            return NoContent();
        }

        // --- Invites ---

        [HttpPost("Teams/{id}/Invites")]
        public async Task<ActionResult<object>> Invite(int id, [FromBody] InviteRequest request){
            if(TeamNotVisible(id, out var team) is { } notFound) return notFound;
            if(!CanManageRole(id, request.Role)){
                return Problem403("You can't invite people with that role.");
            }
            var email = request.Email.Trim();
            var inviter = User.Identity?.Name ?? "Someone";

            var existing = await _userManager.FindByEmailAsync(email);
            if(existing != null){
                if(_db.TeamMembers.Any(m => m.TeamId == id && m.UserId == existing.Id)){
                    return Conflict(new { error = $"{existing.Email} is already in {team!.Name}." });
                }
                _db.TeamMembers.Add(new TeamMember { TeamId = id, UserId = existing.Id, Role = request.Role });
                _db.SaveChanges();
                _logger.LogInformation("Team {TeamId}: added existing user {UserId} as {Role} by {By}", id, existing.Id, request.Role, _access.UserId);

                var link = Request.PublicUrl(_configuration, "/dashboard");
                var sent = await _emailSender.TrySendEmailAsync(_logger, existing.Email!, $"You've been added to {team!.Name} on {BrandedEmail.Product}",
                    new BrandedEmail($"You've been added to {team.Name}")
                        .ParagraphHtml(
                            $"{Enc(inviter)} has added you to <b>{Enc(team.Name)}</b> on {Enc(BrandedEmail.Product)} as {Enc(RoleDescription(request.Role))}.",
                            $"{inviter} has added you to {team.Name} on {BrandedEmail.Product} as {RoleDescription(request.Role)}.")
                        .Paragraph("Sign in with your existing account to see the team's sites.")
                        .Button($"Open {BrandedEmail.Product}", link));
                return new { added = true, emailSent = sent };
            }

            // Re-inviting replaces any earlier invite for the same address.
            var now = DateTime.UtcNow;
            foreach(var old in _db.TeamInvites.Where(i => i.TeamId == id && i.Email.ToLower() == email.ToLower() && i.AcceptedAt == null && i.RevokedAt == null)){
                old.RevokedAt = now;
            }
            var (token, hash) = NewToken();
            var invite = new TeamInvite {
                TeamId = id, Email = email, Role = request.Role, TokenHash = hash,
                InvitedByUserId = _access.UserId, CreatedAt = now, ExpiresAt = now + InviteLifetime
            };
            _db.TeamInvites.Add(invite);
            _db.SaveChanges();
            _logger.LogInformation("Team {TeamId}: invited {Email} as {Role} by {By}", id, email, request.Role, _access.UserId);

            var emailSent = await SendInvite(invite, team!, token, inviter);
            return new { invited = true, emailSent, inviteId = invite.Id };
        }

        // New link (the old one stops working) and a fresh 14 days.
        [HttpPost("Invites/{inviteId}/Resend")]
        public async Task<ActionResult<object>> ResendInvite(int inviteId){
            var invite = _db.TeamInvites.Include(i => i.Team).FirstOrDefault(i => i.Id == inviteId && i.AcceptedAt == null && i.RevokedAt == null);
            if(invite == null || MyRole(invite.TeamId) == null) return NotFound();
            if(!CanManageRole(invite.TeamId, invite.Role)) return Problem403("You can't manage this invite.");

            var (token, hash) = NewToken();
            invite.TokenHash = hash;
            invite.ExpiresAt = DateTime.UtcNow + InviteLifetime;
            _db.SaveChanges();
            var emailSent = await SendInvite(invite, invite.Team, token, User.Identity?.Name ?? "Someone");
            return new { emailSent };
        }

        [HttpDelete("Invites/{inviteId}")]
        public ActionResult RevokeInvite(int inviteId){
            var invite = _db.TeamInvites.FirstOrDefault(i => i.Id == inviteId && i.AcceptedAt == null && i.RevokedAt == null);
            if(invite == null || MyRole(invite.TeamId) == null) return NotFound();
            if(!CanManageRole(invite.TeamId, invite.Role)) return Problem403("You can't manage this invite.");
            invite.RevokedAt = DateTime.UtcNow;
            _db.SaveChanges();
            return NoContent();
        }

        // --- Accepting (anonymous: the token is the credential) ---

        [AllowAnonymous]
        [HttpGet("Invites/Token/{token}")]
        public async Task<ActionResult<object>> GetInvite(string token){
            var invite = FindPendingInvite(token);
            if(invite == null){
                return NotFound(new { error = "This invitation has expired, been replaced by a newer one, or already been used." });
            }
            var hasAccount = await _userManager.FindByEmailAsync(invite.Email) != null;
            return new { invite.Email, TeamName = invite.Team.Name, Role = invite.Role.ToString(), invite.ExpiresAt, HasAccount = hasAccount };
        }

        [AllowAnonymous]
        [HttpPost("Invites/Token/{token}/Accept")]
        public async Task<ActionResult<object>> AcceptInvite(string token, [FromBody] AcceptInviteRequest request){
            var invite = FindPendingInvite(token);
            if(invite == null){
                return NotFound(new { error = "This invitation has expired, been replaced by a newer one, or already been used." });
            }

            var user = await _userManager.FindByEmailAsync(invite.Email);
            var created = false;
            if(user == null){
                if(string.IsNullOrEmpty(request.Password)){
                    return BadRequest(new { error = "Choose a password." });
                }
                // The link reached this inbox, so the address is confirmed.
                user = new AppUser { UserName = invite.Email, Email = invite.Email, EmailConfirmed = true };
                var result = await _userManager.CreateAsync(user, request.Password);
                if(!result.Succeeded){
                    return BadRequest(new { error = string.Join(" ", result.Errors.Select(e => e.Description)) });
                }
                created = true;
            }

            if(!_db.TeamMembers.Any(m => m.TeamId == invite.TeamId && m.UserId == user.Id)){
                _db.TeamMembers.Add(new TeamMember { TeamId = invite.TeamId, UserId = user.Id, Role = invite.Role });
            }
            invite.AcceptedAt = DateTime.UtcNow;
            _db.SaveChanges();
            _logger.LogInformation("Team {TeamId}: invite {InviteId} accepted by {UserId} (new account: {Created})", invite.TeamId, invite.Id, user.Id, created);

            // Sign in only a brand-new account (its password was just set here). An existing
            // account still signs in normally - the link alone isn't a login for it.
            if(created){
                await _signInManager.SignInAsync(user, isPersistent: false);
            }
            return new { signedIn = created, teamId = invite.TeamId, teamName = invite.Team.Name };
        }

        // --- Helpers ---

        private TeamInvite? FindPendingInvite(string token){
            var hash = Hash(token);
            var invite = _db.TeamInvites.Include(i => i.Team).FirstOrDefault(i => i.TokenHash == hash);
            return invite != null && invite.IsPending(DateTime.UtcNow) && !invite.Team.Archived ? invite : null;
        }

        private static (string token, string hash) NewToken(){
            var token = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            return (token, Hash(token));
        }

        private static string Hash(string token) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

        private static string Base64UrlEncode(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private async Task<bool> SendInvite(TeamInvite invite, Team team, string token, string inviter){
            var link = Request.PublicUrl(_configuration, $"/invite/{token}");
            var sent = await _emailSender.TrySendEmailAsync(_logger, invite.Email, $"You're invited to {team.Name} on {BrandedEmail.Product}",
                new BrandedEmail($"You're invited to {team.Name}")
                    .ParagraphHtml(
                        $"{Enc(inviter)} has invited you to join <b>{Enc(team.Name)}</b> on {Enc(BrandedEmail.Product)} as {Enc(RoleDescription(invite.Role))}.",
                        $"{inviter} has invited you to join {team.Name} on {BrandedEmail.Product} as {RoleDescription(invite.Role)}.")
                    .Paragraph("Accept the invitation to choose a password and get started.")
                    .Button("Accept the invitation", link)
                    .SmallPrint($"The link works once and expires on {invite.ExpiresAt:d MMMM yyyy}. If you weren't expecting this, you can ignore it."));
            if(!sent && _environment.IsDevelopment()){
                // Local dev usually has no SendGrid key - log the link so invites can be tried out.
                _logger.LogWarning("DEV ONLY - invite link for {Email}: {Link}", invite.Email, link);
            }
            return sent;
        }

        private static string RoleDescription(TeamRole role) => role switch {
            TeamRole.Owner => "an owner",
            TeamRole.Admin => "an admin",
            TeamRole.Member => "a member",
            _ => "a viewer"
        };

        private static string Enc(string s) => HtmlEncoder.Default.Encode(s);

        private ObjectResult Problem403(string message) =>
            StatusCode(StatusCodes.Status403Forbidden, new { error = message });
    }
}
