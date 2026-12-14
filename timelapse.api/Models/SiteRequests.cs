using System.ComponentModel.DataAnnotations;
using timelapse.core.models;

namespace timelapse.api{

    public class InviteRequest
    {
        [Required, EmailAddress, MaxLength(256)]
        public string Email {get; set;} = "";
        public TeamRole Role {get; set;} = TeamRole.Viewer;
    }

    public class MemberRoleRequest
    {
        public TeamRole Role {get; set;}
    }

    public class AcceptInviteRequest
    {
        // Only for a new account; ignored when the email already has one.
        public string? Password {get; set;}
    }

    public class TeamRequest
    {
        [Required]
        public string Name {get; set;} = "";
        public bool Archived {get; set;}
    }

    public class ProjectRequest
    {
        // Ignored on update - a project can't move between teams.
        public int TeamId {get; set;}
        [Required]
        public string Name {get; set;} = "";
        public string Description {get; set;} = "";
        public bool Archived {get; set;}
    }

    public class SiteRequest
    {
        // Ignored on update - a site can't move between teams.
        public int TeamId {get; set;}
        public int? ProjectId {get; set;}
        [Required]
        public string Name {get; set;} = "";
        public string Description {get; set;} = "";
        public double? Latitude {get; set;}
        public double? Longitude {get; set;}
        public bool Archived {get; set;}
    }

    public class ViewpointRequest
    {
        [Required]
        public string Name {get; set;} = "";
        public string Description {get; set;} = "";
        public int SortOrder {get; set;}
        public double? Latitude {get; set;}
        public double? Longitude {get; set;}
        public int? Heading {get; set;}
        public int? Pitch {get; set;}
        public int? HeightMM {get; set;}
        public bool Archived {get; set;}
    }

    // "Put camera DeviceId at viewpoint ViewpointId from At (default now)". Covers both moving a
    // camera and swapping one out: whatever the camera was doing at At, and whatever camera the
    // viewpoint had at At, both end there (the displaced camera goes to maintenance).
    public class AssignRequest
    {
        public int DeviceId {get; set;}
        public int ViewpointId {get; set;}
        public DateTime? At {get; set;}
        // Recorded on the assignments this ends, e.g. "Battery replacement".
        public string EndReason {get; set;} = "";
    }

    // Take a camera off its viewpoint at At (default now) - it goes to maintenance.
    public class EndAssignmentRequest
    {
        public DateTime? At {get; set;}
        public string EndReason {get; set;} = "";
    }

    // Correct an assignment after the fact - its dates, or which viewpoint it was really at
    // (e.g. merging the one-site-per-camera history the migration created into the right site).
    public class UpdateAssignmentRequest
    {
        public int ViewpointId {get; set;}
        public DateTime StartTime {get; set;}
        public DateTime? EndTime {get; set;}
        public string EndReason {get; set;} = "";
    }

    public class DeviceOwnerRequest
    {
        // Null = no team (Venari staff only).
        public int? TeamId {get; set;}
    }
}

namespace timelapse.api{

    // PUT api/Devices/{id}/PrivacyMask and api/Viewpoints/{id}/PrivacyMask: the whole mask,
    // replacing the old one; empty = no mask. See Helpers/PrivacyMask.
    public class PrivacyMaskRequest
    {
        public List<double[][]>? Polygons {get; set;}
        // "black" (default) or "pixelate".
        public string? Style {get; set;}
    }
}
