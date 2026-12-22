using System.Net;
using System.Net.Sockets;

namespace timelapse.api.ExternalImagery
{
    // Outbound HTTP for imagery sources. Feed URLs are typed in by team admins, so the server must
    // not become a way to reach what only it can: its own loopback, the cloud metadata endpoint
    // (169.254.169.254), or private networks. Every connection's address is checked when it's
    // made - after DNS, so a public name that resolves to a private address is refused too, and
    // redirects get the same check.
    //
    // ExternalImagery:AllowPrivateAddresses = true lifts the check, for trying a feed against a
    // local test server in development. Never set it in Azure.
    public class SafeHttp
    {
        public const long DefaultMaxBytes = 25 * 1024 * 1024;

        public const string DefaultProduct = "Envirocam-ImageryFetcher/1.0";

        private readonly bool _allowPrivate;

        // How every feed request introduces itself, so whoever runs a polled server can tell who is
        // fetching and how to get in touch. From ExternalImagery in appsettings.json:
        //   UserAgentProduct  "Name/version" (default Envirocam-ImageryFetcher/1.0)
        //   ContactUrl        a page about the service - goes in the User-Agent as "(+url)"
        //   ContactEmail      also sent as the From header, which is meant for this
        // A feed's own "Extra request headers" can replace either, for a server that insists.
        public string UserAgent { get; }
        public string? From { get; }

        public SafeHttp(IConfiguration configuration, ILogger<SafeHttp> logger)
        {
            _allowPrivate = configuration.GetValue<bool>("ExternalImagery:AllowPrivateAddresses");

            var product = configuration["ExternalImagery:UserAgentProduct"]?.Trim();
            var url = configuration["ExternalImagery:ContactUrl"]?.Trim();
            var email = configuration["ExternalImagery:ContactEmail"]?.Trim();
            var contact = string.Join("; ", new[] { string.IsNullOrEmpty(url) ? null : "+" + url, string.IsNullOrEmpty(email) ? null : email }
                .Where(x => x != null));
            var agent = (string.IsNullOrEmpty(product) ? DefaultProduct : product) + (contact.Length > 0 ? $" ({contact})" : "");
            if (!IsValidUserAgent(agent))
            {
                // A typo in settings shouldn't stop every feed - fall back and say so.
                logger.LogWarning("ExternalImagery User-Agent settings make an invalid header ({Agent}); using {Default}", agent, DefaultProduct);
                agent = DefaultProduct;
            }
            UserAgent = agent;
            From = string.IsNullOrEmpty(email) ? null : email;
            if (contact.Length == 0)
            {
                logger.LogInformation("External feeds identify as {Agent} with no contact details: set ExternalImagery:ContactUrl or ContactEmail", agent);
            }
        }

        // Sets the identifying headers on a feed request (before the feed's own extra headers).
        public void Identify(HttpRequestMessage request)
        {
            request.Headers.UserAgent.Clear();
            request.Headers.UserAgent.ParseAdd(UserAgent);
            if (From != null)
            {
                request.Headers.Remove("From");
                request.Headers.TryAddWithoutValidation("From", From);
            }
        }

        private static bool IsValidUserAgent(string value)
        {
            try
            {
                using var probe = new HttpRequestMessage();
                probe.Headers.UserAgent.ParseAdd(value);
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        // A handler for one fetch: per fetch, so feeds never share cookies, connections or
        // credentials. Redirects are not followed automatically - see the source for why.
        public SocketsHttpHandler CreateHandler(ICredentials? credentials = null) => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            Credentials = credentials,
            PreAuthenticate = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression = DecompressionMethods.All,
            ConnectCallback = ConnectAsync,
        };

        private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        {
            var host = context.DnsEndPoint.Host;
            var addresses = IPAddress.TryParse(host, out var literal)
                ? new[] { literal }
                : await Dns.GetHostAddressesAsync(host, cancellationToken);
            if (addresses.Length == 0)
            {
                throw new ImagerySourceException($"{host} doesn't resolve to any address.");
            }
            // All of them, not just the one we'd use: otherwise a name with one public and one
            // private address gets through whenever the private one comes first.
            if (!_allowPrivate && addresses.FirstOrDefault(a => !IsPublic(a)) is { } blocked)
            {
                throw new ImagerySourceException($"{host} resolves to a private or reserved address ({blocked}), which the server is not allowed to connect to.");
            }

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        public static bool IsPublic(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }
            if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
                || address.Equals(IPAddress.Broadcast) || address.Equals(IPAddress.IPv6None))
            {
                return false;
            }
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = address.GetAddressBytes();
                return !(b[0] == 0                                   // "this" network
                    || b[0] == 10                                    // private
                    || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)    // carrier-grade NAT
                    || b[0] == 127                                   // loopback
                    || (b[0] == 169 && b[1] == 254)                  // link-local, cloud metadata
                    || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)     // private
                    || (b[0] == 192 && b[1] == 0 && b[2] == 0)       // IETF protocol assignments
                    || (b[0] == 192 && b[1] == 168)                  // private
                    || (b[0] == 198 && (b[1] == 18 || b[1] == 19))   // benchmarking
                    || b[0] >= 224);                                 // multicast, reserved
            }
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var b = address.GetAddressBytes();
                return !(address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast
                    || (b[0] & 0xFE) == 0xFC                         // unique local fc00::/7
                    || (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B) // NAT64 64:ff9b::/96
                    || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)); // documentation
            }
            return false;
        }

        // Reads a response body, refusing more than maxBytes (a misconfigured URL pointing at a
        // video or a huge file shouldn't fill the server's memory).
        public static async Task<byte[]> ReadLimitedAsync(HttpContent content, long maxBytes, CancellationToken cancellationToken)
        {
            if (content.Headers.ContentLength is long declared && declared > maxBytes)
            {
                throw new ImagerySourceException($"The response is {declared / 1024 / 1024} MB, more than the {maxBytes / 1024 / 1024} MB limit.");
            }
            await using var stream = await content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    throw new ImagerySourceException($"The response is more than the {maxBytes / 1024 / 1024} MB limit.");
                }
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
    }
}
