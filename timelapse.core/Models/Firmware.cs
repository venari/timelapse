using System.ComponentModel.DataAnnotations;

namespace timelapse.core.models;

// An ESP32 firmware image available for over-the-air update. Uploaded from the Firmware page (or
// scripts/upload_firmware.py); the .bin itself lives in blob storage under BlobName. Version and
// Board are read out of the image (the firmware embeds an "ENVIROCAM_FW|<board>|<version>|" marker
// - see FIRMWARE_ID_MARKER in the .ino), not typed in, so a build can't be filed under the wrong
// board or version. A device only downloads the image its Device.TargetFirmwareId points at.
public class Firmware
{
    public int Id {get; set;}
    [Required]
    public string Version {get; set;} = "";
    // PlatformIO environment the image was built for, e.g. "T-SIM7670G-S3-Standard". The board
    // refuses an image whose board doesn't match its own.
    [Required]
    public string Board {get; set;} = "";
    public long SizeBytes {get; set;}
    // Lowercase hex SHA-256 of the whole .bin - the board checks the downloaded image against it
    // before switching to it.
    [Required]
    public string Sha256 {get; set;} = "";
    [Required]
    public string BlobName {get; set;} = "";
    public string Notes {get; set;} = "";
    public DateTime UploadedAt {get; set;} = DateTime.UtcNow;
    public string UploadedBy {get; set;} = "";
}
