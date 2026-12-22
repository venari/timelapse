using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace timelapse.core.models;

// Optional grouping of sites within a team, e.g. "Penlink Flyover".
public class Project
{
    public int Id {get; set;}
    public int TeamId {get; set;}
    [JsonIgnore]
    public Team Team {get; set;} = null!;
    [Required]
    public string Name {get; set;} = "";
    public string Description {get; set;} = "";
    public bool Archived {get; set;} = false;
    // Where photos from the project's sites are stored, unless a site says otherwise. Null:
    // the team's choice (see StorageLocation).
    public int? StorageLocationId {get; set;}

    [JsonIgnore]
    public List<Site> Sites {get;} = new();
}

// A place being monitored, e.g. "Sanderson Pond 1" - what users browse to. Imagery comes from
// whichever cameras were assigned to its viewpoints at the time (see CameraAssignment), so a
// camera swap doesn't change what the site shows.
public class Site
{
    public int Id {get; set;}
    public int TeamId {get; set;}
    [JsonIgnore]
    public Team Team {get; set;} = null!;
    public int? ProjectId {get; set;}
    [JsonIgnore]
    public Project? Project {get; set;}
    [Required]
    public string Name {get; set;} = "";
    public string Description {get; set;} = "";
    // Map pin for the site as a whole; viewpoints carry their own precise position.
    public double? Latitude {get; set;}
    public double? Longitude {get; set;}
    public bool Archived {get; set;} = false;
    // Where photos taken at this site are stored. Null: the project's, else the team's choice
    // (see StorageLocation).
    public int? StorageLocationId {get; set;}
    public DateTime CreatedAt {get; set;} = DateTime.UtcNow;

    [JsonIgnore]
    public List<Viewpoint> Viewpoints {get;} = new();
}

// One camera position within a site, e.g. "North end". A site with one camera has one viewpoint
// (the UI hides it). Cameras are assigned to a viewpoint, not the site, so a replacement camera
// continues the right stream on a multi-camera site.
public class Viewpoint
{
    public int Id {get; set;}
    public int SiteId {get; set;}
    [JsonIgnore]
    public Site Site {get; set;} = null!;
    [Required]
    public string Name {get; set;} = "";
    public string Description {get; set;} = "";
    public int SortOrder {get; set;} = 0;
    // Installed position, entered by a person (the camera's own GPS fixes stay on the device -
    // RecordedLocation). Moved here from DeviceLocation, which described the position of a
    // camera rather than of the spot it was looking at.
    public double? Latitude {get; set;}
    public double? Longitude {get; set;}
    public int? Heading {get; set;}
    public int? Pitch {get; set;}
    public int? HeightMM {get; set;}
    public bool Archived {get; set;} = false;
    // Privacy mask drawn by the site's team, painted out of every photo taken by a camera while
    // it's assigned here - same format and rules as Device.PrivacyMask. Belongs to the spot, so it
    // carries over to a replacement camera (which may need it nudging if its framing differs).
    [JsonIgnore]
    public string? PrivacyMask {get; set;}

    [JsonIgnore]
    public List<CameraAssignment> CameraAssignments {get;} = new();
    [JsonIgnore]
    public List<Event> Events {get;} = new();
}

// "Camera X was at viewpoint Y from StartTime until EndTime". A viewpoint's imagery is its
// cameras' images captured within their assignments - images stay keyed to the device that
// took them, so correcting an assignment's dates moves the images with it.
//
// A camera with no open assignment is in maintenance: its images show only on its own camera
// page (owner team and Venari staff), never on a site.
//
// The database enforces (exclusion constraints, see the AddTeamsAndSites migration) that a
// camera has at most one assignment at any moment and a viewpoint at most one camera. Ranges are
// half-open [StartTime, EndTime), so a swap ends one assignment at the instant the next starts.
public class CameraAssignment
{
    public int Id {get; set;}
    public int ViewpointId {get; set;}
    [JsonIgnore]
    public Viewpoint Viewpoint {get; set;} = null!;
    public int DeviceId {get; set;}
    [JsonIgnore]
    public Device Device {get; set;} = null!;
    public DateTime StartTime {get; set;}
    // Null = still there.
    public DateTime? EndTime {get; set;}
    // Why it ended, e.g. "Battery replacement" - shown on the timeline at the join.
    public string EndReason {get; set;} = "";
    public DateTime CreatedAt {get; set;} = DateTime.UtcNow;
    // AspNetUsers.Id of whoever made it; null for the ones the migration created.
    public string? CreatedByUserId {get; set;}
}
