using timelapse.core.models;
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

        // A viewpoint's imagery: every image taken by a camera while it was assigned there,
        // whichever camera that was. Compose further (time window, ordering) before running it;
        // backed by ix_images_device_id_timestamp.
        public static IQueryable<Image> ViewpointImages(this AppDbContext db, int viewpointId)
        {
            return from i in db.Images
                   join a in db.CameraAssignments on i.DeviceId equals a.DeviceId
                   where a.ViewpointId == viewpointId
                       && i.Timestamp >= a.StartTime
                       && (a.EndTime == null || i.Timestamp < a.EndTime)
                   select i;
        }
    }
}
