using Azure;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using timelapse.api.ExternalImagery;

namespace timelapse.api.Storage
{
    // A container in a team's own Azure Storage account, reached with a connection string or a
    // container SAS URL.
    public class AzureBlobStorageProvider : IStorageProvider
    {
        private readonly SafeHttp _http;

        public AzureBlobStorageProvider(SafeHttp http)
        {
            _http = http;
        }

        private static readonly SourceFieldCondition WhenConnectionString = new("auth", ["connectionString"]);
        private static readonly SourceFieldCondition WhenSas = new("auth", ["sas"]);

        public SourceDescriptor Descriptor { get; } = new(
            "azure-blob", "Azure Blob Storage",
            "A container in your own Azure Storage account.",
            [
                new("auth", "Sign in with", SourceFieldType.Select, Default: "connectionString", Options:
                [
                    new("connectionString", "Account connection string"),
                    new("sas", "Container SAS URL"),
                ]),
                new("connectionString", "Connection string", SourceFieldType.Password, Required: true, Secret: true,
                    Placeholder: "DefaultEndpointsProtocol=https;AccountName=...;AccountKey=...",
                    Help: "From the storage account's Access keys page.", ShowWhen: WhenConnectionString),
                new("container", "Container", SourceFieldType.Text, Required: true, ShowWhen: WhenConnectionString),
                new("sasUrl", "Container SAS URL", SourceFieldType.Password, Required: true, Secret: true,
                    Placeholder: "https://<account>.blob.core.windows.net/<container>?sv=...",
                    Help: "A SAS for the container with Read, Write, Create and (optionally) Delete permission. Photos stop being stored when it expires.",
                    ShowWhen: WhenSas),
                new("prefix", "Folder", SourceFieldType.Text,
                    Placeholder: "envirocam/",
                    Help: "Optional. Photos go under this folder in the container, as <folder>device-<id>/<yyyy>/<MM>/<dd>/<file>."),
                StorageDelivery.Field("Straight from storage gives each viewer a short-lived read-only link to the photo, so downloads come from the storage account instead of passing through Envirocam. "
                    + "Choose Through Envirocam if the account's firewall only accepts particular addresses. (With a container SAS URL photos always go through Envirocam.)",
                    WhenConnectionString),
            ]);

        public IEnumerable<string> Validate(FeedConfig config)
        {
            if (config.Get("auth", "connectionString") == "sas")
            {
                if (!Uri.TryCreate(config.Get("sasUrl").Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && !IsDevelopmentHost(uri)
                    || uri.AbsolutePath.Trim('/') == "" || !uri.Query.Contains("sig=", StringComparison.OrdinalIgnoreCase))
                {
                    yield return "Container SAS URL should look like https://<account>.blob.core.windows.net/<container>?sv=...&sig=...";
                }
            }
            else
            {
                string? problem = null;
                try
                {
                    _ = new BlobServiceClient(config.Get("connectionString").Trim());
                }
                catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
                {
                    problem = "The connection string isn't in the expected form (DefaultEndpointsProtocol=https;AccountName=...;AccountKey=...).";
                }
                if (problem != null)
                {
                    yield return problem;
                }
            }
        }

        public string Identity(FeedConfig config)
        {
            var prefix = Prefix(config);
            if (config.Get("auth", "connectionString") == "sas")
            {
                var uri = new Uri(config.Get("sasUrl").Trim());
                return $"azure|{uri.Host.ToLowerInvariant()}{uri.AbsolutePath.TrimEnd('/')}|{prefix}";
            }
            var account = new BlobServiceClient(config.Get("connectionString").Trim()).Uri;
            return $"azure|{account.Host.ToLowerInvariant()}{account.AbsolutePath.TrimEnd('/')}/{config.Get("container").Trim()}|{prefix}";
        }

        public IObjectStore Open(FeedConfig config)
        {
            var options = new BlobClientOptions
            {
                // Connections go through SafeHttp's check, like feeds and S3.
                Transport = new HttpClientTransport(new HttpClient(_http.CreateHandler()) { Timeout = TimeSpan.FromSeconds(90) }),
            };
            options.Retry.MaxRetries = 2;
            options.Retry.NetworkTimeout = TimeSpan.FromSeconds(60);
            var container = config.Get("auth", "connectionString") == "sas"
                ? new BlobContainerClient(new Uri(config.Get("sasUrl").Trim()), options)
                : new BlobContainerClient(config.Get("connectionString").Trim(), config.Get("container").Trim(), options);
            return new AzureStore(container, Prefix(config), StorageDelivery.Direct(config));
        }

        private static string Prefix(FeedConfig config)
        {
            var prefix = config.Get("prefix").Trim().Trim('/');
            return prefix == "" ? "" : prefix + "/";
        }

        // Azurite, for local testing - plain http on loopback.
        private static bool IsDevelopmentHost(Uri uri) => uri.IsLoopback;

        private sealed class AzureStore : IObjectStore
        {
            private readonly BlobContainerClient _container;
            private readonly string _prefix;
            private readonly bool _direct;

            public AzureStore(BlobContainerClient container, string prefix, bool direct)
            {
                _container = container;
                _prefix = prefix;
                _direct = direct;
            }

            // Needs the account key: a client made from a container SAS (or a connection string
            // holding one) can't sign, and handing out that SAS itself would give away writing.
            public Uri? SignedReadUrl(string key, DateTimeOffset expiresOn, string cacheControl)
            {
                var blob = _container.GetBlobClient(_prefix + key);
                if (!_direct || !blob.CanGenerateSasUri)
                {
                    return null;
                }
                return blob.GenerateSasUri(new BlobSasBuilder(BlobSasPermissions.Read, expiresOn)
                {
                    BlobContainerName = blob.BlobContainerName,
                    BlobName = blob.Name,
                    Resource = "b",
                    CacheControl = cacheControl,
                });
            }

            private string Where => $"{_container.AccountName}/{_container.Name}";

            public async Task PutAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken)
            {
                try
                {
                    await _container.GetBlobClient(_prefix + key).UploadAsync(new BinaryData(content),
                        new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = contentType } }, cancellationToken);
                }
                catch (Exception ex) when (Describe(ex) is { } message)
                {
                    throw new StorageException(message, ex);
                }
            }

            public async Task<(Stream Content, string? ContentType)?> OpenReadAsync(string key, CancellationToken cancellationToken)
            {
                try
                {
                    var download = await _container.GetBlobClient(_prefix + key).DownloadStreamingAsync(cancellationToken: cancellationToken);
                    return (download.Value.Content, download.Value.Details.ContentType);
                }
                catch (RequestFailedException ex) when (ex.Status == 404 && ex.ErrorCode == "BlobNotFound")
                {
                    return null;
                }
                catch (Exception ex) when (Describe(ex) is { } message)
                {
                    throw new StorageException(message, ex);
                }
            }

            public async Task DeleteAsync(string key, CancellationToken cancellationToken)
            {
                try
                {
                    await _container.GetBlobClient(_prefix + key).DeleteIfExistsAsync(cancellationToken: cancellationToken);
                }
                catch (Exception ex) when (Describe(ex) is { } message)
                {
                    throw new StorageException(message, ex);
                }
            }

            private string? Describe(Exception ex) => ex switch
            {
                OperationCanceledException => null,
                RequestFailedException rf => rf.ErrorCode switch
                {
                    "ContainerNotFound" => $"There's no container '{_container.Name}' in storage account {_container.AccountName}.",
                    "AuthenticationFailed" => $"Storage account {_container.AccountName} rejected the credentials (wrong key, or the SAS has expired or been revoked).",
                    "AuthorizationPermissionMismatch" or "AuthorizationFailure" or "AuthorizationResourceTypeMismatch" =>
                        $"The credentials aren't allowed to read and write in {Where} - a SAS needs Read, Write and Create permission.",
                    _ => rf.Status == 0
                        ? $"Couldn't reach storage account {_container.AccountName}: {rf.InnerException?.Message ?? rf.Message}"
                        : $"Azure Storage said: {rf.ErrorCode ?? rf.Status.ToString()} ({rf.Status}).",
                },
                AggregateException { InnerException: { } inner } => Describe(inner),
                ImagerySourceException blocked => blocked.Message,
                HttpRequestException { InnerException: ImagerySourceException blocked } => blocked.Message,
                HttpRequestException http => $"Couldn't connect to storage account {_container.AccountName}: {http.Message}",
                _ => null,
            };

            public void Dispose() { }
        }
    }
}
