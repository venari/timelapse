using Microsoft.EntityFrameworkCore;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.Helpers
{
    public static class LatestTelemetryHelper
    {
        // Each device's newest telemetry row within the last `days`, picked in the database (one
        // row per device comes back). Pulling the whole window and grouping in memory got slow
        // once cameras started checking in every minute - and the device list is polled.
        public static async Task<Dictionary<int, Telemetry>> ForDevicesAsync(AppDbContext db, List<int> deviceIds,
                int days = 7, CancellationToken cancellationToken = default)
        {
            var cutoff = DateTime.UtcNow.AddDays(-days);
            var latest = await db.Telemetry
                .Where(t => deviceIds.Contains(t.DeviceId) && t.Timestamp >= cutoff)
                .GroupBy(t => t.DeviceId)
                .Select(g => g.OrderByDescending(t => t.Timestamp).First())
                .ToListAsync(cancellationToken);
            return latest.ToDictionary(t => t.DeviceId);
        }

        public static Dictionary<int, Telemetry> ForDevices(AppDbContext db, List<int> deviceIds, int days = 7) =>
            ForDevicesAsync(db, deviceIds, days).GetAwaiter().GetResult();
    }
}
