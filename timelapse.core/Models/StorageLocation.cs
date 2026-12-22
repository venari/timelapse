namespace timelapse.core.models;

// Somewhere a team keeps its own photos instead of the platform's storage - an S3 bucket, an Azure
// container, and so on (Provider says which; see IStorageProvider in the API). A team, project or
// site points at one with StorageLocationId; the most specific wins, and with none the platform's
// storage is used. Each Image records the location it was written to, so switching a site to
// another location only affects new photos - old ones keep loading from where they are.
public class StorageLocation
{
    public int Id {get; set;}
    public int TeamId {get; set;}
    public Team Team {get; set;} = null!;
    public string Name {get; set;} = "";
    // The provider's type key, e.g. "s3" or "azure-blob".
    public string Provider {get; set;} = "";
    // The provider's non-secret settings (bucket, endpoint, ...), JSON object of strings.
    public string Settings {get; set;} = "{}";
    // Keys and passwords, encrypted with ASP.NET Data Protection. Never sent to the browser.
    public string? Secrets {get; set;}
    public DateTime CreatedAt {get; set;} = DateTime.UtcNow;
    // When the credentials were last checked by writing and reading back a test file.
    public DateTime? VerifiedAt {get; set;}
    // The last time a photo couldn't be written here, and why. Cleared by the next good write.
    public DateTime? LastErrorAt {get; set;}
    public string? LastError {get; set;}
}
