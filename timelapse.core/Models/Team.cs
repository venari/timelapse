using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace timelapse.core.models;

// The tenant. Sites, projects and cameras belong to a team; users see what their teams can see.
// A user can be in several teams. Venari staff (Identity role "Admin") see everything regardless.
public class Team
{
    public int Id {get; set;}
    [Required]
    public string Name {get; set;} = "";
    public DateTime CreatedAt {get; set;} = DateTime.UtcNow;
    public bool Archived {get; set;} = false;

    [JsonIgnore]
    public List<TeamMember> Members {get;} = new();
    [JsonIgnore]
    public List<Project> Projects {get;} = new();
    [JsonIgnore]
    public List<Site> Sites {get;} = new();
    // Cameras this team owns (Device.OwnerTeamId). A camera can be assigned to another team's
    // site (e.g. Venari leasing one out) - see CameraAssignment.
    [JsonIgnore]
    public List<Device> Devices {get;} = new();
}

// Ordered: each role can do everything the ones before it can.
public enum TeamRole
{
    Viewer = 0,  // see the team's sites, imagery and events
    Member = 1,  // + create/edit events
    Admin = 2,   // + manage sites, viewpoints, projects, camera assignments, members below Admin
    Owner = 3,   // + manage admins/owners, rename/archive the team
}

public class TeamMember
{
    public int TeamId {get; set;}
    [JsonIgnore]
    public Team Team {get; set;} = null!;
    // AspNetUsers.Id - FK configured in AppDbContext (AppUser lives in the API project).
    [Required]
    public string UserId {get; set;} = "";
    public TeamRole Role {get; set;} = TeamRole.Viewer;
    public DateTime CreatedAt {get; set;} = DateTime.UtcNow;
}
