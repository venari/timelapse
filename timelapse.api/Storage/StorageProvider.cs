using Microsoft.AspNetCore.DataProtection;
using timelapse.api.ExternalImagery;

namespace timelapse.api.Storage
{
    // A kind of storage a team can keep its photos in (see StorageLocation). To add one: implement
    // this, register it in Program.cs, and its descriptor's fields appear in the team page's
    // storage form - the same field types feed sources use (SourceField). Settings come in as a
    // FeedConfig: plain fields and decrypted secrets by key.
    public interface IStorageProvider
    {
        SourceDescriptor Descriptor { get; }

        // Checks beyond the descriptor's own (required fields, URLs, choices). Empty when fine.
        IEnumerable<string> Validate(FeedConfig config) => Array.Empty<string>();

        // What makes two configurations the same place - e.g. endpoint + bucket + prefix, but not
        // the keys. A location holding photos can't change this (they'd be stranded), only its
        // credentials.
        string Identity(FeedConfig config);

        // A client for the location. Cached by the caller, so it should be safe to share.
        IObjectStore Open(FeedConfig config);
    }

    // One storage location's objects. Keys are relative - any prefix in the settings is the
    // store's business.
    public interface IObjectStore : IDisposable
    {
        Task PutAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken);
        // Null if there's no such object.
        Task<(Stream Content, string? ContentType)?> OpenReadAsync(string key, CancellationToken cancellationToken);
        Task DeleteAsync(string key, CancellationToken cancellationToken);

        // A read-only link a viewer's browser can load the object from directly, until
        // `expiresOn`, with `cacheControl` on its response - so photo downloads are served (and
        // billed) by the storage, not the API. Made locally, without a request. Null when this
        // store can't sign links or its location is set to serve photos through the API.
        Uri? SignedReadUrl(string key, DateTimeOffset expiresOn, string cacheControl) => null;
    }

    // A storage failure put in words for a team admin - wrong key, no such bucket, can't connect.
    public class StorageException : Exception
    {
        public StorageException(string message, Exception? inner = null) : base(message, inner) { }
    }

    // The "Viewers load photos" choice every provider offers: signed links straight to the
    // storage (the default), or streamed through the API.
    public static class StorageDelivery
    {
        public static SourceField Field(string help, SourceFieldCondition? showWhen = null) =>
            new("delivery", "Viewers load photos", SourceFieldType.Select, Default: "direct", Options:
            [
                new("direct", "Straight from this storage (recommended)"),
                new("proxy", "Through Envirocam"),
            ], Help: help, ShowWhen: showWhen);

        public static bool Direct(FeedConfig config) => config.Get("delivery", "direct") != "proxy";
    }

    public class StorageProviderRegistry
    {
        private readonly Dictionary<string, IStorageProvider> _providers;

        public StorageProviderRegistry(IEnumerable<IStorageProvider> providers)
        {
            _providers = providers.ToDictionary(p => p.Descriptor.Type, StringComparer.OrdinalIgnoreCase);
        }

        public IEnumerable<IStorageProvider> All => _providers.Values;

        public IStorageProvider? Find(string type) => _providers.GetValueOrDefault(type);
    }

    // Encrypts storage credentials for the database, as FeedSecretProtector does for feeds (its
    // own purpose string, so the two can't be swapped).
    public class StorageSecretProtector
    {
        private readonly IDataProtector _protector;

        public StorageSecretProtector(IDataProtectionProvider provider)
        {
            _protector = provider.CreateProtector("timelapse.StorageLocations.Secrets.v1");
        }

        public string? Protect(IReadOnlyDictionary<string, string> secrets) =>
            secrets.Count == 0 ? null : _protector.Protect(FeedSettingsValidator.ToJson(secrets));

        public Dictionary<string, string> Unprotect(string? stored)
        {
            if (string.IsNullOrEmpty(stored))
            {
                return new Dictionary<string, string>();
            }
            try
            {
                return FeedSettingsValidator.ParseJson(_protector.Unprotect(stored));
            }
            catch (System.Security.Cryptography.CryptographicException ex)
            {
                throw new StorageException("The stored credentials for this storage can no longer be read (the server's encryption keys changed). Enter them again on the team page.", ex);
            }
        }

        public List<string> SetKeys(string? stored)
        {
            try
            {
                return Unprotect(stored).Where(kv => !string.IsNullOrEmpty(kv.Value)).Select(kv => kv.Key).ToList();
            }
            catch (StorageException)
            {
                return new List<string>();
            }
        }
    }
}
