using Microsoft.EntityFrameworkCore;
using Npgsql;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.Helpers
{
    public static class CameraAssignmentHelpers
    {
        // Put a camera at a viewpoint from `at`, in one go:
        // - whatever assignment the camera had at `at` ends there (it's moving),
        // - whatever camera the viewpoint had at `at` ends there (it's being swapped out - it goes
        //   to maintenance),
        // - the new assignment runs until the camera's or the viewpoint's next assignment after
        //   `at`, if either has one (so a back-dated insert fits into existing history), else
        //   open-ended.
        // The caller must be inside a transaction (the histories are locked FOR UPDATE until it
        // ends), and saves with SaveAssignmentChanges() then commits. `viewpoint.Site` must be
        // loaded. Returns the new (unsaved) assignment, or a conflict message.
        // Shared by AssignmentsController.Assign and DeviceClaimsController.Redeem.
        public static (CameraAssignment? assignment, string? conflict) AddAssignment(this AppDbContext db,
            Device device, Viewpoint viewpoint, DateTime at, string reason, string? userId)
        {
            // Lock both histories so two simultaneous swaps can't interleave.
            var related = db.CameraAssignments
                .FromSqlInterpolated($"SELECT * FROM camera_assignments WHERE device_id = {device.Id} OR viewpoint_id = {viewpoint.Id} FOR UPDATE")
                .ToList();

            foreach (var a in related.Where(a => a.StartTime < at && (a.EndTime == null || a.EndTime > at)))
            {
                if (a.DeviceId == device.Id && a.ViewpointId == viewpoint.Id)
                {
                    return (null, "That camera is already at that viewpoint then.");
                }
                a.EndTime = at;
                a.EndReason = reason != "" ? reason
                    : a.DeviceId == device.Id ? $"Moved to {viewpoint.Site.Name}"
                    : $"Replaced by {device.Name}";
            }

            var nextStart = related
                .Where(a => a.StartTime >= at)
                .Select(a => (DateTime?)a.StartTime)
                .Min();

            if (nextStart == at)
            {
                return (null, "That camera or viewpoint already has an assignment starting at that moment.");
            }

            var assignment = new CameraAssignment
            {
                DeviceId = device.Id,
                ViewpointId = viewpoint.Id,
                StartTime = at,
                EndTime = nextStart,
                CreatedByUserId = userId
            };
            db.CameraAssignments.Add(assignment);
            return (assignment, null);
        }

        // SaveChanges, with the database's assignment constraint violations (overlaps, an end
        // before the start) turned into a message instead of an exception. Null = saved.
        public static string? SaveAssignmentChanges(this AppDbContext db)
        {
            try
            {
                db.SaveChanges();
                return null;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg)
            {
                var error = pg.ConstraintName switch
                {
                    "ex_camera_assignments_device_no_overlap" => "That camera is already assigned somewhere else for part of that time.",
                    "ex_camera_assignments_viewpoint_no_overlap" => "That viewpoint already has a camera for part of that time.",
                    "ck_camera_assignments_end_after_start" => "The end has to be after the start.",
                    _ => null
                };
                if (error == null) throw;
                return error;
            }
        }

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
