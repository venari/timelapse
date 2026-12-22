using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using timelapse.api.ExternalImagery;
using timelapse.api.Helpers;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.Storage
{
    // Where photos are written and read: the platform's Azure storage, or the team's own storage
    // location chosen for the camera's site, project or team (see StorageLocation). Every image
    // read goes through OpenAsync, which follows the image's own record of where it went - so a
    // site switching storage changes nothing for photos already taken.
    public class ImageStorage
    {
        private readonly StorageProviderRegistry _providers;
        private readonly StorageSecretProtector _protector;
        private readonly ILogger<ImageStorage> _logger;
        private readonly StorageHelper _platform;
        // One client per location, rebuilt when its settings or credentials change.
        private readonly ConcurrentDictionary<int, (string Stamp, IObjectStore Store)> _stores = new();

        public ImageStorage(StorageProviderRegistry providers, StorageSecretProtector protector, IConfiguration configuration,
            IMemoryCache memoryCache, ILogger<ImageStorage> logger)
        {
            _providers = providers;
            _protector = protector;
            _logger = logger;
            _platform = new StorageHelper(configuration, logger, memoryCache);
        }

        // The storage location for a photo the device took at `timestamp`: the site it was placed
        // at then, else that site's project, else the site's team - or, when it wasn't placed
        // anywhere, its owner team's. Null: platform storage.
        public static async Task<int?> ResolveLocationIdAsync(AppDbContext db, Device device, DateTime timestamp, CancellationToken cancellationToken = default)
        {
            var t = timestamp.ToUniversalTime();
            var placed = await db.CameraAssignments
                .Where(a => a.DeviceId == device.Id && a.StartTime <= t && (a.EndTime == null || a.EndTime > t))
                .Select(a => new
                {
                    SiteChoice = a.Viewpoint.Site.StorageLocationId,
                    ProjectChoice = a.Viewpoint.Site.Project == null ? null : a.Viewpoint.Site.Project.StorageLocationId,
                    TeamChoice = a.Viewpoint.Site.Team.StorageLocationId,
                })
                .FirstOrDefaultAsync(cancellationToken);
            if (placed != null)
            {
                return placed.SiteChoice ?? placed.ProjectChoice ?? placed.TeamChoice;
            }
            if (device.OwnerTeamId is int ownerTeamId)
            {
                return await db.Teams.Where(team => team.Id == ownerTeamId).Select(team => team.StorageLocationId).FirstOrDefaultAsync(cancellationToken);
            }
            return null;
        }

        // Stores the photo for `image` and records where (BlobUri, or StorageLocationId +
        // StorageKey). A failure writing to a team's storage is recorded on the location for its
        // admins and thrown as StorageException - never quietly put in platform storage instead.
        public async Task WriteAsync(AppDbContext db, Image image, Device device, string fileName, byte[] jpeg, CancellationToken cancellationToken = default)
        {
            var locationId = await ResolveLocationIdAsync(db, device, image.Timestamp, cancellationToken);
            if (locationId == null)
            {
                using var stream = new MemoryStream(jpeg);
                image.BlobUri = _platform.Upload(device.Id + "_" + fileName, stream);
                return;
            }

            var location = await db.StorageLocations.FirstAsync(l => l.Id == locationId, cancellationToken);
            var key = $"device-{device.Id}/{image.Timestamp.ToUniversalTime():yyyy/MM/dd}/{fileName}";
            try
            {
                await Store(location).PutAsync(key, jpeg, "image/jpeg", cancellationToken);
            }
            catch (StorageException ex)
            {
                _logger.LogWarning(ex, "Couldn't store photo {FileName} from device {DeviceId} in storage location {StorageLocationId}: {Reason}",
                    fileName, device.Id, location.Id, ex.Message);
                // Saved now and on its own: the caller won't save the context after a failure.
                var now = DateTime.UtcNow;
                await db.StorageLocations.Where(l => l.Id == location.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(l => l.LastErrorAt, now).SetProperty(l => l.LastError, ex.Message), CancellationToken.None);
                throw;
            }
            image.StorageLocationId = location.Id;
            image.StorageKey = key;
            if (location.LastError != null)
            {
                location.LastError = null;
                location.LastErrorAt = null;
            }
        }

        // The photo's bytes, from wherever it was stored. Null if it isn't there (or was never
        // stored); StorageException if its storage can't be reached.
        public async Task<(Stream Content, string ContentType)?> OpenAsync(AppDbContext db, Image image, CancellationToken cancellationToken = default)
        {
            if (image.StorageLocationId is int locationId)
            {
                var location = await db.StorageLocations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == locationId, cancellationToken);
                if (location == null || image.StorageKey == null)
                {
                    return null;
                }
                var opened = await Store(location).OpenReadAsync(image.StorageKey, cancellationToken);
                if (opened == null)
                {
                    _logger.LogWarning("Image {ImageId} is missing from storage location {StorageLocationId} ({StorageKey})", image.Id, locationId, image.StorageKey);
                    return null;
                }
                return (opened.Value.Content, ImageType(opened.Value.ContentType));
            }
            return image.BlobUri == null ? null : await _platform.OpenBlobAsync(image.BlobUri);
        }

        // Proves a configuration works before it's saved: writes a small file, reads it back and
        // deletes it. Deleting is allowed to fail - photos are never deleted, so a write-only-
        // plus-read key is fine - and the result says so.
        public async Task<VerifyResult> VerifyAsync(IStorageProvider provider, FeedConfig config, CancellationToken cancellationToken)
        {
            var key = $".envirocam-check/{Guid.NewGuid():N}.txt";
            var content = System.Text.Encoding.UTF8.GetBytes($"Envirocam storage check {DateTime.UtcNow:O}. Safe to delete.\n");
            var started = DateTime.UtcNow;
            using var store = provider.Open(config);
            try
            {
                await store.PutAsync(key, content, "text/plain", cancellationToken);
            }
            catch (StorageException ex)
            {
                return new VerifyResult(false, $"Couldn't write a test file: {ex.Message}", null);
            }
            try
            {
                var read = await store.OpenReadAsync(key, cancellationToken);
                if (read == null)
                {
                    return new VerifyResult(false, "Wrote a test file but couldn't find it again - check the bucket or container isn't rewriting or hiding new files.", null);
                }
                using var buffer = new MemoryStream();
                await using (read.Value.Content)
                {
                    await read.Value.Content.CopyToAsync(buffer, cancellationToken);
                }
                if (!buffer.ToArray().SequenceEqual(content))
                {
                    return new VerifyResult(false, "Wrote a test file but read back something different.", null);
                }
            }
            catch (StorageException ex)
            {
                return new VerifyResult(false, $"Wrote a test file but couldn't read it back: {ex.Message}", null);
            }
            string? warning = null;
            try
            {
                await store.DeleteAsync(key, cancellationToken);
            }
            catch (StorageException)
            {
                warning = $"Couldn't delete the test file {key} (no delete permission?). That's fine - photos are never deleted - but you may want to remove it yourself.";
            }
            return new VerifyResult(true, $"Wrote, read back and removed a test file in {(DateTime.UtcNow - started).TotalMilliseconds:0} ms.", warning);
        }

        public record VerifyResult(bool Ok, string Message, string? Warning);

        // The configuration as a provider sees it: plain settings plus decrypted secrets.
        public FeedConfig Config(StorageLocation location) =>
            new(FeedSettingsValidator.ParseJson(location.Settings), _protector.Unprotect(location.Secrets));

        // Called when a location's settings change, so the next use builds a fresh client.
        public void Forget(int locationId)
        {
            if (_stores.TryRemove(locationId, out var old))
            {
                old.Store.Dispose();
            }
        }

        private IObjectStore Store(StorageLocation location)
        {
            var stamp = location.Provider + "|" + location.Settings + "|" + location.Secrets;
            if (_stores.TryGetValue(location.Id, out var cached) && cached.Stamp == stamp)
            {
                return cached.Store;
            }
            var provider = _providers.Find(location.Provider)
                ?? throw new StorageException($"This server doesn't support '{location.Provider}' storage.");
            var store = provider.Open(Config(location));
            _stores[location.Id] = (stamp, store);
            return store;
        }

        private static string ImageType(string? contentType) =>
            string.IsNullOrEmpty(contentType) || contentType == "application/octet-stream" || contentType == "binary/octet-stream" ? "image/jpeg" : contentType;
    }
}
