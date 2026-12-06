using timelapse.infrastructure;

namespace timelapse.api.Helpers
{
    public static class CameraAssignmentHelpers
    {
        // The viewpoint a camera was assigned to at a moment, or null if it was in maintenance
        // then. Assignment ranges are half-open [StartTime, EndTime).
        public static int? ViewpointIdAt(this AppDbContext db, int deviceId, DateTime timestamp)
        {
            return db.CameraAssignments
                .Where(a => a.DeviceId == deviceId
                    && a.StartTime <= timestamp
                    && (a.EndTime == null || a.EndTime > timestamp))
                .Select(a => (int?)a.ViewpointId)
                .FirstOrDefault();
        }
    }
}
