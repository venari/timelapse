using System.Text.Json.Serialization;

namespace timelapse.api.ExternalImagery
{
    // External imagery sources: the places an ExternalFeed can fetch photos from.
    //
    // To add a kind of source (S3 bucket, video stream, a vendor API...): implement IImagerySource
    // and register it in Program.cs (AddSingleton<IImagerySource, YourSource>()). Its descriptor's
    // fields are what the feed form shows and what the API accepts and stores - secret fields
    // encrypted - so nothing else needs to change: not the database, the controller or the web app.

    [JsonConverter(typeof(JsonStringEnumConverter))]
    // Region: an area of the photo, "x,y,w,h" as fractions of its width and height - drawn on a
    // sample photo in the form.
    // ImageSelector: a CSS selector picking an image out of a web page - the form offers a
    // picker (Find images) for it.
    public enum SourceFieldType { Text, Url, Password, Number, Select, TextArea, Region, ImageSelector }

    public record SourceFieldOption(string Value, string Label);

    // Only show (and only require) a field when another field has one of these values - e.g. the
    // password only for basic or digest authentication.
    public record SourceFieldCondition(string Field, IReadOnlyList<string> Values);

    // One field of a source's settings. Secret fields are stored encrypted, never sent back to
    // the browser, and kept as they are when an edit leaves them blank.
    public record SourceField(
        string Key,
        string Label,
        SourceFieldType Type,
        bool Required = false,
        bool Secret = false,
        string? Help = null,
        string? Default = null,
        string? Placeholder = null,
        IReadOnlyList<SourceFieldOption>? Options = null,
        SourceFieldCondition? ShowWhen = null,
        // Which part of the form it's in - fields with the same section go together. Null is the
        // source's own connection settings.
        string? Section = null);

    public record SourceDescriptor(
        string Type,
        string Name,
        string Description,
        IReadOnlyList<SourceField> Fields,
        // The shortest polling interval allowed, in seconds.
        int MinPollIntervalS = 60);

    // A feed's settings as the source sees them: every field by key, secrets decrypted. Missing
    // fields read as "" (or the field's default).
    public class FeedConfig
    {
        private readonly IReadOnlyDictionary<string, string> _settings;
        private readonly IReadOnlyDictionary<string, string> _secrets;

        public FeedConfig(IReadOnlyDictionary<string, string> settings, IReadOnlyDictionary<string, string> secrets)
        {
            _settings = settings;
            _secrets = secrets;
        }

        public string Get(string key, string fallback = "") =>
            _settings.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v) ? v
            : _secrets.TryGetValue(key, out var s) && !string.IsNullOrEmpty(s) ? s
            : fallback;

        // The same configuration with one plain setting replaced - for a source that hands part
        // of its work to another (a web page source fetching the image it found).
        public FeedConfig With(string key, string value) =>
            new(new Dictionary<string, string>(_settings) { [key] = value }, _secrets);
    }

    // One photo fetched from a source. CapturedAt is when the source says it was taken, if it
    // says; otherwise the photo is stamped with the time it was fetched. SourceRef identifies it
    // at the source (an object key, a URL) - for logs and the stored file's name.
    public record FetchedImage(byte[] Bytes, DateTime? CapturedAt = null, string? SourceRef = null);

    // What one poll got: any number of new photos (none if nothing changed; several for a source
    // with a backlog, like a bucket), the source's state to hand to the next poll, and a short
    // note for the log ("unchanged", "3 new objects").
    public record FetchResult(IReadOnlyList<FetchedImage> Images, string? State, string? Note = null);

    // A problem the person setting up the feed can fix (wrong URL, bad password, not an image).
    // Its message is shown to them as is; anything else is logged and shown generically.
    public class ImagerySourceException : Exception
    {
        public ImagerySourceException(string message, Exception? inner = null) : base(message, inner) { }
    }

    public interface IImagerySource
    {
        SourceDescriptor Descriptor { get; }

        // Checks beyond what the descriptor already enforces (required fields, select values,
        // number and URL formats - see FeedSettingsValidator). Returns problems, none if fine.
        IEnumerable<string> Validate(FeedConfig config) => Array.Empty<string>();

        // Fetches whatever is new since `state` (null on the first poll, or after the settings
        // changed). Throws ImagerySourceException for problems worth showing the user.
        Task<FetchResult> FetchAsync(FeedConfig config, string? state, CancellationToken cancellationToken);
    }

    public class ImagerySourceRegistry
    {
        private readonly Dictionary<string, IImagerySource> _sources;

        public ImagerySourceRegistry(IEnumerable<IImagerySource> sources)
        {
            _sources = sources.ToDictionary(s => s.Descriptor.Type, StringComparer.OrdinalIgnoreCase);
        }

        public IReadOnlyCollection<IImagerySource> All => _sources.Values;

        public IImagerySource? Find(string? type) =>
            type != null && _sources.TryGetValue(type, out var source) ? source : null;
    }
}
