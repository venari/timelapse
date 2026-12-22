using timelapse.api.Storage;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using timelapse.api.Helpers;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.ExternalImagery
{
    // Polls one external feed: fetches whatever its source has that's new, stores it as photos
    // on the feed's device, and records how it went on the feed. Scoped (one DbContext per poll).
    public class ExternalFeedPoller
    {
        // After failures, wait longer between tries - doubling each time, up to this many times the
        // normal interval and never more than MaxBackoff - so a feed that's down doesn't get
        // hammered, and comes back on its own once it's fixed.
        private const int MaxBackoffFactor = 16;
        private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(6);
        private const int MaxErrorLength = 1000;

        private readonly AppDbContext _db;
        private readonly ImagerySourceRegistry _sources;
        private readonly FeedSecretProtector _secrets;
        private readonly ImageStorage _storage;
        private readonly OverlayTextReader _overlayReader;
        private readonly ILogger<ExternalFeedPoller> _logger;

        public ExternalFeedPoller(AppDbContext db, ImagerySourceRegistry sources, FeedSecretProtector secrets,
            OverlayTextReader overlayReader, ImageStorage storage, ILogger<ExternalFeedPoller> logger)
        {
            _db = db;
            _sources = sources;
            _secrets = secrets;
            _storage = storage;
            _overlayReader = overlayReader;
            _logger = logger;
        }

        public async Task PollAsync(int feedId, CancellationToken cancellationToken)
        {
            var feed = await _db.ExternalFeeds.Include(f => f.Device).FirstOrDefaultAsync(f => f.Id == feedId, cancellationToken);
            if (feed == null)
            {
                return;
            }

            var started = DateTime.UtcNow;
            feed.LastPollAt = started;
            try
            {
                var source = _sources.Find(feed.SourceType)
                    ?? throw new ImagerySourceException($"This server doesn't know the source type '{feed.SourceType}'.");
                var config = new FeedConfig(FeedSettingsValidator.ParseJson(feed.Settings), _secrets.Unprotect(feed.Secrets));

                var result = await source.FetchAsync(config, feed.State, cancellationToken);
                var stored = 0;
                ImagerySourceException? unreadable = null;
                foreach (var fetched in result.Images)
                {
                    try
                    {
                        if (await StoreImageAsync(feed, config, fetched, started, cancellationToken))
                        {
                            stored++;
                        }
                    }
                    catch (ImagerySourceException ex)
                    {
                        // One bad file in a batch (a source with several new photos) is skipped,
                        // so it can't hold up the rest for ever; a feed returning nothing usable
                        // is an error.
                        unreadable ??= ex;
                        _logger.LogWarning("External feed {FeedId}: skipped {SourceRef}: {Error}", feed.Id, fetched.SourceRef, ex.Message);
                    }
                }
                if (unreadable != null && stored == 0)
                {
                    throw unreadable;
                }

                feed.State = result.State;
                feed.LastSuccessAt = DateTime.UtcNow;
                feed.LastError = null;
                feed.ConsecutiveFailures = 0;
                if (stored > 0)
                {
                    feed.LastImageAt = DateTime.UtcNow;
                }
                // The camera pages' "last seen": when we last reached the feed, like a board's
                // last contact.
                feed.Device.LastSeenAt = DateTime.UtcNow;
                feed.NextPollAt = started.AddSeconds(feed.PollIntervalS);
                _logger.LogInformation("External feed {FeedId} (device {DeviceId}): {Stored} new photo(s), {Note}",
                    feed.Id, feed.DeviceId, stored, result.Note ?? "ok");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Shutting down mid-poll: try again soon after the restart rather than counting it.
                feed.NextPollAt = DateTime.UtcNow.AddMinutes(1);
                await SaveQuietly(feed);
                throw;
            }
            catch (Exception ex)
            {
                feed.ConsecutiveFailures++;
                // A storage failure leaves the feed's state as it was, so the photo is fetched
                // again next time rather than skipped as already seen.
                feed.LastError = Truncate(ex switch
                {
                    ImagerySourceException => ex.Message,
                    StorageException => $"Couldn't store the photo in the team's storage: {ex.Message}",
                    _ => $"Unexpected error: {ex.Message}",
                });
                feed.NextPollAt = started + Backoff(feed.PollIntervalS, feed.ConsecutiveFailures);
                if (ex is ImagerySourceException or StorageException)
                {
                    _logger.LogWarning("External feed {FeedId} (device {DeviceId}) failed ({Failures} in a row): {Error}",
                        feed.Id, feed.DeviceId, feed.ConsecutiveFailures, ex.Message);
                }
                else
                {
                    _logger.LogError(ex, "External feed {FeedId} (device {DeviceId}) failed ({Failures} in a row)",
                        feed.Id, feed.DeviceId, feed.ConsecutiveFailures);
                }
            }
            await _db.SaveChangesAsync(CancellationToken.None);
        }

        private async Task<bool> StoreImageAsync(ExternalFeed feed, FeedConfig config, FetchedImage fetched, DateTime fetchedAt, CancellationToken cancellationToken)
        {
            var normalised = ImageIngest.NormaliseToJpeg(fetched.Bytes)
                ?? throw new ImagerySourceException($"What the source returned ({fetched.Bytes.Length} bytes) isn't an image this server can read. JPEG, PNG and WebP work.");

            var taken = (fetched.CapturedAt ?? fetchedAt).ToUniversalTime();
            if (OverlayTimeFields.Enabled(config))
            {
                // Read before the privacy mask goes on, in case a mask covers the caption.
                var overlay = OverlayTime.Read(_overlayReader, config, normalised.Jpeg, fetchedAt);
                if (overlay.Utc is DateTime read)
                {
                    taken = read;
                }
                else
                {
                    _logger.LogInformation("External feed {FeedId}: {Note}", feed.Id, overlay.Note);
                }
                feed.LastImageTimeNote = overlay.Note;
                if (overlay.ClockOffset is TimeSpan offset)
                {
                    feed.RecentClockOffsets = ClockSuggestion.Append(feed.RecentClockOffsets, offset);
                }
            }
            else
            {
                feed.LastImageTimeNote = null;
            }
            // Unique per photo and sortable, like the cameras' own names.
            var hash = Convert.ToHexString(SHA256.HashData(normalised.Jpeg))[..8].ToLowerInvariant();
            var fileName = $"feed{feed.Id}_{taken:yyyyMMdd_HHmmss}_{hash}.jpg";
            using var content = new MemoryStream(normalised.Jpeg);
            var image = await ImageIngest.StoreAsync(_db, _storage, _logger, feed.Device, content, fileName, taken, cancellationToken);
            return image != null;
        }

        public static TimeSpan Backoff(int intervalS, int failures)
        {
            var interval = TimeSpan.FromSeconds(intervalS);
            var factor = Math.Min(MaxBackoffFactor, 1 << Math.Min(Math.Max(failures - 1, 0), 10));
            var wait = interval * factor;
            // Never shorter than the normal interval, even when that's longer than MaxBackoff.
            return wait > MaxBackoff ? (interval > MaxBackoff ? interval : MaxBackoff) : wait;
        }

        private async Task SaveQuietly(ExternalFeed feed)
        {
            try
            {
                await _db.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "External feed {FeedId}: couldn't save its state while shutting down", feed.Id);
            }
        }

        private static string Truncate(string text) => text.Length <= MaxErrorLength ? text : text[..MaxErrorLength] + "...";
    }

    // Polls external feeds when they're due. Every few seconds it looks for due feeds, claims each
    // one by moving its NextPollAt forward - an atomic update, so when two app instances are
    // running (old and new during a deploy) only one polls a feed - then polls a few at a time.
    //
    // App Service unloads an idle app (F1 has no Always On), which stops this too; the /healthz
    // ping every minute keeps it loaded in practice. Missed polls happen as soon as it's back.
    public class ExternalFeedWorker : BackgroundService
    {
        private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(15);
        // How long a claim holds: longer than any poll should take (fetch timeouts are a minute),
        // so a poll that dies with its instance is retried after this.
        private static readonly TimeSpan ClaimFor = TimeSpan.FromMinutes(10);
        private const int Concurrency = 4;
        private const int BatchSize = 20;

        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<ExternalFeedWorker> _logger;
        private readonly bool _enabled;

        public ExternalFeedWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<ExternalFeedWorker> logger)
        {
            _scopes = scopes;
            _logger = logger;
            // ExternalImagery:PollingEnabled = false stops this instance polling (e.g. a developer's
            // machine pointed at a shared database).
            _enabled = configuration.GetValue("ExternalImagery:PollingEnabled", true);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_enabled)
            {
                _logger.LogInformation("External feed polling is turned off (ExternalImagery:PollingEnabled)");
                return;
            }
            // Let the app finish starting (and the database answer) first.
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);

            using var timer = new PeriodicTimer(CheckEvery);
            do
            {
                try
                {
                    await PollDueFeeds(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // A database blip mustn't stop polling for good.
                    _logger.LogError(ex, "External feed worker: checking for due feeds failed");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }

        private async Task PollDueFeeds(CancellationToken stoppingToken)
        {
            List<int> claimed;
            using (var scope = _scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = DateTime.UtcNow;
                var due = await db.ExternalFeeds
                    .Where(f => f.Enabled && f.NextPollAt <= now
                        && !f.Device.Retired
                        && (f.Device.OwnerTeam == null || !f.Device.OwnerTeam.Archived))
                    .OrderBy(f => f.NextPollAt)
                    .Select(f => new { f.Id, f.NextPollAt })
                    .Take(BatchSize)
                    .ToListAsync(stoppingToken);

                claimed = new List<int>();
                foreach (var feed in due)
                {
                    var until = now + ClaimFor;
                    var rows = await db.ExternalFeeds
                        .Where(f => f.Id == feed.Id && f.NextPollAt == feed.NextPollAt)
                        .ExecuteUpdateAsync(s => s.SetProperty(f => f.NextPollAt, until), stoppingToken);
                    if (rows == 1)
                    {
                        claimed.Add(feed.Id);
                    }
                }
            }

            await Parallel.ForEachAsync(claimed, new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = stoppingToken },
                async (feedId, ct) =>
                {
                    try
                    {
                        using var scope = _scopes.CreateScope();
                        await scope.ServiceProvider.GetRequiredService<ExternalFeedPoller>().PollAsync(feedId, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // The poller records its own failures; this is it failing to (e.g. the
                        // database went away). The claim runs out and the feed is retried.
                        _logger.LogError(ex, "External feed {FeedId}: poll failed", feedId);
                    }
                });
        }
    }
}
