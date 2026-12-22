using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using timelapse.api.Helpers;
using timelapse.api.Services;
using timelapse.api.Storage;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ImageController : ControllerBase{

        public ImageController(AppDbContext appDbContext, ILogger<ImageController> logger, AccessService access, ImageStorage imageStorage){
            _appDbContext = appDbContext;
            _access = access;
            _logger = logger;
            _imageStorage = imageStorage;
        }

        private AppDbContext _appDbContext;
        private ILogger _logger;
        private ImageStorage _imageStorage;
        private AccessService _access;
        
        // ESP32 devices upload here directly, identified by SerialNumber - no user login
        // involved, so this stays open regardless of the class-level [Authorize] above.
        [AllowAnonymous]
        [HttpPost]
        public async Task<ActionResult<Image>> Post([FromForm] ImagePostModel model){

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

            var timestamp = model.Timestamp.HasValue?model.Timestamp.Value:DateTime.Now.ToUniversalTime();

            // Privacy masks are burnt in before the photo is stored - see ImageIngest. A photo that
            // needs masking but can't be decoded is dropped rather than stored unmasked, and still
            // answered 200: anything else makes the camera retry it forever and hold up its backlog.
            Image? image;
            try{
                using(var content = model.File.OpenReadStream()){
                    image = await ImageIngest.StoreAsync(_appDbContext, _imageStorage, _logger, device, content, model.File.FileName, timestamp);
                }
            } catch(StorageException ex){
                // The team's own storage couldn't take it (recorded on the location for its
                // admins). Not 200, so the camera keeps the photo and sends it again later -
                // it's never put in platform storage instead.
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = ex.Message });
            }
            if(image == null){
                // Not added to the context, so EF won't fill this in - and the camera reads its
                // config from the "device" in this reply.
                image = new Image(){
                    DeviceId = device.Id,
                    Timestamp = timestamp,
                    ReceivedAt = DateTime.UtcNow,
                    Device = device,
                };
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

        // The only way the UI asks for a photo: through here, so the access check applies. The
        // browser only ever gets a short-lived read link for the one photo it was allowed, never
        // credentials or a listing. A frame never changes, so the browser may keep it - the
        // image player relies on that to play frames it has already loaded.
        [HttpGet("Proxy/{imageId}")]
        public async Task<IActionResult> ProxyImage(int imageId){
            var image = _appDbContext.Images.FirstOrDefault(i => i.Id == imageId);
            
            if(image == null || !_access.CanViewImage(image)){
                return new NotFoundResult();
            }

            // Normally the browser is sent on to a short-lived signed link, so the photo comes
            // straight from its storage and its bytes never pass through (or are billed to) this
            // server. The redirect is private and cached for less than the link lasts, so the
            // player keeps hitting the browser cache while replaying frames.
            try{
                var link = await _imageStorage.DirectLinkAsync(_appDbContext, image, HttpContext.RequestAborted);
                if(link != null){
                    Response.Headers.CacheControl = $"private, max-age={(int)link.CacheRedirectFor.TotalSeconds}";
                    // The storage provider has no need to know which Envirocam page asked.
                    Response.Headers["Referrer-Policy"] = "no-referrer";
                    return Redirect(link.Url.AbsoluteUri);
                }
            } catch(StorageException ex){
                // Streaming below will fail the same way and say so.
                _logger.LogDebug(ex, "No direct link for image {ImageId}", image.Id);
            }

            (Stream Content, string ContentType)? blob;
            try{
                blob = await _imageStorage.OpenAsync(_appDbContext, image, HttpContext.RequestAborted);
            } catch(StorageException ex){
                _logger.LogWarning(ex, "Couldn't read image {ImageId} from storage location {StorageLocationId}: {Reason}", image.Id, image.StorageLocationId, ex.Message);
                return StatusCode(StatusCodes.Status502BadGateway);
            }
            if(blob == null){
                return new NotFoundResult();
            }
            Response.Headers.CacheControl = "private, max-age=604800, immutable";
            return new FileStreamResult(blob.Value.Content, blob.Value.ContentType);
        }
    }
}