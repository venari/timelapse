namespace timelapse.core.models;

// An external imagery feed: somewhere outside our own cameras that the API fetches photos from on
// a schedule - an HTTP snapshot URL today, later perhaps S3 buckets, video streams or vendor APIs.
// What kind it is (SourceType) picks the IImagerySource in timelapse.api/ExternalImagery that
// knows how to talk to it; Settings and the encrypted Secrets are that source's own fields.
//
// Each feed is backed by its own Device row (DeviceId, one to one), and the photos it fetches are
// ordinary Image rows on that device. So a feed is placed on viewpoints, masked, browsed, turned
// into events and shown on the trends page exactly like a camera, without any of that knowing.
public class ExternalFeed
{
    public int Id {get; set;}

    public int DeviceId {get; set;}
    public Device Device {get; set;} = null!;

    // Which IImagerySource handles this feed, e.g. "http". Matches SourceDescriptor.Type.
    public string SourceType {get; set;} = "";

    // The source's non-secret fields (URL, auth type, user name...), as a JSON object of strings.
    public string Settings {get; set;} = "{}";

    // The source's secret fields (passwords, tokens, keys), as a JSON object of strings encrypted
    // with ASP.NET Data Protection (see FeedSecretProtector). Never sent to the browser: the UI
    // only learns which ones are set. Null = none.
    public string? Secrets {get; set;}

    // Where the source got to, opaque to everything but the source - e.g. the HTTP source's
    // ETag/Last-Modified and the hash of the last photo, so an unchanged photo isn't stored
    // twice. Reset whenever the settings change.
    public string? State {get; set;}

    // How often to poll, in seconds.
    public int PollIntervalS {get; set;} = 900;
    public bool Enabled {get; set;} = true;

    // When the worker should next poll it (UTC). Also the claim the worker takes before polling,
    // so two app instances (e.g. old and new during a deploy) don't poll the same feed at once.
    public DateTime NextPollAt {get; set;}

    // Status, for the feed's page. LastError is null after a successful poll.
    public DateTime? LastPollAt {get; set;}
    public DateTime? LastSuccessAt {get; set;}
    public DateTime? LastImageAt {get; set;}
    public string? LastError {get; set;}
    // How the last stored photo's time was decided, when that's worth knowing - for feeds that read
    // the time from the photo itself ("Read "21-12-2026 10:19:45" from the photo", or why it
    // couldn't and the fetch time was used). Null otherwise.
    public string? LastImageTimeNote {get; set;}
    // How far the times read from recent photos were from when they were fetched, in seconds (JSON
    // array, newest last) - for suggesting a clock correction (see ClockSuggestion in the API).
    // Cleared when the settings change.
    public string? RecentClockOffsets {get; set;}
    public int ConsecutiveFailures {get; set;}

    public DateTime CreatedAt {get; set;}
}
