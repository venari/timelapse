using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using timelapse.core.models;
using timelapse.infrastructure;
using Microsoft.EntityFrameworkCore;
using timelapse.api.Helpers;
using timelapse.api.Services;
using Microsoft.AspNetCore.Authorization;


namespace timelapse.api.Pages
{
#pragma warning disable CS8618
#pragma warning disable CS8602

    [Authorize]
    public class DeviceEditModel : PageModel
    {
        private readonly ILogger<DeviceEditModel> _logger;
        private AppDbContext _appDbContext;
        private StorageHelper _storageHelper;
        private DeviceUpdateService _deviceUpdateService;
        private FirmwareService _firmwareService;

        // Over-the-air update target - see Device.TargetFirmwareId. Bound separately from Device so
        // it goes through FirmwareService.SetTarget (board check, copying the size/hash).
        [BindProperty]
        public int? TargetFirmwareId {get; set;}

        // Images offered in the target dropdown: the device's own board if it has reported one.
        public List<Firmware> FirmwareChoices {get; private set;} = new();

        // public List<Device> devices {get;}

        public string BasemapURL {get;}

        // [BindProperty]
        // public DeviceLocation CurrentLocation {get; set;}

        [BindProperty]
        public bool LocationMoved {get; set;}

        [BindProperty]
        public string? LocationDescription {get; set;}

        [BindProperty]
        public double? Longitude {get; set;}

        [BindProperty]
        public double? Latitude {get; set;}

        [BindProperty]
        public int? Heading {get; set;}

        [BindProperty]
        public int? Pitch {get; set;}

        [BindProperty]
        public int? HeightMM {get; set;}

        public DeviceEditModel(ILogger<DeviceEditModel> logger, AppDbContext appDbContext, IConfiguration configuration, DeviceUpdateService deviceUpdateService, FirmwareService firmwareService)
        {
            _firmwareService = firmwareService;
            _logger = logger;
            _appDbContext = appDbContext;
            _deviceUpdateService = deviceUpdateService;
            // devices = _appDbContext.Devices
            //     // .Include(d => d.Telemetries)
            //     // .Include(d => d.Images)
            //     // .AsSplitQuery()
            //     .ToList();

            BasemapURL = configuration["LINZ-Aerial-Imagery-Basemap-XYZ-Template"];
            string basemapAPIKey = configuration["LINZApiKey"];
            BasemapURL = BasemapURL.Replace("<LINZ-api-key>", basemapAPIKey);
        }
 
        public IActionResult OnGet(int id)
        {
            Device = _appDbContext.Devices
                .Include(d => d.DeviceLocations)
                .FirstOrDefault(d => d.Id == id);
            
            if(Device.CurrentLocation != null){
                Longitude = Device.CurrentLocation.Longitude;
                Latitude = Device.CurrentLocation.Latitude;
                Heading = Device.CurrentLocation.Heading;
                Pitch = Device.CurrentLocation.Pitch;
                HeightMM = Device.CurrentLocation.HeightMM;
                LocationDescription = Device.CurrentLocation.Description;
            }

            if (Device == null)
            {
                return NotFound();
            }

            TargetFirmwareId = Device.TargetFirmwareId;
            LoadFirmwareChoices(Device);
            return Page();
        }

        [BindProperty]
        public Device Device { get; set; }

        // To protect from overposting attacks, see https://aka.ms/RazorPagesCRUD
        public async Task<IActionResult> OnPostAsync(int id)
        {
            var device = _appDbContext.Devices
            .Include(d => d.DeviceLocations)
            .FirstOrDefault(d => d.Id == id);

            var request = new DeviceUpdateRequest{
                Name = Device.Name,
                Description = Device.Description,
                ShortDescription = Device.ShortDescription,
                SupportMode = Device.SupportMode,
                MonitoringMode = Device.MonitoringMode,
                HibernateMode = Device.HibernateMode,
                PowerOff = Device.PowerOff,
                Service = Device.Service,
                WideAngle = Device.WideAngle,
                Retired = Device.Retired,
                SleepDuringNight = Device.SleepDuringNight,
                DaytimeStartsAtH = Device.DaytimeStartsAtH,
                DaytimeEndsAtH = Device.DaytimeEndsAtH,
                UtcOffsetMinutes = Device.UtcOffsetMinutes,
                CameraIntervalS = Device.CameraIntervalS,
                ApiUrl = Device.ApiUrl,
                Hflip = Device.Hflip,
                Vflip = Device.Vflip,
                EnableLongExposureAtNight = Device.EnableLongExposureAtNight,
                LongExposureXclkHz = Device.LongExposureXclkHz,
                GeoIntervalS = Device.GeoIntervalS,
                AutoSyncPeriodS = Device.AutoSyncPeriodS,
                ConfigCheckIntervalS = Device.ConfigCheckIntervalS,
                ResetSetupApAttempts = Device.ResetSetupApAttempts,
                WifiEnabled = Device.WifiEnabled,
                CellularEnabled = Device.CellularEnabled,
                WifiSsid = Device.WifiSsid ?? "",
                WifiPassword = Device.WifiPassword ?? "",
                NetworkConfigRevision = Device.NetworkConfigRevision,
                AllowFirmwareOverCellular = Device.AllowFirmwareOverCellular,
                Location = new DeviceLocationUpdateRequest{
                    LocationMoved = LocationMoved,
                    Description = LocationDescription,
                    Latitude = Latitude,
                    Longitude = Longitude,
                    Heading = Heading,
                    Pitch = Pitch,
                    HeightMM = HeightMM,
                }
            };

            var result = _deviceUpdateService.ApplyUpdate(device, request);

            var firmwareError = _firmwareService.SetTarget(device, TargetFirmwareId);
            if(firmwareError != null){
                result.Success = false;
                result.Errors["TargetFirmwareId"] = firmwareError;
            }

            if(!result.Success){
                LoadFirmwareChoices(device);
                // The bound Device lacks the read-only firmware report fields - show the stored ones.
                Device.FirmwareVersion = device.FirmwareVersion;
                Device.FirmwareBoard = device.FirmwareBoard;
                Device.FirmwareReportedAt = device.FirmwareReportedAt;
                Device.FirmwareUpdateStatus = device.FirmwareUpdateStatus;
                Device.FirmwareUpdateStatusAt = device.FirmwareUpdateStatusAt;
                foreach(var error in result.Errors){
                    // Network config errors are keyed by Device property name - prefix them so
                    // they land next to their fields (asp-validation-for="Device.WifiSsid" etc.).
                    var key = error.Key is "WifiEnabled" or "CellularEnabled" or "WifiSsid" or "WifiPassword"
                        ? "Device." + error.Key : error.Key;
                    ModelState.AddModelError(key, error.Value);
                }
                return Page();
            }

            await _appDbContext.SaveChangesAsync();

            return RedirectToPage("./Index");
        }

        private void LoadFirmwareChoices(Device device)
        {
            FirmwareChoices = _appDbContext.Firmware
                .Where(f => string.IsNullOrEmpty(device.FirmwareBoard) || f.Board == device.FirmwareBoard)
                .OrderByDescending(f => f.UploadedAt)
                .ToList();
        }
    }
//#pragma warning restore CS8618
//#pragma warning restore CS8602
}
