using Microsoft.AspNetCore.Mvc;
using timelapse.core.models;

namespace timelapse.api.Helpers
{
    // The board's X-Device-Secret check, shared by the NetworkConfig and Firmware endpoints. The
    // first secret presented for a serial number is remembered (its SHA-256 in
    // Device.DeviceSecretHash) and only that board gets through from then on. Callers must save
    // changes afterwards, in case the secret was just registered.
    public static class DeviceSecretHelper
    {
        public const string Header = "X-Device-Secret";

        // Null when the secret checks out (registering it if this device has none yet).
        public static ActionResult? Check(Device device, string? deviceSecret, ILogger logger, string context)
        {
            if(string.IsNullOrEmpty(deviceSecret) || deviceSecret.Length < 32){
                return new UnauthorizedResult();
            }
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(deviceSecret)));
            if(string.IsNullOrEmpty(device.DeviceSecretHash)){
                device.DeviceSecretHash = hash;
                logger.LogInformation("Device {DeviceId} registered its device secret ({SecretContext})", device.Id, context);
                return null;
            }
            bool match = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(hash), System.Text.Encoding.ASCII.GetBytes(device.DeviceSecretHash));
            if(!match){
                logger.LogWarning("Device {DeviceId}: wrong device secret on {SecretContext}", device.Id, context);
                return new StatusCodeResult(403);
            }
            return null;
        }
    }

    // Records what firmware a board says it runs - from the X-Firmware-Version/X-Firmware-Board
    // headers the board sends on every API request. Returns true if anything changed (callers
    // save). FirmwareReportedAt is only bumped when the version changes or an hour has passed, so a
    // board checking in every minute doesn't turn every config read into a database write.
    // Called on every request from a board (config check, telemetry, image upload) - see
    // Device.LastSeenAt. The caller saves.
    //
    // Every one of those responses also carries the device's config back to the board, so this is
    // where an outstanding ad-hoc capture / setup-AP request is first marked as delivered (see
    // Device.AdhocCaptureDeliveredAt). Only callers that return the device may call this.
    public static class DeviceContactHelper
    {
        public static void Record(Device device, ILogger logger, string? firmwareVersion = null, string? firmwareBoard = null,
            string? irStatus = null)
        {
            var now = DateTime.UtcNow;
            device.LastSeenAt = now;
            if(device.AdhocCaptureRequestedAt != null && device.AdhocCaptureDeliveredAt == null){
                device.AdhocCaptureDeliveredAt = now;
                AdhocCaptureLog.Delivered(logger, device, now);
            }
            if(device.SetupApRequestedAt != null && device.SetupApDeliveredAt == null){
                device.SetupApDeliveredAt = now;
            }
            FirmwareReportHelper.Record(device, firmwareVersion, firmwareBoard);
            IrReportHelper.Record(device, irStatus);
        }
    }

    // Records what a board says about its IR board - see Device.IrBoardFitted. "none" = not fitted,
    // anything else is a status line. No header (older firmware, image uploads) changes nothing.
    public static class IrReportHelper
    {
        public const string Header = "X-IR-Status";
        const int MaxLength = 200;

        public static void Record(Device device, string? status)
        {
            if(string.IsNullOrWhiteSpace(status)){
                return;
            }
            status = status.Trim();
            device.IrBoardFitted = status != "none";
            device.IrStatus = status == "none" ? null : status.Length > MaxLength ? status[..MaxLength] : status;
        }
    }

    public static class FirmwareReportHelper
    {
        public const string VersionHeader = "X-Firmware-Version";
        public const string BoardHeader = "X-Firmware-Board";

        public static bool Record(Device device, string? version, string? board)
        {
            if(string.IsNullOrWhiteSpace(version)){
                return false;   // older firmware - says nothing
            }
            version = version.Trim();
            board = board?.Trim();
            bool changed = version != device.FirmwareVersion || board != device.FirmwareBoard;
            if(!changed && device.FirmwareReportedAt.HasValue
                && DateTime.UtcNow - device.FirmwareReportedAt.Value < TimeSpan.FromHours(1)){
                return false;
            }
            device.FirmwareVersion = version;
            device.FirmwareBoard = board;
            device.FirmwareReportedAt = DateTime.UtcNow;
            return true;
        }
    }
}
