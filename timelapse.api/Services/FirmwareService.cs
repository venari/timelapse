using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using timelapse.api.Helpers;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.Services;

public class FirmwareUploadResult
{
    public Firmware? Firmware { get; set; }
    public string? Error { get; set; }
}

// Shared by the Firmware page and FirmwareController: validates an uploaded ESP32 image, reads its
// board/version out of the embedded marker, stores it in blob storage and adds the Firmware row.
// Also sets/clears a device's update target.
public class FirmwareService
{
    // Matches FIRMWARE_ID_MARKER in the .ino: "ENVIROCAM_FW|<board>|<version>|".
    const string MarkerPrefix = "ENVIROCAM_FW|";
    // The app partitions in app3M_fat9M_16MB.csv are 0x300000 bytes each.
    public const long MaxImageBytes = 0x300000;
    const byte EspImageMagic = 0xE9;

    private readonly AppDbContext _appDbContext;
    private readonly ILogger<FirmwareService> _logger;
    private readonly StorageHelper _storageHelper;

    public FirmwareService(AppDbContext appDbContext, ILogger<FirmwareService> logger, IConfiguration configuration, IMemoryCache memoryCache)
    {
        _appDbContext = appDbContext;
        _logger = logger;
        _storageHelper = new StorageHelper(configuration, logger, memoryCache);
    }

    public FirmwareUploadResult Upload(byte[] image, string? notes, string uploadedBy)
    {
        var result = new FirmwareUploadResult();
        if (image.Length < 1024 || image[0] != EspImageMagic)
        {
            result.Error = "That isn't an ESP32 application image (.pio/build/<env>/firmware.bin).";
            return result;
        }
        if (image.Length > MaxImageBytes)
        {
            result.Error = $"Image is {image.Length} bytes - bigger than the {MaxImageBytes}-byte app partition.";
            return result;
        }
        var (board, version) = ReadMarker(image);
        if (board == null || version == null)
        {
            result.Error = "No firmware ID marker in the image - it was built before OTA support (or isn't an EnviroCam build).";
            return result;
        }
        if (_appDbContext.Firmware.Any(f => f.Board == board && f.Version == version))
        {
            result.Error = $"Version {version} for {board} is already uploaded. Commit (or rebuild, for a -dirty build) to get a new version.";
            return result;
        }

        string sha256 = Convert.ToHexString(SHA256.HashData(image)).ToLowerInvariant();
        string blobName = $"firmware/{board}/{version}.bin";
        using (var stream = new MemoryStream(image))
        {
            _storageHelper.Upload(blobName, stream);
        }

        var firmware = new Firmware
        {
            Board = board,
            Version = version,
            SizeBytes = image.Length,
            Sha256 = sha256,
            BlobName = blobName,
            Notes = notes ?? "",
            UploadedAt = DateTime.UtcNow,
            UploadedBy = uploadedBy,
        };
        _appDbContext.Firmware.Add(firmware);
        _appDbContext.SaveChanges();
        _logger.LogInformation("Firmware {FirmwareId} uploaded: {FirmwareBoard} {FirmwareVersion}, {FirmwareBytes} bytes", firmware.Id, board, version, image.Length);
        result.Firmware = firmware;
        return result;
    }

    public byte[] Download(Firmware firmware) => _storageHelper.DownloadBytes(firmware.BlobName);

    // Points a device at an image (or clears it with null). Returns an error message if the image's
    // board doesn't match what the device last reported running.
    public string? SetTarget(Device device, int? firmwareId)
    {
        if (firmwareId == device.TargetFirmwareId)
        {
            return null;
        }
        if (firmwareId == null)
        {
            device.TargetFirmwareId = null;
            device.TargetFirmwareVersion = "";
            device.TargetFirmwareSize = 0;
            device.TargetFirmwareSha256 = "";
            return null;
        }
        var firmware = _appDbContext.Firmware.FirstOrDefault(f => f.Id == firmwareId);
        if (firmware == null)
        {
            return "That firmware image no longer exists.";
        }
        if (!string.IsNullOrEmpty(device.FirmwareBoard) && device.FirmwareBoard != firmware.Board)
        {
            return $"That image is for {firmware.Board}, but this device reports {device.FirmwareBoard}.";
        }
        device.TargetFirmwareId = firmware.Id;
        device.TargetFirmwareVersion = firmware.Version;
        device.TargetFirmwareSize = firmware.SizeBytes;
        device.TargetFirmwareSha256 = firmware.Sha256;
        return null;
    }

    static (string? board, string? version) ReadMarker(byte[] image)
    {
        byte[] prefix = Encoding.ASCII.GetBytes(MarkerPrefix);
        int at = image.AsSpan().IndexOf(prefix);
        if (at < 0)
        {
            return (null, null);
        }
        int start = at + prefix.Length;
        int end = start;
        while (end < image.Length && end - start < 128 && image[end] != 0)
        {
            end++;
        }
        var parts = Encoding.ASCII.GetString(image, start, end - start).Split('|');
        // "<board>|<version>|" -> ["<board>", "<version>", ""]
        if (parts.Length < 3 || parts[0].Length == 0 || parts[1].Length == 0)
        {
            return (null, null);
        }
        return (parts[0], parts[1]);
    }
}
