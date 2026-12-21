using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace timelapse.api.ExternalImagery
{
    // A URL that returns the current photo when fetched: an IP camera's snapshot URL, a public
    // webcam, or a JSON-free image API. One photo per poll at most, and none if it hasn't changed
    // since the last one (by ETag/Last-Modified where the server supports them, else by content).
    public class HttpImagerySource : IImagerySource
    {
        private const int MaxRedirects = 5;
        // The whole fetch, body included. HttpClient.Timeout stops counting once the headers are
        // in, so a server that stalls part-way through the image would otherwise hold the poll.
        private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(90);
        // Connections dropped part-way (webcams that rewrite their snapshot file while serving it
        // do this) get one more try after a short wait, before the poll counts as failed.
        private const int MaxAttempts = 2;
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

        // A failure that a second try a moment later might not hit.
        private class TransientFetchException : ImagerySourceException
        {
            public TransientFetchException(string message, Exception? inner = null) : base(message, inner) { }
        }
        private static readonly string[] AuthWithUser = { "basic", "digest" };

        private readonly SafeHttp _http;
        private readonly ILogger<HttpImagerySource> _logger;

        public HttpImagerySource(SafeHttp http, ILogger<HttpImagerySource> logger)
        {
            _http = http;
            _logger = logger;
        }

        public SourceDescriptor Descriptor { get; } = new(
            Type: "http",
            Name: "Image URL (HTTP)",
            Description: "Fetches a photo from a web address each poll, such as an IP camera's snapshot URL or a public webcam image.",
            Fields:
            [
                new("url", "Image URL", SourceFieldType.Url, Required: true,
                    Placeholder: "https://example.com/camera/snapshot.jpg",
                    Help: "Must return the image itself (JPEG, PNG or WebP), not a web page showing it."),
                new("auth", "Authentication", SourceFieldType.Select, Default: "none", Options: new SourceFieldOption[]
                {
                    new("none", "None"),
                    new("basic", "User name and password (Basic)"),
                    new("digest", "User name and password (Digest - most IP cameras)"),
                    new("bearer", "Bearer token"),
                    new("header", "API key in a header"),
                    new("query", "API key in the URL"),
                }),
                new("username", "User name", SourceFieldType.Text, Required: true,
                    ShowWhen: new("auth", AuthWithUser)),
                new("password", "Password", SourceFieldType.Password, Required: true, Secret: true,
                    ShowWhen: new("auth", AuthWithUser)),
                new("token", "Token", SourceFieldType.Password, Required: true, Secret: true,
                    Help: "Sent as \"Authorization: Bearer <token>\".",
                    ShowWhen: new("auth", new[] { "bearer" })),
                new("headerName", "Header name", SourceFieldType.Text, Required: true, Default: "X-API-Key",
                    ShowWhen: new("auth", new[] { "header" })),
                new("headerValue", "API key", SourceFieldType.Password, Required: true, Secret: true,
                    ShowWhen: new("auth", new[] { "header" })),
                new("queryParam", "URL parameter name", SourceFieldType.Text, Required: true, Default: "api_key",
                    ShowWhen: new("auth", new[] { "query" })),
                new("queryValue", "API key", SourceFieldType.Password, Required: true, Secret: true,
                    Help: "Added to the URL as ?name=key. Kept out of the logs, but the server at the other end will see it in its own.",
                    ShowWhen: new("auth", new[] { "query" })),
                new("timestamp", "Take each photo's time from", SourceFieldType.Select, Default: "fetched", Options: new SourceFieldOption[]
                {
                    new("fetched", "When it was fetched"),
                    new("lastModified", "The server's Last-Modified time (if it sends one)"),
                    OverlayTimeFields.Option,
                },
                    Help: "Use Last-Modified, or the date and time shown in the image, when the server updates the image less often than this feed polls - so each photo keeps the time it was taken.",
                    Section: OverlayTimeFields.Section),
                .. OverlayTimeFields.Fields,
                new("headers", "Extra request headers", SourceFieldType.TextArea,
                    Placeholder: "Accept: image/jpeg",
                    Help: "Optional. One \"Name: value\" per line. Not encrypted - put keys in the authentication fields above. Each request already says who is fetching (User-Agent and From); set those here only if the server needs something else."),
            ]);

        public IEnumerable<string> Validate(FeedConfig config)
        {
            foreach (var line in HeaderLines(config.Get("headers")))
            {
                if (ParseHeader(line) == null)
                {
                    yield return $"Extra request headers: \"{line}\" isn't \"Name: value\".";
                }
            }
            if (config.Get("auth") == "header" && !IsToken(config.Get("headerName")))
            {
                yield return "Header name can only contain letters, digits and - _ .";
            }
        }

        private record HttpState(string? ETag, string? LastModified, string? Hash);

        public async Task<FetchResult> FetchAsync(FeedConfig config, string? state, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(FetchTimeout);
            try
            {
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        return await FetchOnceAsync(config, state, timeout.Token);
                    }
                    catch (TransientFetchException ex) when (attempt < MaxAttempts)
                    {
                        _logger.LogInformation("HTTP feed fetch attempt {Attempt} failed, retrying: {Error}", attempt, ex.Message);
                        await Task.Delay(RetryDelay, timeout.Token);
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ImagerySourceException($"The server took more than {FetchTimeout.TotalSeconds:0} seconds to send the image.");
            }
        }

        private async Task<FetchResult> FetchOnceAsync(FeedConfig config, string? state, CancellationToken cancellationToken)
        {
            var previous = ParseState(state);
            var auth = config.Get("auth", "none").ToLowerInvariant();
            var url = new Uri(config.Get("url").Trim());
            if (auth == "query")
            {
                url = AddQuery(url, config.Get("queryParam", "api_key"), config.Get("queryValue"));
            }

            ICredentials? credentials = null;
            if (auth == "digest")
            {
                // The handler answers the server's Digest challenge itself - but only for this
                // origin, so a redirect elsewhere never gets the password.
                credentials = new CredentialCache
                {
                    { new Uri(url.GetLeftPart(UriPartial.Authority)), "Digest", new NetworkCredential(config.Get("username"), config.Get("password")) },
                };
            }

            using var handler = _http.CreateHandler(credentials);
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };

            // Redirects by hand, so headers carrying credentials only go to the origin they were
            // entered for (HttpClient drops Authorization on redirect, but not custom headers).
            var current = url;
            HttpResponseMessage? response = null;
            try
            {
                for (var hop = 0; ; hop++)
                {
                    var sameOrigin = Uri.Compare(current, url, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
                    using var request = BuildRequest(config, auth, current, sameOrigin, previous);
                    response = await Send(client, request, url, cancellationToken);
                    if (!IsRedirect(response.StatusCode))
                    {
                        break;
                    }
                    var location = response.Headers.Location;
                    response.Dispose();
                    response = null;
                    if (location == null || hop >= MaxRedirects)
                    {
                        throw new ImagerySourceException(location == null ? "The server redirected without saying where to." : "Too many redirects.");
                    }
                    current = location.IsAbsoluteUri ? location : new Uri(current, location);
                    if (current.Scheme != Uri.UriSchemeHttp && current.Scheme != Uri.UriSchemeHttps)
                    {
                        throw new ImagerySourceException("The server redirected to something that isn't a web address.");
                    }
                }

                if (response.StatusCode == HttpStatusCode.NotModified)
                {
                    return new FetchResult(Array.Empty<FetchedImage>(), state, "unchanged (304)");
                }
                if (!response.IsSuccessStatusCode)
                {
                    var code = (int)response.StatusCode;
                    var hint = code is 401 or 403 ? " - check the authentication settings" : code == 404 ? " - check the URL" : "";
                    throw new ImagerySourceException($"The server answered {code} {response.ReasonPhrase}{hint}.");
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ImagerySourceException($"The URL returned {mediaType}, not an image. It may be a web page showing the image (use the image's own address), or a sign-in page.");
                }

                byte[] bytes;
                try
                {
                    bytes = await SafeHttp.ReadLimitedAsync(response.Content, SafeHttp.DefaultMaxBytes, cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    var expected = response.Content.Headers.ContentLength is long length ? $" ({length / 1024} KB)" : "";
                    throw new TransientFetchException($"The server closed the connection part-way through sending the image{expected}. If this keeps happening, the server may be updating the image while it sends it, or the connection is unreliable.", ex);
                }
                if (bytes.Length == 0)
                {
                    throw new ImagerySourceException("The URL returned an empty response.");
                }

                var etag = response.Headers.ETag?.ToString();
                var lastModified = response.Content.Headers.LastModified;
                var hash = Convert.ToHexString(SHA256.HashData(bytes));
                var next = JsonSerializer.Serialize(new HttpState(etag, lastModified?.ToString("R"), hash));
                if (hash == previous.Hash)
                {
                    return new FetchResult(Array.Empty<FetchedImage>(), next, "unchanged (same image)");
                }

                DateTime? capturedAt = null;
                if (config.Get("timestamp") == "lastModified" && lastModified is { } lm && lm.UtcDateTime <= DateTime.UtcNow.AddMinutes(5))
                {
                    capturedAt = lm.UtcDateTime;
                }
                return new FetchResult(new[] { new FetchedImage(bytes, capturedAt, Redact(current, config)) }, next, $"{bytes.Length / 1024} KB");
            }
            finally
            {
                response?.Dispose();
            }
        }

        private HttpRequestMessage BuildRequest(FeedConfig config, string auth, Uri uri, bool sameOrigin, HttpState previous)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, uri);
            _http.Identify(request);
            request.Headers.Accept.ParseAdd("image/*");
            request.Headers.Accept.ParseAdd("*/*;q=0.5");
            if (previous.ETag != null)
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", previous.ETag);
            }
            if (previous.LastModified != null)
            {
                request.Headers.TryAddWithoutValidation("If-Modified-Since", previous.LastModified);
            }
            foreach (var line in HeaderLines(config.Get("headers")))
            {
                if (ParseHeader(line) is { } h)
                {
                    request.Headers.Remove(h.Name);
                    request.Headers.TryAddWithoutValidation(h.Name, h.Value);
                }
            }
            if (sameOrigin)
            {
                switch (auth)
                {
                    case "basic":
                        var pair = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{config.Get("username")}:{config.Get("password")}"));
                        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", pair);
                        break;
                    case "bearer":
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.Get("token"));
                        break;
                    case "header":
                        request.Headers.Remove(config.Get("headerName", "X-API-Key"));
                        request.Headers.TryAddWithoutValidation(config.Get("headerName", "X-API-Key"), config.Get("headerValue"));
                        break;
                }
            }
            return request;
        }

        private async Task<HttpResponseMessage> Send(HttpClient client, HttpRequestMessage request, Uri feedUrl, CancellationToken cancellationToken)
        {
            try
            {
                return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ImagerySourceException("The server took too long to answer.", ex);
            }
            catch (HttpRequestException ex)
            {
                // Our own refusal (a private address) comes wrapped; show it as it is.
                if (ex.InnerException is ImagerySourceException own)
                {
                    throw own;
                }
                _logger.LogInformation(ex, "HTTP feed fetch from {Host} failed", feedUrl.Host);
                throw new TransientFetchException($"Couldn't connect to {request.RequestUri?.Host}: {ex.Message}", ex);
            }
        }

        private static bool IsRedirect(HttpStatusCode code) =>
            code is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

        private static HttpState ParseState(string? state)
        {
            if (string.IsNullOrEmpty(state))
            {
                return new HttpState(null, null, null);
            }
            try
            {
                return JsonSerializer.Deserialize<HttpState>(state) ?? new HttpState(null, null, null);
            }
            catch (JsonException)
            {
                return new HttpState(null, null, null);
            }
        }

        private static Uri AddQuery(Uri uri, string name, string value)
        {
            var builder = new UriBuilder(uri);
            var pair = Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(value);
            builder.Query = string.IsNullOrEmpty(builder.Query) || builder.Query == "?" ? pair : builder.Query.TrimStart('?') + "&" + pair;
            return builder.Uri;
        }

        // The URL for logs and file names, without the query-string key.
        private static string Redact(Uri uri, FeedConfig config)
        {
            var key = config.Get("queryValue");
            var text = uri.GetLeftPart(UriPartial.Path);
            return string.IsNullOrEmpty(key) ? text : text.Replace(Uri.EscapeDataString(key), "***");
        }

        private static IEnumerable<string> HeaderLines(string text) =>
            text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

        private static (string Name, string Value)? ParseHeader(string line)
        {
            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                return null;
            }
            var name = line[..colon].Trim();
            return IsToken(name) ? (name, line[(colon + 1)..].Trim()) : null;
        }

        private static bool IsToken(string name) =>
            name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    }
}
