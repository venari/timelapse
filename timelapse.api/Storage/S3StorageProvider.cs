using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using timelapse.api.ExternalImagery;

namespace timelapse.api.Storage
{
    // Amazon S3 and the many services that speak its API - Linode/Akamai, Backblaze B2, Wasabi,
    // Cloudflare R2, DigitalOcean Spaces, MinIO - told apart only by the endpoint.
    public class S3StorageProvider : IStorageProvider
    {
        private readonly SafeHttp _http;

        public S3StorageProvider(SafeHttp http)
        {
            _http = http;
        }

        public SourceDescriptor Descriptor { get; } = new(
            "s3", "S3-compatible (Amazon S3, Linode, Backblaze, Wasabi, ...)",
            "An Amazon S3 bucket, or any storage that speaks the S3 API.",
            [
                new("endpoint", "Endpoint", SourceFieldType.Url,
                    Placeholder: "https://au-mel-1.linodeobjects.com",
                    Help: "Leave blank for Amazon S3. For anything else, the provider's S3 endpoint - e.g. https://<region>.linodeobjects.com, https://s3.<region>.backblazeb2.com or https://<account>.r2.cloudflarestorage.com."),
                new("region", "Region", SourceFieldType.Text,
                    Placeholder: "ap-southeast-2",
                    Help: "Required for Amazon S3. Other providers usually accept their own region name, or us-east-1 (Cloudflare R2: auto)."),
                new("bucket", "Bucket", SourceFieldType.Text, Required: true),
                new("prefix", "Folder", SourceFieldType.Text,
                    Placeholder: "envirocam/",
                    Help: "Optional. Photos go under this folder in the bucket, as <folder>device-<id>/<yyyy>/<MM>/<dd>/<file>."),
                new("addressing", "Addressing", SourceFieldType.Select, Default: "auto", Options:
                [
                    new("auto", "Automatic (path-style for custom endpoints)"),
                    new("virtual", "Virtual-hosted (bucket.endpoint)"),
                    new("path", "Path-style (endpoint/bucket)"),
                ], Help: "Leave on Automatic unless the provider says otherwise. MinIO needs path-style."),
                StorageDelivery.Field("Straight from storage gives each viewer a short-lived signed link to the photo, so downloads come from the bucket instead of passing through Envirocam. "
                    + "Choose Through Envirocam if the bucket only accepts connections from particular addresses."),
                new("accessKeyId", "Access key ID", SourceFieldType.Text, Required: true),
                new("secretAccessKey", "Secret access key", SourceFieldType.Password, Required: true, Secret: true),
            ]);

        public IEnumerable<string> Validate(FeedConfig config)
        {
            if (config.Get("endpoint") == "" && config.Get("region") == "")
            {
                yield return "Region is required for Amazon S3 (or give the provider's endpoint).";
            }
            if (config.Get("region") is { Length: > 0 } region && config.Get("endpoint") == ""
                && !RegionEndpoint.EnumerableAllRegions.Any(r => r.SystemName == region))
            {
                yield return $"'{region}' isn't an Amazon S3 region (e.g. ap-southeast-2).";
            }
        }

        public string Identity(FeedConfig config) =>
            $"s3|{config.Get("endpoint").TrimEnd('/').ToLowerInvariant()}|{config.Get("bucket")}|{Prefix(config)}";

        public IObjectStore Open(FeedConfig config)
        {
            var endpoint = config.Get("endpoint").Trim();
            var region = config.Get("region").Trim();
            var s3Config = new AmazonS3Config
            {
                // Most S3-compatible services reject the newer default checksums (CRC32 headers and
                // aws-chunked uploads) - only send them where the API requires.
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
                Timeout = TimeSpan.FromSeconds(60),
                MaxErrorRetry = 2,
                // Every connection goes through SafeHttp's check, so an endpoint can't point the
                // server at its own network.
                HttpClientFactory = new GuardedHttpClientFactory(_http),
            };
            if (endpoint != "")
            {
                s3Config.ServiceURL = endpoint;
                s3Config.AuthenticationRegion = region == "" ? "us-east-1" : region;
            }
            else
            {
                s3Config.RegionEndpoint = RegionEndpoint.GetBySystemName(region);
            }
            s3Config.ForcePathStyle = config.Get("addressing", "auto") switch
            {
                "path" => true,
                "virtual" => false,
                _ => endpoint != "",
            };
            var client = new AmazonS3Client(new BasicAWSCredentials(config.Get("accessKeyId").Trim(), config.Get("secretAccessKey").Trim()), s3Config);
            return new S3Store(client, config.Get("bucket").Trim(), Prefix(config), endpoint == "" ? "Amazon S3" : new Uri(endpoint).Host, StorageDelivery.Direct(config),
                endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? Protocol.HTTP : Protocol.HTTPS);
        }

        private static string Prefix(FeedConfig config)
        {
            var prefix = config.Get("prefix").Trim().Trim('/');
            return prefix == "" ? "" : prefix + "/";
        }

        private class GuardedHttpClientFactory : HttpClientFactory
        {
            private readonly SafeHttp _http;

            public GuardedHttpClientFactory(SafeHttp http)
            {
                _http = http;
            }

            public override HttpClient CreateHttpClient(IClientConfig clientConfig) =>
                new(_http.CreateHandler()) { Timeout = TimeSpan.FromSeconds(90) };
        }

        private sealed class S3Store : IObjectStore
        {
            private readonly AmazonS3Client _client;
            private readonly string _bucket;
            private readonly string _prefix;
            private readonly string _where;
            private readonly bool _direct;
            private readonly Protocol _protocol;

            public S3Store(AmazonS3Client client, string bucket, string prefix, string where, bool direct, Protocol protocol)
            {
                _protocol = protocol;
                _client = client;
                _bucket = bucket;
                _prefix = prefix;
                _where = where;
                _direct = direct;
            }

            public Uri? SignedReadUrl(string key, DateTimeOffset expiresOn, string cacheControl)
            {
                if (!_direct)
                {
                    return null;
                }
                var request = new GetPreSignedUrlRequest
                {
                    BucketName = _bucket,
                    Key = _prefix + key,
                    Verb = HttpVerb.GET,
                    Expires = expiresOn.UtcDateTime,
                    // The SDK signs https links unless told otherwise, whatever the endpoint says.
                    Protocol = _protocol,
                };
                request.ResponseHeaderOverrides.CacheControl = cacheControl;
                return new Uri(_client.GetPreSignedURL(request));
            }

            public async Task PutAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken)
            {
                try
                {
                    await _client.PutObjectAsync(new PutObjectRequest
                    {
                        BucketName = _bucket,
                        Key = _prefix + key,
                        InputStream = new MemoryStream(content),
                        ContentType = contentType,
                        // Plain signed upload - several S3-compatible services don't take aws-chunked.
                        UseChunkEncoding = false,
                    }, cancellationToken);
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
                    var response = await _client.GetObjectAsync(_bucket, _prefix + key, cancellationToken);
                    return (response.ResponseStream, response.Headers.ContentType);
                }
                catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound && ex.ErrorCode is "NoSuchKey" or "NotFound")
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
                    await _client.DeleteObjectAsync(_bucket, _prefix + key, cancellationToken);
                }
                catch (Exception ex) when (Describe(ex) is { } message)
                {
                    throw new StorageException(message, ex);
                }
            }

            // In words a team admin can act on. Null for cancellation, which isn't a storage fault.
            private string? Describe(Exception ex) => ex switch
            {
                OperationCanceledException => null,
                AmazonS3Exception s3 => s3.ErrorCode switch
                {
                    "NoSuchBucket" => $"There's no bucket called '{_bucket}' at {_where}.",
                    "InvalidAccessKeyId" => $"{_where} doesn't recognise the access key ID.",
                    "SignatureDoesNotMatch" => $"{_where} rejected the secret access key - check it matches the access key ID.",
                    "AccessDenied" or "AllAccessDisabled" => $"{_where} refused access to bucket '{_bucket}' - the key needs permission to read and write objects in it.",
                    "PermanentRedirect" or "AuthorizationHeaderMalformed" or "IllegalLocationConstraintException" =>
                        $"Bucket '{_bucket}' is in a different region from the one given{(s3.Message is { Length: > 0 } m ? $" ({m})" : "")}.",
                    _ => $"{_where} said: {(string.IsNullOrEmpty(s3.Message) ? s3.ErrorCode : s3.Message)} ({(int)s3.StatusCode}).",
                },
                ImagerySourceException blocked => blocked.Message,
                HttpRequestException { InnerException: ImagerySourceException blocked } => blocked.Message,
                HttpRequestException http => $"Couldn't connect to {_where}: {http.Message}",
                AmazonServiceException svc => $"{_where} said: {svc.Message}",
                AmazonClientException client => $"Couldn't reach {_where}: {client.InnerException?.Message ?? client.Message}",
                _ => null,
            };

            public void Dispose() => _client.Dispose();
        }
    }
}
