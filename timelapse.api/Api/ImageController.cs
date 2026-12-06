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
    public class ImageController{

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
                // file = model.file
            };

            string blobName = device.Id + "_" + model.File.FileName;
            image.BlobUri = _storageHelper.Upload(blobName, model.File.OpenReadStream());

            // _logger.LogInformation("Add Image");
            _appDbContext.Images.Add(image);
            DeviceContactHelper.Record(device);
            if(model.AdhocRequestId.HasValue && device.AdhocCaptureRequestedAt != null
                    && model.AdhocRequestId.Value == device.AdhocCaptureRequestId){
                _logger.LogInformation($"Device {device.Id} fulfilled ad-hoc capture request {device.AdhocCaptureRequestId}, " +
                                       $"requested {device.AdhocCaptureRequestedAt:u}");
                device.AdhocCaptureRequestedAt = null;
            }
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

            // return new RedirectResult(image.BlobUri.ToString() + _storageHelper.SasToken);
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

        // The only way the UI loads image bytes: through here, so the access check applies. The
        // blob container's SAS token covers every blob, so it must never reach a browser.
        [HttpGet("Proxy/{imageId}")]
        public async Task<IActionResult> ProxyImage(int imageId){
            var image = _appDbContext.Images.FirstOrDefault(i => i.Id == imageId);
            
            if(image == null || !_access.CanViewImage(image)){
                return new NotFoundResult();
            }

            // Get the image from blob storage with SAS token
            var imageUrl = image.BlobUri + _storageHelper.SasToken;
            
            using var httpClient = new HttpClient();
            var response = await httpClient.GetAsync(imageUrl);
            
            if (!response.IsSuccessStatusCode){
                return new StatusCodeResult((int)response.StatusCode);
            }

            var imageBytes = await response.Content.ReadAsByteArrayAsync();
            var contentType = response.Content.Headers.ContentType?.ToString() ?? "image/jpeg";
            
            return new FileContentResult(imageBytes, contentType);
        }
    }
}