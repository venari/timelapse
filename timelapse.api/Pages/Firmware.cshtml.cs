using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using timelapse.api.Services;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.Pages
{
    // Firmware images for over-the-air updates - see Firmware in timelapse.core. Upload here (or
    // with scripts/upload_firmware.py), then pick one per device on the device edit page.
    [Authorize]
    public class FirmwareModel : PageModel
    {
        private readonly AppDbContext _appDbContext;
        private readonly FirmwareService _firmwareService;

        public FirmwareModel(AppDbContext appDbContext, FirmwareService firmwareService)
        {
            _appDbContext = appDbContext;
            _firmwareService = firmwareService;
        }

        public List<Firmware> Images {get; private set;} = new();
        // Firmware id -> devices targeting it, and board+version -> devices running it.
        public Dictionary<int, List<Device>> TargetedBy {get; private set;} = new();
        public Dictionary<string, List<Device>> RunningOn {get; private set;} = new();
        public string? Message {get; private set;}
        public string? Error {get; private set;}

        [BindProperty]
        public IFormFile? Upload {get; set;}
        [BindProperty]
        public string? Notes {get; set;}

        public void OnGet() => Load();

        [RequestSizeLimit(8 * 1024 * 1024)]
        public IActionResult OnPostUpload()
        {
            if (Upload == null || Upload.Length == 0)
            {
                Error = "Choose a firmware.bin to upload.";
                Load();
                return Page();
            }
            byte[] image;
            using (var ms = new MemoryStream())
            {
                Upload.CopyTo(ms);
                image = ms.ToArray();
            }
            var result = _firmwareService.Upload(image, Notes, User.Identity?.Name ?? "");
            if (result.Firmware == null)
            {
                Error = result.Error;
            }
            else
            {
                Message = $"Uploaded {result.Firmware.Version} for {result.Firmware.Board}.";
                Notes = null;
            }
            Load();
            return Page();
        }

        public IActionResult OnPostDelete(int id)
        {
            var firmware = _appDbContext.Firmware.FirstOrDefault(f => f.Id == id);
            if (firmware != null)
            {
                foreach (var device in _appDbContext.Devices.Where(d => d.TargetFirmwareId == id))
                {
                    _firmwareService.SetTarget(device, null);
                }
                _appDbContext.Firmware.Remove(firmware);
                _appDbContext.SaveChanges();
            }
            return RedirectToPage();
        }

        private void Load()
        {
            Images = _appDbContext.Firmware.OrderByDescending(f => f.UploadedAt).ToList();
            var devices = _appDbContext.Devices
                .Where(d => !d.Retired && (d.TargetFirmwareId != null || d.FirmwareVersion != null))
                .ToList();
            TargetedBy = devices.Where(d => d.TargetFirmwareId != null)
                .GroupBy(d => d.TargetFirmwareId!.Value)
                .ToDictionary(g => g.Key, g => g.ToList());
            RunningOn = devices.Where(d => d.FirmwareVersion != null)
                .GroupBy(d => d.FirmwareBoard + "|" + d.FirmwareVersion)
                .ToDictionary(g => g.Key, g => g.ToList());
        }
    }
}
