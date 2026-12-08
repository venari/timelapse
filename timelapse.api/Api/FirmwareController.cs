using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using timelapse.api.Helpers;
using timelapse.api.Services;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    public class FirmwareUploadModel
    {
        public IFormFile File {get; set;}
        public string? Notes {get; set;}
    }

    public class FirmwareStatusPostModel
    {
        public string SerialNumber {get; set;}
        public string Status {get; set;}
    }

    // Over-the-air firmware updates - see Firmware and Device.TargetFirmwareId in timelapse.core.
    // Upload/list/delete need a login (scripts/upload_firmware.py logs in via api/Auth/Login);
    // Binary and Status are for the board itself and need its X-Device-Secret instead.
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class FirmwareController : ControllerBase {

        public FirmwareController(AppDbContext appDbContext, ILogger<FirmwareController> logger, FirmwareService firmwareService, AccessService access){
            _appDbContext = appDbContext;
            _access = access;
            _logger = logger;
            _firmwareService = firmwareService;
        }

        private readonly AppDbContext _appDbContext;
        private readonly ILogger _logger;
        private readonly FirmwareService _firmwareService;
        private readonly AccessService _access;

        // Newest first, each with the (non-retired) devices targeting it and running it - what the
        // React Firmware page shows.
        [HttpGet]
        // Readable by any logged-in user (the device edit page lists it); the devices listed under
        // each image are only the ones the user can see. Upload/delete and setting a device's
        // target are Venari staff only.
        public ActionResult<IEnumerable<object>> List(){
            var devices = _access.VisibleDevices(_appDbContext.Devices)
                .Where(d => !d.Retired && (d.TargetFirmwareId != null || d.FirmwareVersion != null))
                .Select(d => new { d.Id, d.Name, d.TargetFirmwareId, d.FirmwareVersion, d.FirmwareBoard })
                .ToList();
            return _appDbContext.Firmware
                .OrderByDescending(f => f.UploadedAt)
                .ToList()
                .Select(f => (object)new {
                    f.Id, f.Version, f.Board, f.SizeBytes, f.Sha256, f.Notes, f.UploadedAt, f.UploadedBy,
                    TargetedBy = devices.Where(d => d.TargetFirmwareId == f.Id).Select(d => new { d.Id, d.Name }),
                    RunningOn = devices.Where(d => d.FirmwareVersion == f.Version && d.FirmwareBoard == f.Board)
                        .Select(d => new { d.Id, d.Name }),
                })
                .ToList();
        }

        [HttpPost]
        [Authorize(Roles = timelapse.api.Data.DbInitializer.RoleName_Admin)]
        [RequestSizeLimit(8 * 1024 * 1024)]
        public ActionResult<Firmware> Upload([FromForm] FirmwareUploadModel model){
            if(model.File == null){
                return BadRequest(new { error = "No file" });
            }
            byte[] image;
            using(var ms = new MemoryStream()){
                model.File.CopyTo(ms);
                image = ms.ToArray();
            }
            var result = _firmwareService.Upload(image, model.Notes, User.Identity?.Name ?? "");
            if(result.Firmware == null){
                return BadRequest(new { error = result.Error });
            }
            return result.Firmware;
        }

        // The board's download. Only the image the device is currently targeted at - so a leaked
        // secret can't be used to pull arbitrary images, and a stale request after the target
        // changed fails cleanly. Sent with a Content-Length (File() on a byte[]), which the
        // board's streaming reader relies on.
        [AllowAnonymous]
        [HttpGet("{id}/Binary")]
        public ActionResult Binary(int id, [FromQuery] string serialNumber,
                [FromHeader(Name = DeviceSecretHelper.Header)] string? deviceSecret){
            var device = _appDbContext.Devices.FirstOrDefault(d => d.SerialNumber == serialNumber);
            if(device == null){
                return NotFound();
            }
            var denied = DeviceSecretHelper.Check(device, deviceSecret, _logger, "Firmware/Binary");
            if(denied != null){
                return denied;
            }
            _appDbContext.SaveChanges();   // in case the secret was just registered
            if(device.TargetFirmwareId != id){
                return NotFound();
            }
            var firmware = _appDbContext.Firmware.FirstOrDefault(f => f.Id == id);
            if(firmware == null){
                return NotFound();
            }
            _logger.LogInformation("Device {DeviceId} downloading firmware {FirmwareId} ({FirmwareVersion})", device.Id, firmware.Id, firmware.Version);
            return File(_firmwareService.Download(firmware), "application/octet-stream");
        }

        // The board reporting how an update went (downloaded, installed, rolled back, ...).
        [AllowAnonymous]
        [HttpPost("Status")]
        public ActionResult Status([FromForm] FirmwareStatusPostModel model,
                [FromHeader(Name = DeviceSecretHelper.Header)] string? deviceSecret){
            var device = _appDbContext.Devices.FirstOrDefault(d => d.SerialNumber == model.SerialNumber);
            if(device == null){
                return NotFound();
            }
            var denied = DeviceSecretHelper.Check(device, deviceSecret, _logger, "Firmware/Status");
            if(denied != null){
                return denied;
            }
            var status = (model.Status ?? "").Trim();
            if(status.Length > 500){
                status = status.Substring(0, 500);
            }
            device.FirmwareUpdateStatus = status;
            device.FirmwareUpdateStatusAt = DateTime.UtcNow;
            _appDbContext.SaveChanges();
            _logger.LogInformation("Device {DeviceId} firmware status: {FirmwareStatus}", device.Id, status);
            return Ok();
        }

        [HttpDelete("{id}")]
        [Authorize(Roles = timelapse.api.Data.DbInitializer.RoleName_Admin)]
        public ActionResult Delete(int id){
            var firmware = _appDbContext.Firmware.FirstOrDefault(f => f.Id == id);
            if(firmware == null){
                return NotFound();
            }
            foreach(var device in _appDbContext.Devices.Where(d => d.TargetFirmwareId == id)){
                _firmwareService.SetTarget(device, null);
            }
            _appDbContext.Firmware.Remove(firmware);
            _appDbContext.SaveChanges();
            return Ok();
        }
    }
}
