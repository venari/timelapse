using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace timelapse.api.ExternalImagery
{
    // Checks a feed's settings against its source's descriptor and splits them into the stored
    // (plain) and secret (encrypted) halves.
    public static class FeedSettingsValidator
    {
        public const int MaxValueLength = 4000;

        // Whether a field applies, given the other values (its ShowWhen condition).
        public static bool Applies(SourceField field, Func<string, string> value) =>
            field.ShowWhen == null || field.ShowWhen.Values.Contains(value(field.ShowWhen.Field), StringComparer.OrdinalIgnoreCase);

        // `value` gives a field's effective value: what was submitted, else what's stored (for a
        // secret left blank on edit), else its default.
        public static List<string> Validate(IImagerySource source, Func<string, string> value) => Validate(source.Descriptor, value);

        // For any descriptor - storage providers use the same fields as feed sources.
        public static List<string> Validate(SourceDescriptor descriptor, Func<string, string> value)
        {
            var errors = new List<string>();
            foreach (var field in descriptor.Fields)
            {
                if (!Applies(field, value))
                {
                    continue;
                }
                var v = value(field.Key);
                if (v.Length > MaxValueLength)
                {
                    errors.Add($"{field.Label} is too long.");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(v))
                {
                    if (field.Required)
                    {
                        errors.Add($"{field.Label} is required.");
                    }
                    continue;
                }
                switch (field.Type)
                {
                    case SourceFieldType.Number when !double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _):
                        errors.Add($"{field.Label} must be a number.");
                        break;
                    case SourceFieldType.Url when !Uri.TryCreate(v.Trim(), UriKind.Absolute, out var uri)
                            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps):
                        errors.Add($"{field.Label} must be a full http:// or https:// address.");
                        break;
                    case SourceFieldType.Region when OverlayTime.ParseRegion(v) == null:
                        errors.Add($"{field.Label}: draw a box on the sample photo.");
                        break;
                    case SourceFieldType.Select when field.Options != null
                            && !field.Options.Any(o => string.Equals(o.Value, v, StringComparison.OrdinalIgnoreCase)):
                        errors.Add($"{field.Label}: '{v}' isn't one of the choices.");
                        break;
                }
            }
            return errors;
        }

        // The plain settings to store: the source's non-secret fields that were given, trimmed.
        // Unknown keys are dropped, so a client can't stash anything else in the row.
        public static Dictionary<string, string> PlainSettings(IImagerySource source, IReadOnlyDictionary<string, string>? submitted) =>
            PlainSettings(source.Descriptor, submitted);

        public static Dictionary<string, string> PlainSettings(SourceDescriptor descriptor, IReadOnlyDictionary<string, string>? submitted)
        {
            var result = new Dictionary<string, string>();
            foreach (var field in descriptor.Fields.Where(f => !f.Secret))
            {
                if (submitted != null && submitted.TryGetValue(field.Key, out var v) && v != null)
                {
                    result[field.Key] = field.Type == SourceFieldType.TextArea ? v : v.Trim();
                }
            }
            return result;
        }

        // The secrets to store: the submitted ones where given (blank = keep what's stored), less
        // any the client asked to clear, limited to the source's secret fields.
        public static Dictionary<string, string> MergeSecrets(IImagerySource source, IReadOnlyDictionary<string, string> stored,
            IReadOnlyDictionary<string, string>? submitted, IEnumerable<string>? clear) =>
            MergeSecrets(source.Descriptor, stored, submitted, clear);

        public static Dictionary<string, string> MergeSecrets(SourceDescriptor descriptor, IReadOnlyDictionary<string, string> stored,
            IReadOnlyDictionary<string, string>? submitted, IEnumerable<string>? clear)
        {
            var clearSet = new HashSet<string>(clear ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, string>();
            foreach (var field in descriptor.Fields.Where(f => f.Secret))
            {
                if (submitted != null && submitted.TryGetValue(field.Key, out var v) && !string.IsNullOrEmpty(v))
                {
                    result[field.Key] = v;
                }
                else if (!clearSet.Contains(field.Key) && stored.TryGetValue(field.Key, out var old) && !string.IsNullOrEmpty(old))
                {
                    result[field.Key] = old;
                }
            }
            return result;
        }

        public static Dictionary<string, string> ParseJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new Dictionary<string, string>();
            }
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();
        }

        public static string ToJson(IReadOnlyDictionary<string, string> values) => JsonSerializer.Serialize(values);
    }

    // Encrypts feed secrets for the database with ASP.NET Data Protection - the same keys that
    // protect sign-in cookies and password-reset tokens. On App Service they're kept in the site's
    // /home folder, which survives restarts and deploys. If the keys are ever lost, stored secrets
    // can't be read: the feed reports that, and someone re-enters them on its page.
    public class FeedSecretProtector
    {
        private readonly IDataProtector _protector;

        public FeedSecretProtector(IDataProtectionProvider provider)
        {
            _protector = provider.CreateProtector("timelapse.ExternalFeeds.Secrets.v1");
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
                throw new ImagerySourceException("The stored credentials for this feed can no longer be read (the server's encryption keys changed). Enter them again on the feed's page.", ex);
            }
        }

        // Which secrets are set, for the UI, without decrypting anything it doesn't need to.
        public List<string> SetKeys(string? stored)
        {
            try
            {
                return Unprotect(stored).Where(kv => !string.IsNullOrEmpty(kv.Value)).Select(kv => kv.Key).ToList();
            }
            catch (ImagerySourceException)
            {
                return new List<string>();
            }
        }
    }
}
