using timelapse.api.Storage;
using System.Threading.Channels;
using Humanizer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SkiaSharp;
using timelapse.api.Helpers;
using timelapse.core.models;
using timelapse.infrastructure;
using timelapse.Services;

namespace timelapse.api.Services
{
    // A new event to email subscribers about (see EventSubscription). BaseUrl is the site's public
    // address, taken from the request that created the event, for the links in the email.
    public record EventNotificationRequest(int EventId, string BaseUrl);

    // Events waiting to be emailed about. EventController queues them so creating an event doesn't
    // wait for image downloads and email sends; EventNotificationWorker sends them. In memory only:
    // an app restart in the seconds between an event being created and its emails going out loses
    // them (logged when queued, so it can be spotted).
    public class EventNotificationQueue
    {
        private readonly Channel<EventNotificationRequest> _channel = Channel.CreateUnbounded<EventNotificationRequest>();

        public void Enqueue(EventNotificationRequest request) => _channel.Writer.TryWrite(request);

        public IAsyncEnumerable<EventNotificationRequest> ReadAllAsync(CancellationToken cancellationToken) =>
            _channel.Reader.ReadAllAsync(cancellationToken);
    }

    public class EventNotificationWorker : BackgroundService
    {
        private readonly EventNotificationQueue _queue;
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<EventNotificationWorker> _logger;

        public EventNotificationWorker(EventNotificationQueue queue, IServiceScopeFactory scopes, ILogger<EventNotificationWorker> logger)
        {
            _queue = queue;
            _scopes = scopes;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await foreach (var request in _queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<EventNotificationService>().SendAsync(request, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // One bad event mustn't stop the worker for the ones after it.
                    _logger.LogError(ex, "Event {EventId}: sending notifications failed", request.EventId);
                }
            }
        }
    }

    public class EventNotificationService
    {
        // Pictures per email, and how big: small enough that three keep an email well under 1 MB.
        private const int MaxImages = 3;
        private const int ImageWidth = 640;
        private const int JpegQuality = 75;

        private readonly AppDbContext _db;
        private readonly IEmailSender _emailSender;
        private readonly ImageStorage _storage;
        private readonly ILogger<EventNotificationService> _logger;

        public EventNotificationService(AppDbContext db, IEmailSender emailSender, ImageStorage storage,
            ILogger<EventNotificationService> logger)
        {
            _db = db;
            _emailSender = emailSender;
            _storage = storage;
            _logger = logger;
        }

        public async Task SendAsync(EventNotificationRequest request, CancellationToken cancellationToken)
        {
            var ev = await _db.Events
                .Include(e => e.Device)
                .Include(e => e.Viewpoint).ThenInclude(v => v!.Site).ThenInclude(s => s.Team)
                .Include(e => e.EventTypes)
                .FirstOrDefaultAsync(e => e.Id == request.EventId, cancellationToken);
            if (ev == null)
            {
                _logger.LogWarning("Event {EventId}: gone before its notifications were sent", request.EventId);
                return;
            }

            // The team it belongs to - its site's, or for a camera in maintenance, the camera owner's
            // (same rule as AccessService.EventTeamId).
            var site = ev.Viewpoint?.Site;
            var teamId = site?.TeamId ?? ev.Device.OwnerTeamId;
            if (teamId == null)
            {
                return;
            }
            var team = site?.Team ?? await _db.Teams.FirstAsync(t => t.Id == teamId, cancellationToken);
            if (team.Archived)
            {
                return;
            }

            var recipients = await Recipients(ev, teamId.Value, site?.Id, cancellationToken);
            if (recipients.Count == 0)
            {
                _logger.LogInformation("Event {EventId}: no subscribers to notify", ev.Id);
                return;
            }

            var createdBy = await _db.Users.Where(u => u.Id == ev.CreatedByUserId).Select(u => u.UserName).FirstOrDefaultAsync(cancellationToken);
            var images = await EventImages(ev, cancellationToken);
            var (subject, email) = BuildEmail(ev, team, site, createdBy, images, request.BaseUrl);

            int sent = 0;
            foreach (var to in recipients)
            {
                if (await _emailSender.TrySendEmailAsync(_logger, to, subject, email))
                {
                    sent++;
                }
            }
            _logger.LogInformation("Event {EventId}: notified {SentCount} of {RecipientCount} subscribers ({ImageCount} images)",
                ev.Id, sent, recipients.Count, images.Count);
        }

        // Confirmed email addresses of current team members subscribed to the whole team or to the
        // event's site - not whoever recorded the event.
        private async Task<List<string>> Recipients(Event ev, int teamId, int? siteId, CancellationToken cancellationToken)
        {
            var userIds = _db.EventSubscriptions
                .Where(s => s.TeamId == teamId && (s.SiteId == null || (siteId != null && s.SiteId == siteId)))
                .Where(s => _db.TeamMembers.Any(m => m.TeamId == s.TeamId && m.UserId == s.UserId))
                .Select(s => s.UserId);
            return await _db.Users
                .Where(u => userIds.Contains(u.Id) && u.Id != ev.CreatedByUserId && u.EmailConfirmed && u.Email != null)
                .Select(u => u.Email!)
                .Distinct()
                .ToListAsync(cancellationToken);
        }

        // First, middle and last picture within the event, shrunk for email. Falls back to the
        // event's start/end images if there are none inside it (a very short event).
        private async Task<List<(DateTime Timestamp, byte[] Jpeg)>> EventImages(Event ev, CancellationToken cancellationToken)
        {
            var source = ev.ViewpointId != null
                ? _db.ViewpointImages(ev.ViewpointId.Value)
                : _db.Images.Where(i => i.DeviceId == ev.DeviceId);
            var start = ev.StartTime.ToUniversalTime();
            var end = ev.EndTime.ToUniversalTime();
            var inEvent = await source
                .Where(i => i.Timestamp >= start && i.Timestamp <= end)
                .OrderBy(i => i.Timestamp)
                .Select(i => new Image { Id = i.Id, Timestamp = i.Timestamp, BlobUri = i.BlobUri, StorageLocationId = i.StorageLocationId, StorageKey = i.StorageKey })
                .ToListAsync(cancellationToken);
            if (inEvent.Count == 0)
            {
                var ids = new[] { ev.StartImageId, ev.EndImageId };
                inEvent = await _db.Images
                    .Where(i => ids.Contains(i.Id))
                    .OrderBy(i => i.Timestamp)
                    .Select(i => new Image { Id = i.Id, Timestamp = i.Timestamp, BlobUri = i.BlobUri, StorageLocationId = i.StorageLocationId, StorageKey = i.StorageKey })
                    .ToListAsync(cancellationToken);
            }

            var picks = inEvent.Count <= MaxImages
                ? inEvent
                : new[] { 0, inEvent.Count / 2, inEvent.Count - 1 }.Select(i => inEvent[i]).ToList();

            var result = new List<(DateTime, byte[])>();
            foreach (var image in picks.DistinctBy(i => i.Id))
            {
                var jpeg = await ShrinkForEmail(image, cancellationToken);
                if (jpeg != null)
                {
                    result.Add((image.Timestamp, jpeg));
                }
            }
            return result;
        }

        private async Task<byte[]?> ShrinkForEmail(Image picture, CancellationToken cancellationToken)
        {
            var blobUri = (object?)picture.BlobUri ?? picture.StorageKey;
            try
            {
                var blob = await _storage.OpenAsync(_db, picture, cancellationToken);
                if (blob == null)
                {
                    return null;
                }
                using var buffer = new MemoryStream();
                await using (blob.Value.Content)
                {
                    await blob.Value.Content.CopyToAsync(buffer, cancellationToken);
                }
                buffer.Position = 0;
                using var original = SKBitmap.Decode(buffer);
                if (original == null)
                {
                    _logger.LogWarning("Couldn't decode image {BlobUri} for an event email", blobUri);
                    return null;
                }
                var width = Math.Min(ImageWidth, original.Width);
                var height = (int)Math.Round(original.Height * (double)width / original.Width);
                using var resized = original.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                using var image = SKImage.FromBitmap(resized ?? original);
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
                return data.ToArray();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A missing picture shouldn't stop the email.
                _logger.LogWarning(ex, "Couldn't prepare image {BlobUri} for an event email", blobUri);
                return null;
            }
        }

        private static (string Subject, BrandedEmail Email) BuildEmail(Event ev, Team team, Site? site, string? createdBy,
            List<(DateTime Timestamp, byte[] Jpeg)> images, string baseUrl)
        {
            var zone = FindTimeZone(BrandedEmail.Brand.TimeZone);
            var start = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(ev.StartTime.ToUniversalTime(), DateTimeKind.Utc), zone);
            var end = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(ev.EndTime.ToUniversalTime(), DateTimeKind.Utc), zone);
            var offset = zone.GetUtcOffset(start);
            var zoneLabel = offset == TimeSpan.Zero ? "UTC" : $"UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset:hh\\:mm}";
            var when = start.Date == end.Date
                ? $"{start:ddd d MMM yyyy, h:mm tt} – {end:h:mm tt} ({zoneLabel})"
                : $"{start:ddd d MMM yyyy, h:mm tt} – {end:ddd d MMM yyyy, h:mm tt} ({zoneLabel})";
            var duration = ev.EndTime - ev.StartTime;

            var types = string.Join(", ", ev.EventTypes.OrderBy(t => t.Name).Select(t => t.Name));
            var where = site?.Name ?? ev.Device.Name ?? $"camera {ev.DeviceId}";
            var subject = string.IsNullOrEmpty(types) ? $"New event at {where}" : $"New event at {where}: {types}";

            var eventUrl = $"{baseUrl}/event/{ev.Id}";
            var settingsUrl = $"{baseUrl}/account#notifications";
            // Same email for everyone, so it doesn't say whether they follow the whole team or this site.
            var subscribedTo = $"new events in {team.Name}";

            var email = new BrandedEmail($"New event at {where}")
                .Paragraph(createdBy != null
                    ? $"{createdBy} recorded a new event in {team.Name}."
                    : $"A new event was recorded in {team.Name}.")
                .Details(new (string, string?)[]
                {
                    ("Type", types),
                    ("When", when),
                    ("Duration", duration > TimeSpan.Zero ? duration.Humanize(2) : null),
                    ("Site", site?.Name ?? "None - the camera was in maintenance"),
                    ("Viewpoint", ev.Viewpoint?.Name),
                    ("Camera", ev.Device.Name),
                    ("Description", ev.Description),
                })
                .Images(images.Select(i => new EmailImage(i.Jpeg,
                    TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(i.Timestamp.ToUniversalTime(), DateTimeKind.Utc), zone).ToString("h:mm:ss tt"))))
                .Button("View the event", eventUrl)
                .SmallPrintHtml(
                    $"You're getting this because you asked to be emailed about {BrandedEmail.Encode(subscribedTo)}. " +
                    $"<a href=\"{BrandedEmail.Encode(settingsUrl)}\" style=\"color:#777777;\">Change your notification settings</a>.",
                    $"You're getting this because you asked to be emailed about {subscribedTo}. Change your notification settings: {settingsUrl}");
            return (subject, email);
        }

        private static TimeZoneInfo FindTimeZone(string id)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                return TimeZoneInfo.Utc;
            }
        }
    }
}
