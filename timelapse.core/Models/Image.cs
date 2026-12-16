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
    public Uri BlobUri {get; set;}

    // When the API received the upload (UTC), as opposed to Timestamp, when the photo was taken.
    // The difference is how long the photo sat on the camera before reaching us (see the camera
    // trends page). Null for rows from before this was recorded (2026-12). Not serialised: the
    // board parses this response for its config and has no use for it.
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? ReceivedAt {get; set;}

    [Required]
    public int DeviceId {get; set;}
    public Device Device {get; set;}
}