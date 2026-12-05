using System.ComponentModel.DataAnnotations;

namespace timelapse.api{

    public class ImagePostModel
    {
        [Required]
        public string SerialNumber {get; set;}
        public DateTime? Timestamp {get; set;}
        [Required]
        public IFormFile File {get; set;}
        // Set when this image was taken for an ad-hoc capture request - see
        // Device.AdhocCaptureRequestId.
        public int? AdhocRequestId {get; set;}
    }
}