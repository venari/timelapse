using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using timelapse.api.ExternalImagery;
using timelapse.api.Helpers;
using timelapse.api.Services;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api
{
    public class ExternalFeedRequest
    {
        public int? TeamId { get; set; }
        public string? Name { get; set; }
        public string? SourceType { get; set; }
        public Dictionary<string, string>? Settings { get; set; }
        // Secret fields: a value replaces what's stored; missing or blank keeps it.
        public Dictionary<string, string>? Secrets { get; set; }
        // Secret fields to remove.
        public List<string>? ClearSecrets { get; set; }
        public int? PollIntervalS { get; set; }
        public bool? Enabled { get; set; }
    }

    public class ExternalFeedTestRequest : ExternalFeedRequest
    {
        // Testing changes to a saved feed: its stored secrets fill in any left blank.
        public int? FeedId { get; set; }
    }

    // External imagery feeds (see ExternalFeed). Anyone who can see a feed's camera can see the
    // feed; team admins (of the camera's owner team) can add, change and remove them.
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ExternalFeedsController : ControllerBase
    {
        public const int MaxPollIntervalS = 7 * 24 * 3600;
        private const int MaxNameLength = 200;

        private readonly AppDbContext _db;
        private readonly AccessService _access;
        private readonly ImagerySourceRegistry _sources;
        private readonly FeedSecretProtector _secrets;
        private readonly OverlayTextReader _overlayReader;
        private readonly ILogger<ExternalFeedsController> _logger;

        public ExternalFeedsController(AppDbContext db, AccessService access, ImagerySourceRegistry sources,
            FeedSecretProtector secrets, OverlayTextReader overlayReader, ILogger<ExternalFeedsController> logger)
        {
            _overlayReader = overlayReader;
            _db = db;
            _access = access;
            _sources = sources;
            _secrets = secrets;
            _logger = logger;
        }

        // The kinds of source this server can fetch from, with their form fields.
        [HttpGet("Sources")]
        public ActionResult<IEnumerable<SourceDescriptor>> GetSources() =>
            _sources.All.Select(s => s.Descriptor).OrderBy(d => d.Name).ToList();

        [HttpGet]
        public async Task<ActionResult<IEnumerable<object>>> GetFeeds([FromQuery] int? teamId, CancellationToken cancellationToken)
        {
            var deviceIds = _access.VisibleDevices(_db.Devices).Select(d => d.Id);
            var feeds = await _db.ExternalFeeds
                .Include(f => f.Device).ThenInclude(d => d.OwnerTeam)
                .Where(f => deviceIds.Contains(f.DeviceId) && (teamId == null || f.Device.OwnerTeamId == teamId))
                .OrderBy(f => f.Device.Name)
                .ToListAsync(cancellationToken);
            return feeds.Select(ToDto).ToList();
        }

        [HttpGet("{id}")]
        public ActionResult<object> GetFeed(int id)
        {
            var feed = FindVisible(id);
            return feed == null ? NotFound() : ToDto(feed);
        }

        [HttpPost]
        public ActionResult<object> Create([FromBody] ExternalFeedRequest request)
        {
            if (request.TeamId is not int teamId)
            {
                return BadRequest(new { error = "Choose the team the feed belongs to." });
            }
            var team = _db.Teams.FirstOrDefault(t => t.Id == teamId);
            if (team == null || !_access.CanManageTeamContent(teamId))
            {
                return Forbid();
            }
            if (team.Archived)
            {
                return BadRequest(new { error = "The team is archived." });
            }
            var source = _sources.Find(request.SourceType);
            if (source == null)
            {
                return BadRequest(new { error = "Choose a source type." });
            }

            var name = request.Name?.Trim() ?? "";
            var plain = FeedSettingsValidator.PlainSettings(source, request.Settings);
            var secrets = FeedSettingsValidator.MergeSecrets(source, new Dictionary<string, string>(), request.Secrets, null);
            var interval = request.PollIntervalS ?? 900;
            var errors = Validate(source, name, plain, secrets, interval);
            if (errors.Count > 0)
            {
                return BadRequest(new { error = string.Join(" ", errors), errors });
            }

            // The feed's camera. Its serial number never reaches a board; it's only unique.
            var device = new Device
            {
                Name = name,
                SerialNumber = "feed-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
                ShortDescription = source.Descriptor.Name,
                Description = "",
                OwnerTeamId = teamId,
            };
            var feed = new ExternalFeed
            {
                Device = device,
                SourceType = source.Descriptor.Type,
                Settings = FeedSettingsValidator.ToJson(plain),
                Secrets = _secrets.Protect(secrets),
                PollIntervalS = interval,
                Enabled = request.Enabled ?? true,
                NextPollAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow,
            };
            _db.ExternalFeeds.Add(feed);
            _db.SaveChanges();
            _logger.LogInformation("External feed {FeedId} ({SourceType}) created as device {DeviceId} for team {TeamId}",
                feed.Id, feed.SourceType, device.Id, teamId);
            return ToDto(feed);
        }

        [HttpPut("{id}")]
        public ActionResult<object> Update(int id, [FromBody] ExternalFeedRequest request)
        {
            var feed = FindVisible(id);
            if (feed == null)
            {
                return NotFound();
            }
            if (!_access.CanManageDevice(feed.Device))
            {
                return Forbid();
            }
            var source = _sources.Find(request.SourceType ?? feed.SourceType);
            if (source == null)
            {
                return BadRequest(new { error = "Choose a source type." });
            }

            Dictionary<string, string> storedSecrets;
            try
            {
                storedSecrets = _secrets.Unprotect(feed.Secrets);
            }
            catch (ImagerySourceException)
            {
                // Unreadable: the edit has to supply them again.
                storedSecrets = new Dictionary<string, string>();
            }
            var sameSource = string.Equals(source.Descriptor.Type, feed.SourceType, StringComparison.OrdinalIgnoreCase);
            var name = request.Name?.Trim() ?? feed.Device.Name;
            var plain = request.Settings != null
                ? FeedSettingsValidator.PlainSettings(source, request.Settings)
                : sameSource ? FeedSettingsValidator.ParseJson(feed.Settings) : new Dictionary<string, string>();
            var secrets = FeedSettingsValidator.MergeSecrets(source, sameSource ? storedSecrets : new Dictionary<string, string>(),
                request.Secrets, request.ClearSecrets);
            var interval = request.PollIntervalS ?? feed.PollIntervalS;
            var errors = Validate(source, name, plain, secrets, interval);
            if (errors.Count > 0)
            {
                return BadRequest(new { error = string.Join(" ", errors), errors });
            }

            var newSettings = FeedSettingsValidator.ToJson(plain);
            var newSecrets = _secrets.Protect(secrets);
            var settingsChanged = !sameSource || newSettings != feed.Settings
                || !secrets.OrderBy(kv => kv.Key).SequenceEqual(storedSecrets.OrderBy(kv => kv.Key));
            var wasEnabled = feed.Enabled;

            feed.Device.Name = name;
            feed.Device.ShortDescription = source.Descriptor.Name;
            feed.SourceType = source.Descriptor.Type;
            feed.Settings = newSettings;
            feed.Secrets = newSecrets;
            feed.PollIntervalS = interval;
            feed.Enabled = request.Enabled ?? feed.Enabled;
            if (settingsChanged)
            {
                // A different source or address: start afresh, and try it straight away rather
                // than waiting out a failure backoff.
                feed.State = null;
                feed.RecentClockOffsets = null;
                feed.ConsecutiveFailures = 0;
                feed.LastError = null;
                feed.NextPollAt = DateTime.UtcNow;
            }
            else if (feed.Enabled && !wasEnabled)
            {
                feed.NextPollAt = DateTime.UtcNow;
            }
            else if (feed.ConsecutiveFailures == 0 && feed.LastPollAt is DateTime last)
            {
                // A new interval applies from the last poll, not the one after next.
                var next = last.AddSeconds(interval);
                feed.NextPollAt = next < DateTime.UtcNow ? DateTime.UtcNow : next;
            }
            _db.SaveChanges();
            _logger.LogInformation("External feed {FeedId} updated (settings changed: {Changed})", feed.Id, settingsChanged);
            return ToDto(feed);
        }

        // Removes the feed. Its camera - with its photos, placements and events - stays, retired.
        [HttpDelete("{id}")]
        public ActionResult Delete(int id)
        {
            var feed = FindVisible(id);
            if (feed == null)
            {
                return NotFound();
            }
            if (!_access.CanManageDevice(feed.Device))
            {
                return Forbid();
            }
            feed.Device.Retired = true;
            _db.ExternalFeeds.Remove(feed);
            _db.SaveChanges();
            _logger.LogInformation("External feed {FeedId} removed; device {DeviceId} retired", id, feed.DeviceId);
            return NoContent();
        }

        // Poll at the worker's next check (within about 15 seconds), whatever the schedule says.
        [HttpPost("{id}/PollNow")]
        public ActionResult<object> PollNow(int id)
        {
            var feed = FindVisible(id);
            if (feed == null)
            {
                return NotFound();
            }
            if (!_access.CanManageDevice(feed.Device))
            {
                return Forbid();
            }
            if (!feed.Enabled)
            {
                return BadRequest(new { error = "The feed is paused." });
            }
            feed.NextPollAt = DateTime.UtcNow;
            _db.SaveChanges();
            return ToDto(feed);
        }

        // Fetches once with the given settings and shows what came back, storing nothing - for
        // checking an address and credentials before saving.
        [HttpPost("Test")]
        public async Task<ActionResult<object>> Test([FromBody] ExternalFeedTestRequest request, CancellationToken cancellationToken)
        {
            ExternalFeed? feed = null;
            if (request.FeedId is int feedId)
            {
                feed = FindVisible(feedId);
                if (feed == null)
                {
                    return NotFound();
                }
                if (!_access.CanManageDevice(feed.Device))
                {
                    return Forbid();
                }
            }
            else if (request.TeamId is not int teamId || !_access.CanManageTeamContent(teamId))
            {
                return Forbid();
            }

            var source = _sources.Find(request.SourceType ?? feed?.SourceType);
            if (source == null)
            {
                return BadRequest(new { error = "Choose a source type." });
            }
            var sameSource = feed != null && string.Equals(source.Descriptor.Type, feed.SourceType, StringComparison.OrdinalIgnoreCase);

            try
            {
                var stored = sameSource ? StoredSecretsOrNone(feed!.Secrets) : new Dictionary<string, string>();
                var plain = FeedSettingsValidator.PlainSettings(source, request.Settings);
                var secrets = FeedSettingsValidator.MergeSecrets(source, stored, request.Secrets, request.ClearSecrets);
                var errors = Validate(source, "test", plain, secrets, source.Descriptor.MinPollIntervalS);
                if (errors.Count > 0)
                {
                    return new { ok = false, error = string.Join(" ", errors) };
                }

                var started = DateTime.UtcNow;
                var result = await source.FetchAsync(new FeedConfig(plain, secrets), null, cancellationToken);
                var first = result.Images.FirstOrDefault();
                if (first == null)
                {
                    return new { ok = true, imageCount = 0, note = result.Note ?? "The source had no photos.", elapsedMs = Elapsed(started) };
                }
                var normalised = ImageIngest.NormaliseToJpeg(first.Bytes);
                if (normalised == null)
                {
                    return new { ok = false, error = $"What came back ({first.Bytes.Length} bytes) isn't an image this server can read. JPEG, PNG and WebP work." };
                }
                var thumbnail = ImageIngest.Thumbnail(normalised.Value.Jpeg);
                // What time the photo would be stored with, and why.
                var config = new FeedConfig(plain, secrets);
                object time;
                if (OverlayTimeFields.Enabled(config))
                {
                    var overlay = OverlayTime.Read(_overlayReader, config, normalised.Value.Jpeg, started);
                    var suggestion = ClockSuggestion.FromOne(overlay.ClockOffset, config.Get(OverlayTimeFields.ClockKey, "none"),
                        OverlayTime.FindZone(config.Get(OverlayTimeFields.TimeZoneKey, OverlayTimeFields.DefaultTimeZone)));
                    time = new { source = "overlay", utc = overlay.Utc ?? first.CapturedAt ?? started, fromImage = overlay.Utc != null,
                        textRead = overlay.TextRead, localTime = overlay.LocalTime, note = overlay.Note, clockSuggestion = suggestion?.Message };
                }
                else
                {
                    time = new { source = first.CapturedAt != null ? "source" : "fetched", utc = first.CapturedAt ?? started, fromImage = false,
                        textRead = (string?)null, localTime = (DateTime?)null, note = (string?)null, clockSuggestion = (string?)null };
                }
                return new
                {
                    ok = true,
                    imageCount = result.Images.Count,
                    bytes = first.Bytes.Length,
                    width = normalised.Value.Width,
                    height = normalised.Value.Height,
                    capturedAt = first.CapturedAt,
                    note = result.Note,
                    elapsedMs = Elapsed(started),
                    time,
                    preview = thumbnail == null ? null : "data:image/jpeg;base64," + Convert.ToBase64String(thumbnail),
                };
            }
            catch (ImagerySourceException ex)
            {
                return new { ok = false, error = ex.Message };
            }
        }

        // For a web page feed's picker: fetches the page (with the form's authentication and
        // headers) and lists the images on it, each with a selector that picks it out. The
        // browser shows them straight from their own addresses.
        [HttpPost("FindImages")]
        public async Task<ActionResult<object>> FindImages([FromBody] ExternalFeedTestRequest request, CancellationToken cancellationToken)
        {
            ExternalFeed? feed = null;
            if (request.FeedId is int feedId)
            {
                feed = FindVisible(feedId);
                if (feed == null)
                {
                    return NotFound();
                }
                if (!_access.CanManageDevice(feed.Device))
                {
                    return Forbid();
                }
            }
            else if (request.TeamId is not int teamId || !_access.CanManageTeamContent(teamId))
            {
                return Forbid();
            }
            if (_sources.Find(request.SourceType) is not WebPageImagerySource source)
            {
                return BadRequest(new { error = "Finding images only works for web page feeds." });
            }
            var sameSource = feed != null && string.Equals(source.Descriptor.Type, feed.SourceType, StringComparison.OrdinalIgnoreCase);
            var plain = FeedSettingsValidator.PlainSettings(source, request.Settings);
            var secrets = FeedSettingsValidator.MergeSecrets(source, sameSource ? StoredSecretsOrNone(feed!.Secrets) : new Dictionary<string, string>(),
                request.Secrets, request.ClearSecrets);
            var config = new FeedConfig(plain, secrets);
            if (!Uri.TryCreate(config.Get("pageUrl").Trim(), UriKind.Absolute, out var pageUrl) || pageUrl.Scheme is not ("http" or "https"))
            {
                return new { ok = false, error = "Enter the web page's address (starting https://) first." };
            }
            try
            {
                var (finalUrl, images) = await source.FindImagesAsync(config, cancellationToken);
                return new
                {
                    ok = true,
                    pageUrl = finalUrl.AbsoluteUri,
                    images,
                    note = images.Count == 0
                        ? "No images in the page's HTML. The page may add them with JavaScript, which this can't run - look for the image's own address and use the Image URL source instead."
                        : null,
                };
            }
            catch (ImagerySourceException ex)
            {
                return new { ok = false, error = ex.Message };
            }
        }

        private static long Elapsed(DateTime started) => (long)(DateTime.UtcNow - started).TotalMilliseconds;

        private List<string> Validate(IImagerySource source, string name, IReadOnlyDictionary<string, string> plain,
            IReadOnlyDictionary<string, string> secrets, int interval)
        {
            var errors = new List<string>();
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add("Give the feed a name.");
            }
            else if (name.Length > MaxNameLength)
            {
                errors.Add("The name is too long.");
            }
            var min = source.Descriptor.MinPollIntervalS;
            if (interval < min || interval > MaxPollIntervalS)
            {
                errors.Add($"The polling interval must be between {min} seconds and 7 days.");
            }

            var defaults = source.Descriptor.Fields.Where(f => f.Default != null).ToDictionary(f => f.Key, f => f.Default!);
            string Value(string key) =>
                plain.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v) ? v
                : secrets.TryGetValue(key, out var s) && !string.IsNullOrEmpty(s) ? s
                : defaults.GetValueOrDefault(key, "");
            errors.AddRange(FeedSettingsValidator.Validate(source, Value));
            if (errors.Count == 0)
            {
                var effective = source.Descriptor.Fields.ToDictionary(f => f.Key, f => Value(f.Key));
                var config = new FeedConfig(effective, new Dictionary<string, string>());
                errors.AddRange(source.Validate(config));
                errors.AddRange(OverlayTime.Validate(config));
            }
            return errors;
        }

        private static ClockSuggestion.Suggestion? ClockSuggestionFor(ExternalFeed feed)
        {
            var settings = FeedSettingsValidator.ParseJson(feed.Settings);
            if (settings.GetValueOrDefault(OverlayTimeFields.TimestampKey) != OverlayTimeFields.OverlayValue)
            {
                return null;
            }
            var zone = OverlayTime.FindZone(settings.GetValueOrDefault(OverlayTimeFields.TimeZoneKey) is { Length: > 0 } z ? z : OverlayTimeFields.DefaultTimeZone);
            var clock = settings.GetValueOrDefault(OverlayTimeFields.ClockKey) is { Length: > 0 } c ? c : "none";
            return ClockSuggestion.FromHistory(feed.RecentClockOffsets, clock, zone);
        }

        private ExternalFeed? FindVisible(int id)
        {
            var feed = _db.ExternalFeeds
                .Include(f => f.Device).ThenInclude(d => d.OwnerTeam)
                .FirstOrDefault(f => f.Id == id);
            return feed != null && _access.CanViewDevice(feed.Device) ? feed : null;
        }

        private object ToDto(ExternalFeed feed)
        {
            var source = _sources.Find(feed.SourceType);
            var canManage = _access.CanManageDevice(feed.Device);
            return new
            {
                feed.Id,
                feed.DeviceId,
                feed.Device.Name,
                TeamId = feed.Device.OwnerTeamId,
                TeamName = feed.Device.OwnerTeam?.Name,
                feed.SourceType,
                SourceName = source?.Descriptor.Name ?? feed.SourceType,
                // Settings can hold addresses of a team's private equipment - only for its admins.
                Settings = canManage ? FeedSettingsValidator.ParseJson(feed.Settings) : new Dictionary<string, string>(),
                SecretsSet = canManage ? _secrets.SetKeys(feed.Secrets) : new List<string>(),
                feed.PollIntervalS,
                feed.Enabled,
                Retired = feed.Device.Retired,
                feed.NextPollAt,
                feed.LastPollAt,
                feed.LastSuccessAt,
                feed.LastImageAt,
                feed.LastError,
                feed.LastImageTimeNote,
                ClockSuggestion = ClockSuggestionFor(feed)?.Message,
                feed.ConsecutiveFailures,
                // The latest photo, as a sample to draw areas on (e.g. where the time is shown).
                LatestImageId = _db.Images.Where(i => i.DeviceId == feed.DeviceId).OrderByDescending(i => i.Timestamp).Select(i => (int?)i.Id).FirstOrDefault(),
                feed.CreatedAt,
                CanManage = canManage,
            };
        }

        // A feed's saved credentials, or none if they can't be decrypted (saved under other
        // encryption keys) - the request then has to supply them again.
        private Dictionary<string, string> StoredSecretsOrNone(string? stored)
        {
            try
            {
                return _secrets.Unprotect(stored);
            }
            catch (ImagerySourceException)
            {
                return new Dictionary<string, string>();
            }
        }
    }
}
