using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using timelapse.api.Helpers;
using timelapse.core.Helpers;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class TelemetryController{

        public TelemetryController(AppDbContext appDbContext, ILogger<TelemetryController> logger, timelapse.api.Services.AccessService access){
            _appDbContext = appDbContext;
            _logger = logger;
            _access = access;
        }

        private timelapse.api.Services.AccessService _access;

        private AppDbContext _appDbContext;
        private ILogger _logger;

        // ESP32 devices upload here directly, identified by SerialNumber - no user login
        // involved, so this stays open regardless of the class-level [Authorize] above.
        [AllowAnonymous]
        [HttpPost]
        public ActionResult<Telemetry> Post([FromForm] TelemetryPostModel model,
                [FromHeader(Name = FirmwareReportHelper.VersionHeader)] string? firmwareVersion = null,
                [FromHeader(Name = FirmwareReportHelper.BoardHeader)] string? firmwareBoard = null,
                [FromHeader(Name = IrReportHelper.Header)] string? irStatus = null){

            // _logger.LogInformation("In Telemetry Post");
            // _logger.LogInformation("SerialNumber: " + model.SerialNumber);
            // _logger.LogInformation("Timestamp: " + model.Timestamp);

            Device device = _appDbContext.Devices.FirstOrDefault(d => d.SerialNumber == model.SerialNumber);

            if(device==null){
                UnregisteredDevice unregistered = _appDbContext.UnregisteredDevices.FirstOrDefault(d => d.SerialNumber == model.SerialNumber);

                if(unregistered==null){
                    unregistered = new UnregisteredDevice(){
                        SerialNumber = model.SerialNumber
                    };

                    _appDbContext.UnregisteredDevices.Add(unregistered);
                    _appDbContext.SaveChanges();
                }

                return new NotFoundResult();
            }

            Telemetry telemetry = new Telemetry(){
                DeviceId = device.Id,
                Timestamp = model.Timestamp.HasValue?model.Timestamp.Value:DateTime.Now.ToUniversalTime(),
                TemperatureC = model.TemperatureC,
                BatteryPercent = model.BatteryPercent,
                Status = model.Status,
                DiskSpaceFree = model.DiskSpaceFree,
                PendingImages = model.PendingImages,
                UploadedImages = model.UploadedImages,
                PendingTelemetry = model.PendingTelemetry,
                UploadedTelemetry = model.UploadedTelemetry,
                UptimeSeconds = model.UptimeSeconds,
                ReceivedAt = DateTime.UtcNow
            };
            _appDbContext.Telemetry.Add(telemetry);
            DeviceContactHelper.Record(device, _logger, firmwareVersion, firmwareBoard, irStatus);
            _appDbContext.SaveChanges();

            RecordGpsFixIfNew(device.Id, telemetry);

            return telemetry;
        }

        // Many records in one request - the ESP32 firmware's backlog upload. Posting one record per
        // request cost a full HTTPS round trip each (~0.5-1 s over LTE, ~30 s for a 26-record
        // backlog); this is one. All-or-nothing: an unreadable Records file is a 400 and nothing
        // is saved, so the device can fall back to single posts to isolate a bad record.
        // Returns the device config the same way Post() does (device), which is how config
        // changes reach the firmware - kept small (no echo of the saved rows) since the device
        // parses it into a fixed-size buffer.
        public const int MaxBatchRecords = 500;

        [AllowAnonymous]
        [HttpPost("Batch")]
        public ActionResult PostBatch([FromForm] TelemetryBatchPostModel model,
                [FromHeader(Name = FirmwareReportHelper.VersionHeader)] string? firmwareVersion = null,
                [FromHeader(Name = FirmwareReportHelper.BoardHeader)] string? firmwareBoard = null,
                [FromHeader(Name = IrReportHelper.Header)] string? irStatus = null){

            Device device = _appDbContext.Devices.FirstOrDefault(d => d.SerialNumber == model.SerialNumber);
            if(device==null){
                if(!_appDbContext.UnregisteredDevices.Any(d => d.SerialNumber == model.SerialNumber)){
                    _appDbContext.UnregisteredDevices.Add(new UnregisteredDevice(){ SerialNumber = model.SerialNumber });
                    _appDbContext.SaveChanges();
                }
                return new NotFoundResult();
            }

            List<TelemetryBatchRecord>? records;
            try{
                using var stream = model.Records.OpenReadStream();
                records = System.Text.Json.JsonSerializer.Deserialize<List<TelemetryBatchRecord>>(stream,
                    new System.Text.Json.JsonSerializerOptions{ PropertyNameCaseInsensitive = true });
            }
            catch(System.Text.Json.JsonException ex){
                _logger.LogWarning(ex, "Unreadable telemetry batch from {SerialNumber}", model.SerialNumber);
                return new BadRequestObjectResult("Records is not a valid JSON array of telemetry records");
            }

            if(records == null || records.Count == 0){
                return new BadRequestObjectResult("Records is empty");
            }
            if(records.Count > MaxBatchRecords){
                return new BadRequestObjectResult($"At most {MaxBatchRecords} records per batch");
            }

            var receivedAt = DateTime.UtcNow;
            var saved = records.Select(r => new Telemetry(){
                DeviceId = device.Id,
                Timestamp = r.Timestamp.HasValue ? r.Timestamp.Value : DateTime.Now.ToUniversalTime(),
                TemperatureC = r.TemperatureC,
                BatteryPercent = r.BatteryPercent,
                Status = r.Status,
                DiskSpaceFree = r.DiskSpaceFree,
                PendingImages = r.PendingImages,
                UploadedImages = r.UploadedImages,
                PendingTelemetry = r.PendingTelemetry,
                UploadedTelemetry = r.UploadedTelemetry,
                UptimeSeconds = r.UptimeSeconds,
                ReceivedAt = receivedAt
            }).ToList();

            _appDbContext.Telemetry.AddRange(saved);
            DeviceContactHelper.Record(device, _logger, firmwareVersion, firmwareBoard, irStatus);
            _appDbContext.SaveChanges();

            // Oldest first, and only when the fix changes - every record between fixes repeats the
            // same one (see RecordGpsFixIfNew), so this is usually a single lookup per batch.
            DateTime? lastFix = null;
            foreach(var t in saved.OrderBy(t => t.Timestamp)){
                if(t.GeoTimeRecorded is DateTime fix && fix != lastFix){
                    RecordGpsFixIfNew(device.Id, t);
                    lastFix = fix;
                }
            }

            return new OkObjectResult(new { accepted = saved.Count, device });
        }

        // Telemetry.GeoLatitude/GeoLongitude/GeoTimeRecorded parse the device's last GPS fix out
        // of Status - re-sent unchanged (see updateGeoLocationIfDue() in the .ino) in every
        // Telemetry post between actual fixes, so this only inserts a RecordedLocation when
        // GeoTimeRecorded is newer than the device's last recorded fix, not on every post. (0, 0)
        // is DeviceConfig's default before any real fix, so it's treated the same as "no fix yet".
        private void RecordGpsFixIfNew(int deviceId, Telemetry telemetry)
        {
            if (telemetry.GeoLatitude is not double latitude || telemetry.GeoLongitude is not double longitude
                || telemetry.GeoTimeRecorded is not DateTime fixTime) {
                return;
            }

            if (latitude == 0 && longitude == 0) {
                return;
            }

            var lastRecorded = _appDbContext.RecordedLocations
                .Where(r => r.DeviceId == deviceId)
                .OrderByDescending(r => r.Timestamp)
                .FirstOrDefault();

            if (lastRecorded != null && lastRecorded.Timestamp >= fixTime) {
                return;
            }

            _appDbContext.RecordedLocations.Add(new RecordedLocation {
                DeviceId = deviceId,
                Latitude = latitude,
                Longitude = longitude,
                Timestamp = fixTime,
            });
            _appDbContext.SaveChanges();
        }

        [HttpGet("GetLatest24HoursTelemetry")]
        public ActionResult<IEnumerable<Telemetry>> GetLatest24HoursTelemetry([FromQuery] int deviceId){
            _logger.LogInformation("Get latest 24 hours' telemetry");;

            return GetTelemetryBetweenDates(deviceId, new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day, DateTime.UtcNow.Hour, 0, 0).AddHours(-24), DateTime.UtcNow);
        }
 

        [HttpGet("GetTelemetryBetweenDates")]
        public ActionResult<IEnumerable<Telemetry>> GetTelemetryBetweenDates([FromQuery] int deviceId, DateTime startDate, DateTime endDate, bool aggregate = true){
            _logger.LogInformation("Get latest telemetry between {StartDate} and {EndDate}", startDate, endDate);

            if(_access.FindVisibleDevice(deviceId) == null){
                return new NotFoundResult();
            }

            List<Telemetry> telemetry = new List<Telemetry>();

            Device? device = _appDbContext.Devices
                .Include(d => d.Telemetries.Where(t =>t.Timestamp.ToUniversalTime() >= startDate.ToUniversalTime() && t.Timestamp.ToUniversalTime() <= endDate.ToUniversalTime()))
                .FirstOrDefault(d => d.Id == deviceId);

            if(device != null){
                telemetry =  device.Telemetries.OrderBy(t => t.Timestamp).ToList();
            }

            var next = _appDbContext.Telemetry
                .Where(t => t.DeviceId == deviceId && t.Timestamp.ToUniversalTime() > endDate.ToUniversalTime())
                .OrderBy(t => t.Timestamp)
                .FirstOrDefault();

            if(next!=null){
                telemetry.Add(next);
            }

            // ESP32S3 voltage to percentage hack
            foreach(var t in telemetry.Where(t => t.BatteryPercent == 0 && t.BatteryVoltage > 0)){
                t.BatteryPercent = VoltageToPercentageHelper.VoltageToPercentage(t.BatteryVoltage.Value/1000.0);
            }

            if(telemetry.Count==0){
                return new NotFoundObjectResult(telemetry);
            }

            // Caller opted out of bucketing (telemetry view "Full detail" toggle) - return every reading
            if (!aggregate)
            {
                return telemetry;
            }

            // Determine if we should aggregate based on the time span and data volume
            var timeSpan = endDate - startDate;
            var bucketSize = DetermineBucketSize(timeSpan, telemetry.Count);

            // If bucket size is null, return raw data
            if (bucketSize == null)
            {
                return telemetry;
            }

            // Aggregate the data and convert to Telemetry format
            var aggregatedData = AggregateDataToTelemetry(telemetry, startDate, endDate, bucketSize.Value, deviceId);
            return aggregatedData;
        }

        private TimeSpan? DetermineBucketSize(TimeSpan timeSpan, int dataPointCount)
        {
            const int targetDataPoints = 200; // Target number of data points to return
            
            // If we have few data points, no need to aggregate
            if (dataPointCount <= targetDataPoints)
            {
                return null; // Return raw data
            }

            // Calculate the ideal bucket size based on data density
            var totalMinutes = timeSpan.TotalMinutes;
            var idealBucketMinutes = totalMinutes / targetDataPoints;

            // Round to sensible intervals
            if (idealBucketMinutes < 5)
                return TimeSpan.FromMinutes(5);
            else if (idealBucketMinutes < 15)
                return TimeSpan.FromMinutes(15);
            else if (idealBucketMinutes < 30)
                return TimeSpan.FromMinutes(30);
            else if (idealBucketMinutes < 60)
                return TimeSpan.FromHours(1);
            else if (idealBucketMinutes < 180)
                return TimeSpan.FromHours(3);
            else if (idealBucketMinutes < 360)
                return TimeSpan.FromHours(6);
            else if (idealBucketMinutes < 720)
                return TimeSpan.FromHours(12);
            else
                return TimeSpan.FromDays(1);
        }

        private List<Telemetry> AggregateDataToTelemetry(List<Telemetry> telemetry, DateTime startDate, DateTime endDate, TimeSpan bucketSize, int deviceId)
        {
            var aggregatedList = new List<Telemetry>();

            for (var bucketStart = startDate; bucketStart < endDate; bucketStart = bucketStart.Add(bucketSize))
            {
                var bucketEnd = bucketStart.Add(bucketSize);
                if (bucketEnd > endDate) bucketEnd = endDate;

                var bucketData = telemetry.Where(t => t.Timestamp >= bucketStart && t.Timestamp < bucketEnd).ToList();
                
                if (bucketData.Count == 0)
                    continue;

                // Create a Telemetry object using average values
                var aggregated = new Telemetry
                {
                    // Use bucket start as timestamp
                    Timestamp = bucketStart,
                    DeviceId = deviceId,
                    
                    // Use average values for numeric fields
                    TemperatureC = (int)Math.Round(bucketData.Average(t => t.TemperatureC)),
                    BatteryPercent = (int)Math.Round(bucketData.Average(t => t.BatteryPercent)),
                    
                    // Average for optional fields if present
                    DiskSpaceFree = bucketData.Where(t => t.DiskSpaceFree.HasValue).Any() 
                        ? (int?)Math.Round(bucketData.Where(t => t.DiskSpaceFree.HasValue).Average(t => t.DiskSpaceFree.Value))
                        : null,
                    
                    UptimeSeconds = bucketData.Where(t => t.UptimeSeconds.HasValue).Any() 
                        ? (int?)Math.Round(bucketData.Where(t => t.UptimeSeconds.HasValue).Average(t => t.UptimeSeconds.Value))
                        : null,
                    
                    PendingImages = bucketData.Where(t => t.PendingImages.HasValue).Any() 
                        ? (int?)Math.Round(bucketData.Where(t => t.PendingImages.HasValue).Average(t => t.PendingImages.Value))
                        : null,
                    
                    UploadedImages = bucketData.Where(t => t.UploadedImages.HasValue).Any() 
                        ? (int?)Math.Round(bucketData.Where(t => t.UploadedImages.HasValue).Average(t => t.UploadedImages.Value))
                        : null,
                    
                    PendingTelemetry = bucketData.Where(t => t.PendingTelemetry.HasValue).Any() 
                        ? (int?)Math.Round(bucketData.Where(t => t.PendingTelemetry.HasValue).Average(t => t.PendingTelemetry.Value))
                        : null,
                    
                    UploadedTelemetry = bucketData.Where(t => t.UploadedTelemetry.HasValue).Any() 
                        ? (int?)Math.Round(bucketData.Where(t => t.UploadedTelemetry.HasValue).Average(t => t.UploadedTelemetry.Value))
                        : null,
                    
                    // Use representative status from middle of bucket
                    Status = bucketData.OrderBy(t => t.Timestamp).Skip(bucketData.Count / 2).FirstOrDefault()?.Status
                };

                aggregatedList.Add(aggregated);
            }

            // Always include the latest telemetry point (raw data) to ensure most recent reading is visible
            var latestPoint = telemetry
                .Where(t => t.Timestamp >= startDate && t.Timestamp <= endDate)
                .OrderByDescending(t => t.Timestamp)
                .FirstOrDefault();
            
            if (latestPoint != null)
            {
                // Check if the latest point is already very close to our last aggregated point
                var lastAggregated = aggregatedList.LastOrDefault();
                if (lastAggregated == null || (latestPoint.Timestamp - lastAggregated.Timestamp).TotalSeconds > 60)
                {
                    // Add the latest point only if it's more than 1 minute after the last aggregated point
                    aggregatedList.Add(latestPoint);
                }
            }

            return aggregatedList;
        }


    }
}