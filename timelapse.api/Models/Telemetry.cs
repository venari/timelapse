using System.ComponentModel.DataAnnotations;

namespace timelapse.api{
    
    public class TelemetryPostModel
    {
        [Required]
        public string SerialNumber {get; set;}
        public DateTime? Timestamp {get; set;}
        [Required]
        public int TemperatureC {get; set;}
        [Required]
        public int BatteryPercent {get; set;}
        
        public string? Status {get; set;}
        public int? DiskSpaceFree {get; set;}
        public int? UptimeSeconds {get; set;}
        public int? PendingImages {get; set;}
        public int? UploadedImages {get; set;}
        public int? PendingTelemetry {get; set;}
        public int? UploadedTelemetry {get; set;}
    }

    // POST api/Telemetry/Batch - many records from one device in one request (see
    // TelemetryController.PostBatch). Records is a JSON file part rather than a form field so the
    // ESP32 can stream a large backlog straight off its SD card.
    public class TelemetryBatchPostModel
    {
        [Required]
        public string SerialNumber {get; set;}
        [Required]
        public IFormFile Records {get; set;}
    }

    // One element of TelemetryBatchPostModel.Records - same fields as TelemetryPostModel minus
    // SerialNumber, which is per batch.
    public class TelemetryBatchRecord
    {
        public DateTime? Timestamp {get; set;}
        public int TemperatureC {get; set;}
        public int BatteryPercent {get; set;}
        public string? Status {get; set;}
        public int? DiskSpaceFree {get; set;}
        public int? UptimeSeconds {get; set;}
        public int? PendingImages {get; set;}
        public int? UploadedImages {get; set;}
        public int? PendingTelemetry {get; set;}
        public int? UploadedTelemetry {get; set;}
    }
}
