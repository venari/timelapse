using System.Text.Json.Serialization;

namespace timelapse.core.models;

// A user asking to be emailed when a new event is recorded in one of their teams: either every
// event in the team (SiteId null), or only events at one site (a row per site). Events with no
// viewpoint - a camera in maintenance - only reach whole-team subscriptions. Membership is checked
// again when sending, so leaving a team stops the emails without these rows being tidied up.
public class EventSubscription
{
    public int Id {get; set;}
    public string UserId {get; set;} = "";
    public int TeamId {get; set;}
    [JsonIgnore]
    public Team Team {get; set;} = null!;
    public int? SiteId {get; set;}
    [JsonIgnore]
    public Site? Site {get; set;}
    public DateTime CreatedAt {get; set;} = DateTime.UtcNow;
}
