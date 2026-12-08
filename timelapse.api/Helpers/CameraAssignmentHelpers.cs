using Microsoft.EntityFrameworkCore;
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

        // The viewpoint's nearest image at or after `from` (forwards) or at or before it (backwards);
        // with no `from`, its earliest or latest image. Null if there's none.
        //
        // Use this rather than ViewpointImages(...).OrderBy(...).FirstOrDefault() for open-ended
        // searches. Postgres runs that join by walking the global timestamp index until an image
        // matches, which reads all ~4.5M images when none does (a viewpoint with no camera yet,
        // or none beyond `from`) - 40-60 s, and the dashboard asks for every viewpoint. Here each
        // of the viewpoint's few assignments is one probe of ix_images_device_id_timestamp.
        public static Image? ViewpointImageNear(this AppDbContext db, int viewpointId, DateTime? from, bool forwards)
        {
            var assignments = db.CameraAssignments.AsNoTracking()
                .Where(a => a.ViewpointId == viewpointId)
                .ToList();
            var inOrder = forwards ? assignments.OrderBy(a => a.StartTime) : assignments.OrderByDescending(a => a.StartTime);

            // Assignments at a viewpoint don't overlap, so the first one with a match has the answer.
            foreach (var a in inOrder)
            {
                var images = db.Images.AsNoTracking().Where(i => i.DeviceId == a.DeviceId && i.Timestamp >= a.StartTime);
                if (a.EndTime is DateTime end) images = images.Where(i => i.Timestamp < end);
                if (from is DateTime t) images = forwards ? images.Where(i => i.Timestamp >= t) : images.Where(i => i.Timestamp <= t);

                var image = forwards
                    ? images.OrderBy(i => i.Timestamp).FirstOrDefault()
                    : images.OrderByDescending(i => i.Timestamp).FirstOrDefault();
                if (image != null) return image;
            }
            return null;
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
