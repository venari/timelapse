using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using timelapse.api.ExternalImagery;
using timelapse.api.Services;
using timelapse.api.Storage;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api
{
    public class StorageLocationRequest
    {
        public int? TeamId { get; set; }
        public string? Name { get; set; }
        public string? Provider { get; set; }
        public Dictionary<string, string>? Settings { get; set; }
        // Secret fields: a value replaces what's stored; missing or blank keeps it.
        public Dictionary<string, string>? Secrets { get; set; }
    }

    public class StorageVerifyRequest : StorageLocationRequest
    {
        // Checking changes to a saved location: its stored secrets fill in any left blank.
        public int? LocationId { get; set; }
    }

    public class StorageAssignRequest
    {
        public int TeamId { get; set; }
        // "team", "project" or "site".
        public string Level { get; set; } = "";
        // The project or site (ignored for "team").
        public int? Id { get; set; }
        // Null: inherit (for a team: the platform's storage).
        public int? StorageLocationId { get; set; }
    }

    // Teams' own photo storage (see StorageLocation): team admins add locations, with credentials
    // checked by a real write and read before they're saved, and choose which one the team, each
    // project and each site uses. Credentials never come back out.
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class StorageLocationsController : ControllerBase
    {
        private const int MaxNameLength = 200;
        private static readonly TimeSpan VerifyTimeout = TimeSpan.FromSeconds(45);

        private readonly AppDbContext _db;
        private readonly AccessService _access;
        private readonly StorageProviderRegistry _providers;
        private readonly StorageSecretProtector _secrets;
        private readonly ImageStorage _storage;
        private readonly ILogger<StorageLocationsController> _logger;

        public StorageLocationsController(AppDbContext db, AccessService access, StorageProviderRegistry providers,
            StorageSecretProtector secrets, ImageStorage storage, ILogger<StorageLocationsController> logger)
        {
            _db = db;
            _access = access;
            _providers = providers;
            _secrets = secrets;
            _storage = storage;
            _logger = logger;
        }

        [HttpGet("Providers")]
        public IEnumerable<SourceDescriptor> Providers() => _providers.All.Select(p => p.Descriptor);

        // Everything the team page's storage card shows: the team's locations, and which one the
        // team, its projects and its sites use.
        [HttpGet("Team/{teamId}")]
        public async Task<ActionResult<object>> ForTeam(int teamId)
        {
            if (!_access.HasTeamRole(teamId, TeamRole.Viewer))
            {
                return NotFound();
            }
            if (!_access.CanManageTeamContent(teamId))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            var team = await _db.Teams.Where(t => t.Id == teamId).Select(t => new { t.Id, t.StorageLocationId }).FirstOrDefaultAsync();
            if (team == null)
            {
                return NotFound();
            }
            var locations = await _db.StorageLocations.Where(l => l.TeamId == teamId).OrderBy(l => l.Name).ToListAsync();
            var ids = locations.Select(l => l.Id).ToList();
            var imageCounts = await _db.Images.Where(i => i.StorageLocationId != null && ids.Contains(i.StorageLocationId.Value))
                .GroupBy(i => i.StorageLocationId!.Value).Select(g => new { Id = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Id, g => g.Count);
            var projects = await _db.Projects.Where(p => p.TeamId == teamId && !p.Archived).OrderBy(p => p.Name)
                .Select(p => new { p.Id, p.Name, p.StorageLocationId }).ToListAsync();
            var sites = await _db.Sites.Where(s => s.TeamId == teamId && !s.Archived).OrderBy(s => s.Name)
                .Select(s => new { s.Id, s.Name, s.ProjectId, s.StorageLocationId }).ToListAsync();
            return new
            {
                TeamStorageLocationId = team.StorageLocationId,
                Locations = locations.Select(l => Dto(l, imageCounts.GetValueOrDefault(l.Id))),
                Projects = projects,
                Sites = sites,
            };
        }

        // Tries a configuration without saving it.
        [HttpPost("Verify")]
        public async Task<ActionResult<object>> Verify([FromBody] StorageVerifyRequest request)
        {
            StorageLocation? existing = null;
            if (request.LocationId is int locationId)
            {
                existing = await _db.StorageLocations.FirstOrDefaultAsync(l => l.Id == locationId);
                if (existing == null || !_access.CanManageTeamContent(existing.TeamId))
                {
                    return NotFound();
                }
                request.TeamId = existing.TeamId;
            }
            if (request.TeamId is not int teamId || !_access.CanManageTeamContent(teamId))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            var prepared = Prepare(request, existing);
            if (prepared.Error != null)
            {
                return new { ok = false, message = prepared.Error, warning = (string?)null };
            }
            var result = await RunVerify(prepared.Provider!, prepared.Config!);
            return new { ok = result.Ok, message = result.Message, warning = result.Warning };
        }

        [HttpPost]
        public async Task<ActionResult<object>> Create([FromBody] StorageLocationRequest request)
        {
            if (request.TeamId is not int teamId || !await _db.Teams.AnyAsync(t => t.Id == teamId) || !_access.HasTeamRole(teamId, TeamRole.Viewer))
            {
                return NotFound();
            }
            if (!_access.CanManageTeamContent(teamId))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            var name = (request.Name ?? "").Trim();
            if (name == "" || name.Length > MaxNameLength)
            {
                return BadRequest(new { error = "Give the storage a name (up to 200 characters)." });
            }
            var prepared = Prepare(request, null);
            if (prepared.Error != null)
            {
                return BadRequest(new { error = prepared.Error });
            }
            var verified = await RunVerify(prepared.Provider!, prepared.Config!);
            if (!verified.Ok)
            {
                return BadRequest(new { error = verified.Message });
            }
            var location = new StorageLocation
            {
                TeamId = teamId,
                Name = name,
                Provider = prepared.Provider!.Descriptor.Type,
                Settings = FeedSettingsValidator.ToJson(prepared.Plain!),
                Secrets = _secrets.Protect(prepared.Secrets!),
                VerifiedAt = DateTime.UtcNow,
            };
            _db.StorageLocations.Add(location);
            await _db.SaveChangesAsync();
            _logger.LogInformation("Storage location {StorageLocationId} ({Provider}) added for team {TeamId}", location.Id, location.Provider, teamId);
            return new { location = Dto(location, 0), warning = verified.Warning };
        }

        // Changing a location: its name, or its credentials - checked again before they're saved.
        // Once photos are stored there, where it points (bucket, container, folder) is fixed:
        // moving it would strand them. Make a new location instead.
        [HttpPut("{id}")]
        public async Task<ActionResult<object>> Update(int id, [FromBody] StorageLocationRequest request)
        {
            var location = await _db.StorageLocations.FirstOrDefaultAsync(l => l.Id == id);
            if (location == null || !_access.HasTeamRole(location.TeamId, TeamRole.Viewer))
            {
                return NotFound();
            }
            if (!_access.CanManageTeamContent(location.TeamId))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            var name = (request.Name ?? location.Name).Trim();
            if (name == "" || name.Length > MaxNameLength)
            {
                return BadRequest(new { error = "Give the storage a name (up to 200 characters)." });
            }
            request.Provider ??= location.Provider;
            var prepared = Prepare(request, location);
            if (prepared.Error != null)
            {
                return BadRequest(new { error = prepared.Error });
            }
            var imageCount = await _db.Images.CountAsync(i => i.StorageLocationId == id);
            if (imageCount > 0)
            {
                var oldProvider = _providers.Find(location.Provider);
                string? oldIdentity = null;
                try
                {
                    oldIdentity = oldProvider?.Identity(_storage.Config(location));
                }
                catch (Exception ex) when (ex is StorageException or FormatException or ArgumentException or UriFormatException)
                {
                    // Unreadable old settings: nothing to compare with.
                }
                if (!string.Equals(prepared.Provider!.Descriptor.Type, location.Provider, StringComparison.OrdinalIgnoreCase)
                    || (oldIdentity != null && oldIdentity != prepared.Provider.Identity(prepared.Config!)))
                {
                    return BadRequest(new { error = $"{imageCount} photo(s) are stored here, so it must keep pointing at the same place - only the name and credentials can change. To use other storage, add it as a new storage location and switch to that." });
                }
            }
            var verified = await RunVerify(prepared.Provider!, prepared.Config!);
            if (!verified.Ok)
            {
                return BadRequest(new { error = verified.Message });
            }
            location.Name = name;
            location.Provider = prepared.Provider!.Descriptor.Type;
            location.Settings = FeedSettingsValidator.ToJson(prepared.Plain!);
            location.Secrets = _secrets.Protect(prepared.Secrets!);
            location.VerifiedAt = DateTime.UtcNow;
            location.LastError = null;
            location.LastErrorAt = null;
            await _db.SaveChangesAsync();
            _storage.Forget(location.Id);
            return new { location = Dto(location, imageCount), warning = verified.Warning };
        }

        // Only a location nothing uses: no photos stored in it, and not chosen anywhere.
        [HttpDelete("{id}")]
        public async Task<ActionResult> Delete(int id)
        {
            var location = await _db.StorageLocations.FirstOrDefaultAsync(l => l.Id == id);
            if (location == null || !_access.HasTeamRole(location.TeamId, TeamRole.Viewer))
            {
                return NotFound();
            }
            if (!_access.CanManageTeamContent(location.TeamId))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            var images = await _db.Images.CountAsync(i => i.StorageLocationId == id);
            if (images > 0)
            {
                return Conflict(new { error = $"{images} photo(s) are stored here, and they're read from it - it can't be removed." });
            }
            if (await _db.Teams.AnyAsync(t => t.StorageLocationId == id) || await _db.Projects.AnyAsync(p => p.StorageLocationId == id)
                || await _db.Sites.AnyAsync(s => s.StorageLocationId == id))
            {
                return Conflict(new { error = "It's still chosen for the team, a project or a site - choose something else there first." });
            }
            _db.StorageLocations.Remove(location);
            await _db.SaveChangesAsync();
            _storage.Forget(id);
            return NoContent();
        }

        // Chooses the storage for the team, a project or a site. New photos go there from now
        // on; photos already taken stay where they are.
        [HttpPut("Assign")]
        public async Task<ActionResult> Assign([FromBody] StorageAssignRequest request)
        {
            if (!_access.HasTeamRole(request.TeamId, TeamRole.Viewer))
            {
                return NotFound();
            }
            if (!_access.CanManageTeamContent(request.TeamId))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }
            if (request.StorageLocationId is int locationId
                && !await _db.StorageLocations.AnyAsync(l => l.Id == locationId && l.TeamId == request.TeamId))
            {
                return BadRequest(new { error = "That storage location doesn't belong to this team." });
            }
            switch (request.Level)
            {
                case "team":
                    var team = await _db.Teams.FirstOrDefaultAsync(t => t.Id == request.TeamId);
                    if (team == null) return NotFound();
                    team.StorageLocationId = request.StorageLocationId;
                    break;
                case "project":
                    var project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == request.Id && p.TeamId == request.TeamId);
                    if (project == null) return NotFound();
                    project.StorageLocationId = request.StorageLocationId;
                    break;
                case "site":
                    var site = await _db.Sites.FirstOrDefaultAsync(s => s.Id == request.Id && s.TeamId == request.TeamId);
                    if (site == null) return NotFound();
                    site.StorageLocationId = request.StorageLocationId;
                    break;
                default:
                    return BadRequest(new { error = "Level must be team, project or site." });
            }
            await _db.SaveChangesAsync();
            _logger.LogInformation("Storage for {Level} {Id} of team {TeamId} set to {StorageLocationId}",
                request.Level, request.Id ?? request.TeamId, request.TeamId, request.StorageLocationId?.ToString() ?? "inherit");
            return NoContent();
        }

        private record Prepared(string? Error, IStorageProvider? Provider = null, FeedConfig? Config = null,
            Dictionary<string, string>? Plain = null, Dictionary<string, string>? Secrets = null);

        // The submitted settings checked and split into plain and secret halves, with stored
        // secrets filling any left blank (when editing the same provider's location).
        private Prepared Prepare(StorageLocationRequest request, StorageLocation? existing)
        {
            var provider = _providers.Find(request.Provider ?? "");
            if (provider == null)
            {
                return new Prepared("Choose the kind of storage.");
            }
            Dictionary<string, string> stored;
            try
            {
                stored = existing != null && string.Equals(existing.Provider, provider.Descriptor.Type, StringComparison.OrdinalIgnoreCase)
                    ? _secrets.Unprotect(existing.Secrets)
                    : new Dictionary<string, string>();
            }
            catch (StorageException)
            {
                // Unreadable (saved under other encryption keys - e.g. by a local API sharing this
                // database): treat as not set, so entering them again repairs the location.
                stored = new Dictionary<string, string>();
            }
            var plain = FeedSettingsValidator.PlainSettings(provider.Descriptor, request.Settings);
            var secrets = FeedSettingsValidator.MergeSecrets(provider.Descriptor, stored, request.Secrets, null);
            var config = new FeedConfig(plain, secrets);
            string Value(string key)
            {
                var field = provider.Descriptor.Fields.First(f => f.Key == key);
                var v = config.Get(key);
                return v == "" ? field.Default ?? "" : v;
            }
            var errors = FeedSettingsValidator.Validate(provider.Descriptor, Value);
            if (errors.Count == 0)
            {
                errors.AddRange(provider.Validate(config));
            }
            if (errors.Count > 0)
            {
                return new Prepared(string.Join(" ", errors));
            }
            return new Prepared(null, provider, config, plain, secrets);
        }

        private async Task<ImageStorage.VerifyResult> RunVerify(IStorageProvider provider, FeedConfig config)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
            timeout.CancelAfter(VerifyTimeout);
            try
            {
                return await _storage.VerifyAsync(provider, config, timeout.Token);
            }
            catch (OperationCanceledException) when (!HttpContext.RequestAborted.IsCancellationRequested)
            {
                return new ImageStorage.VerifyResult(false, $"No answer from the storage within {VerifyTimeout.TotalSeconds:0} seconds.", null);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or UriFormatException or InvalidOperationException)
            {
                return new ImageStorage.VerifyResult(false, $"The settings couldn't be used: {ex.Message}", null);
            }
        }

        private object Dto(StorageLocation l, int imageCount) => new
        {
            l.Id,
            l.TeamId,
            l.Name,
            l.Provider,
            ProviderName = _providers.Find(l.Provider)?.Descriptor.Name ?? l.Provider,
            Settings = FeedSettingsValidator.ParseJson(l.Settings),
            SecretsSet = _secrets.SetKeys(l.Secrets),
            l.VerifiedAt,
            l.LastError,
            l.LastErrorAt,
            ImageCount = imageCount,
        };
    }
}
