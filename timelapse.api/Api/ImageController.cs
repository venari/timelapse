using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using timelapse.api.Helpers;
using timelapse.api.Services;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ImageController : ControllerBase{

        public ImageController(AppDbContext appDbContext, ILogger<ImageController> logger, IConfiguration configuration, IMemoryCache memoryCache, AccessService access){
            _appDbContext = appDbContext;
            _access = access;
            _logger = logger;
            _storageHelper = new StorageHelper(configuration, logger, memoryCache);
        }

        private AppDbContext _appDbContext;
        private ILogger _logger;
        private StorageHelper _storageHelper;
        private AccessService _access;
        
        // ESP32 devices upload here directly, identified by SerialNumber - no user login
        // involved, so this stays open regardless of the class-level [Authorize] above.
        [AllowAnonymous]
        [HttpPost]
        public ActionResult<Image> Post([FromForm] ImagePostModel model){

            // _logger.LogInformation("In Image Post");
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

            Image image = new Image(){
                DeviceId = device.Id,
                Timestamp = model.Timestamp.HasValue?model.Timestamp.Value:DateTime.Now.ToUniversalTime(),
                ReceivedAt = DateTime.UtcNow,
                // file = model.file
            };

            // Privacy masks are burnt in before the photo is stored - see PrivacyMask. A photo that
            // needs masking but can't be decoded is dropped rather than stored unmasked, and still
            // answered 200: anything else makes the camera retry it forever and hold up its backlog.
            var stored = true;
            var masks = PrivacyMask.ForUpload(_appDbContext, device, image.Timestamp.ToUniversalTime());
            Stream content;
            if(masks.Count > 0){
                using var original = new MemoryStream();
                model.File.CopyTo(original);
                var masked = PrivacyMask.Apply(original.ToArray(), masks);
                if(masked == null){
                    _logger.LogWarning("Dropped image {FileName} from device {DeviceId}: it has a privacy mask but the photo couldn't be decoded ({Bytes} bytes)",
                        model.File.FileName, device.Id, model.File.Length);
                    stored = false;
                    content = Stream.Null;
                } else {
                    content = new MemoryStream(masked);
                }
            } else {
                content = model.File.OpenReadStream();
            }

            if(stored){
                string blobName = device.Id + "_" + model.File.FileName;
                using(content){
                    image.BlobUri = _storageHelper.Upload(blobName, content);
                }
                _appDbContext.Images.Add(image);
            } else {
                // Not added to the context, so EF won't fill this in - and the camera reads its
                // config from the "device" in this reply.
                image.Device = device;
            }
            // Before DeviceContactHelper.Record, which would otherwise stamp the request as
            // delivered by this very upload and skew the timings.
            if(model.AdhocRequestId.HasValue){
                if(device.AdhocCaptureRequestedAt != null && model.AdhocRequestId.Value == device.AdhocCaptureRequestId){
                    AdhocCaptureLog.Fulfilled(_logger, device, image.Timestamp);
                    device.AdhocCaptureRequestedAt = null;
                } else {
                    AdhocCaptureLog.Stale(_logger, device, model.AdhocRequestId.Value);
                }
            }
            DeviceContactHelper.Record(device, _logger);
            _appDbContext.SaveChanges();
            return image;
        }

        // Needed by the React Event-creation flow to look up the image (and its
        // device) the user was viewing when they clicked "Create Event".
        [HttpGet("{id}")]
        public ActionResult<Image> GetImage(int id){
            var image = _appDbContext.Images.FirstOrDefault(i => i.Id == id);

            if(image==null || !_access.CanViewImage(image)){
                return new NotFoundResult();
            }

            return image;
        }

        // Device-level browsing (the camera's own page): every image the camera took, whatever
        // site it was on - so only for the camera's owner team. Site users browse a viewpoint
        // instead (SitesController).
        [HttpGet("GetImageAtOrAround")]
        public ActionResult<Image> GetImageAtOrAround([FromQuery] int deviceId, DateTime timestamp, bool forwards){
            // Fowards == true - get at or after timestamp
            // Forwards == false - get at or before timestamp
            
            Device device = _access.FindVisibleDevice(deviceId);

            if(device==null){
                return new NotFoundResult();
            }

            Image image = null;
            
            if(forwards){
                image = _appDbContext.Images
                    .Where(i => i.DeviceId == device.Id && i.Timestamp >= timestamp.ToUniversalTime())
                    .OrderBy(i => i.Timestamp)
                    .FirstOrDefault();
            } else {
                image = _appDbContext.Images
                    .Where(i => i.DeviceId == device.Id && i.Timestamp <= timestamp.ToUniversalTime())
                    .OrderBy(i => i.Timestamp)
                    .LastOrDefault();
            }
            if(image==null){
                return new NotFoundResult();
            }

            return image;
        }

        [HttpGet("GetImagesBetweenDates")]
        public ActionResult<IEnumerable<Image>> GetImagesBetweenDates([FromQuery] int deviceId, DateTime startDate, DateTime endDate){
            Device device = _access.FindVisibleDevice(deviceId);

            if(device==null){
                return new NotFoundResult();
            }

            var images = _appDbContext.Images
                .Where(i => i.DeviceId == device.Id && i.Timestamp >= startDate.ToUniversalTime() && i.Timestamp <= endDate.ToUniversalTime())
                .OrderBy(i => i.Timestamp)
                .ToList();

            return images;
        }

        // The only way the UI loads image bytes: through here, so the access check applies (blobs
        // are never exposed to the browser directly). A frame never changes, so the browser may
        // keep it - the image player relies on that to play frames it has already loaded.
        [HttpGet("Proxy/{imageId}")]
        public async Task<IActionResult> ProxyImage(int imageId){
            var image = _appDbContext.Images.FirstOrDefault(i => i.Id == imageId);
            
            if(image == null || !_access.CanViewImage(image)){
                return new NotFoundResult();
            }

            var blob = image.BlobUri == null ? null : await _storageHelper.OpenBlobAsync(image.BlobUri);
            if(blob == null){
                return new NotFoundResult();
            }
            Response.Headers.CacheControl = "private, max-age=604800, immutable";
            return new FileStreamResult(blob.Value.Content, blob.Value.ContentType);
        }
    }
}