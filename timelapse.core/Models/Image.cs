using System.ComponentModel.DataAnnotations;


namespace timelapse.core.models;

public class ImageSubset{
    public int Id {get; set;}
    public DateTime Timestamp {get; set;}
    public Uri BlobUri {get; set;}
}

public class Image
{
    public int Id {get; set;}
    [Required]
    public DateTime Timestamp {get; set;}
    // [Required]
    // public IFormFile file {get; set;}
    // Where the photo is in the platform's storage. Null when it's in a team's own storage
    // (StorageLocationId and StorageKey below).
    public Uri? BlobUri {get; set;}

    // When the API received the upload (UTC), as opposed to Timestamp, when the photo was taken.
    // The difference is how long the photo sat on the camera before reaching us (see the camera
    // trends page). Null for rows from before this was recorded (2026-12). Not serialised: the
    // board parses this response for its config and has no use for it.
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? ReceivedAt {get; set;}

    // Where the photo is stored when it isn't in the platform's storage: the team's storage
    // location it was written to, and its key there. Null for platform storage (BlobUri then
    // says where). Kept per image, so a site moving to other storage leaves old photos readable.
    // Not serialised: the board has no use for them, and a team's bucket layout stays private.
    [System.Text.Json.Serialization.JsonIgnore]
    public int? StorageLocationId {get; set;}
    [System.Text.Json.Serialization.JsonIgnore]
    public string? StorageKey {get; set;}

    [Required]
    public int DeviceId {get; set;}
    public Device Device {get; set;}
}