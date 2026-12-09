using timelapse.api.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using timelapse.api.Areas.Identity.Data;
using timelapse.api.Services;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api{

    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class EventController : ControllerBase{

        public EventController(AppDbContext appDbContext, ILogger<EventController> logger, AccessService access,
                EventNotificationQueue notifications, IConfiguration configuration){
            _notifications = notifications;
            _configuration = configuration;
            _appDbContext = appDbContext;
            _logger = logger;
            _access = access;
        }

        private AppDbContext _appDbContext;
        private ILogger _logger;
        private AccessService _access;
        private readonly EventNotificationQueue _notifications;
        private readonly IConfiguration _configuration;

        // Events the user can see (see AccessService.VisibleEvents), optionally just one site's
        // or one viewpoint's.
        [HttpGet]
        // Events that ended in the last `days` days - or, given `from` and `to`, events overlapping
        // that window (the image player's timeline). Optionally for one site, viewpoint or camera.
        public ActionResult<IEnumerable<object>> GetEvents([FromQuery] int days = 7, [FromQuery] int? siteId = null, [FromQuery] int? viewpointId = null,
            [FromQuery] int? deviceId = null, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null){
            DateTime cutOff = from?.ToUniversalTime() ?? DateTime.UtcNow.AddDays(-1 * days);

            // Matches the clamp already in Events/Index.cshtml.cs.
            var floor = new DateTime(2024, 10, 01).ToUniversalTime();
            if(cutOff < floor){
                cutOff = floor;
            }

            var query = _access.VisibleEvents(_appDbContext.Events)
                .Where(e => e.EndTime >= cutOff);
            if(siteId != null){
                query = query.Where(e => e.Viewpoint != null && e.Viewpoint.SiteId == siteId);
            }
            if(viewpointId != null){
                query = query.Where(e => e.ViewpointId == viewpointId);
            }
            if(deviceId != null){
                query = query.Where(e => e.DeviceId == deviceId);
            }
            if(to != null){
                var until = to.Value.ToUniversalTime();
                query = query.Where(e => e.StartTime <= until);
            }

            var events = query
                .Include(e => e.Device)
                .Include(e => e.Viewpoint).ThenInclude(v => v!.Site)
                .Include(e => e.EventTypes)
                .Include(e => e.StartImage)
                .Include(e => e.EndImage)
                .OrderByDescending(e => e.StartTime)
                .ToList();

            var userNames = GetUserNames(events.Select(e => e.CreatedByUserId));

            var result = events.Select(e => ToSummary(e, userNames));

            return result.ToList();
        }

        [HttpGet("Types")]
        public ActionResult<IEnumerable<EventType>> GetEventTypes(){
            return _appDbContext.EventTypes.OrderBy(et => et.Name).ToList();
        }

        [HttpGet("{id}")]
        public ActionResult<object> GetEvent(int id){
            var Event = _access.VisibleEvents(_appDbContext.Events)
                .Include(e => e.Device)
                .Include(e => e.Viewpoint).ThenInclude(v => v!.Site)
                .Include(e => e.EventTypes)
                .Include(e => e.StartImage)
                .Include(e => e.EndImage)
                .FirstOrDefault(e => e.Id == id);

            if(Event == null){
                return new NotFoundResult();
            }

            // Same +/- 5 minute window as Events/Detail.cshtml.cs, used to drive the
            // frame-by-frame scrubber on the event detail page.
            // From the viewpoint, so a camera swap inside the window doesn't cut the scrubber short.
            var windowStart = Event.StartTime.ToUniversalTime().AddMinutes(-5);
            var windowEnd = Event.EndTime.ToUniversalTime().AddMinutes(5);
            var eventImages = EventImageSource(Event)
                .Where(i => i.Timestamp >= windowStart && i.Timestamp <= windowEnd)
                .OrderBy(i => i.Timestamp)
                .Select(i => new { i.Id, i.Timestamp, i.BlobUri, i.DeviceId })
                .ToList();

            var userNames = GetUserNames(new[] { Event.CreatedByUserId, Event.LastEditedByUserId });

            var result = new {
                Event.Id,
                Event.StartTime,
                Event.EndTime,
                Event.Description,
                Event.CreatedDate,
                Event.LastEditedDate,
                Device = new { Event.Device.Id, Event.Device.Name, Event.Device.Description },
                Site = SiteSummary(Event),
                Viewpoint = ViewpointSummary(Event),
                CanEdit = _access.CanEditEvent(Event.ViewpointId, Event.DeviceId),
                EventTypes = Event.EventTypes.OrderBy(et => et.Name).Select(et => new { et.Id, et.Name }),
                StartImage = Event.StartImage,
                EndImage = Event.EndImage,
                CreatedBy = userNames.GetValueOrDefault(Event.CreatedByUserId, "[unknown]"),
                LastEditedBy = userNames.GetValueOrDefault(Event.LastEditedByUserId, "[unknown]"),
                EventImages = eventImages
            };

            return result;
        }

        [HttpPost]
        public async Task<ActionResult<object>> CreateEvent([FromBody] CreateEventRequest request){
            var user = GetCurrentUser();
            if(user == null){
                return new UnauthorizedResult();
            }

            var image = _appDbContext.Images.FirstOrDefault(i => i.Id == request.ImageId);
            if(image == null || !_access.CanViewImage(image)){
                return new NotFoundResult();
            }

            // The event goes on wherever the camera was when it took the image the user started
            // from (null = it was in maintenance).
            var viewpointId = _appDbContext.ViewpointIdAt(image.DeviceId, image.Timestamp);
            if(!_access.CanEditEvent(viewpointId, image.DeviceId)){
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }

            var validationError = ValidateEventRequest(request.StartTime, request.EndTime, request.EventTypeIds);
            if(validationError != null){
                return new BadRequestObjectResult(new { error = validationError });
            }

            var newEvent = new Event();
            newEvent.LastEditedByUserId = newEvent.CreatedByUserId = user.Id;
            newEvent.DeviceId = image.DeviceId;
            newEvent.ViewpointId = viewpointId;
            newEvent.StartTime = request.StartTime;
            newEvent.EndTime = request.EndTime;
            newEvent.Description = request.Description;

            ApplyEventTypes(newEvent, request.EventTypeIds);
            ApplyStartAndEndImages(newEvent);

            _appDbContext.Events.Add(newEvent);
            await _appDbContext.SaveChangesAsync();

            // Email anyone subscribed to the team's or site's events - in the background.
            _logger.LogInformation("Event {EventId} created on device {DeviceId}, viewpoint {ViewpointId}; queueing notifications",
                newEvent.Id, newEvent.DeviceId, newEvent.ViewpointId);
            _notifications.Enqueue(new EventNotificationRequest(newEvent.Id, Request.PublicUrl(_configuration, "")));

            return GetEvent(newEvent.Id);
        }

        [HttpPut("{id}")]
        public async Task<ActionResult<object>> UpdateEvent(int id, [FromBody] UpdateEventRequest request){
            var user = GetCurrentUser();
            if(user == null){
                return new UnauthorizedResult();
            }

            var existingEvent = _access.VisibleEvents(_appDbContext.Events)
                .Include(e => e.EventTypes)
                .FirstOrDefault(e => e.Id == id);

            if(existingEvent == null){
                return new NotFoundResult();
            }
            if(!_access.CanEditEvent(existingEvent.ViewpointId, existingEvent.DeviceId)){
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }

            var validationError = ValidateEventRequest(request.StartTime, request.EndTime, request.EventTypeIds);
            if(validationError != null){
                return new BadRequestObjectResult(new { error = validationError });
            }

            existingEvent.LastEditedByUserId = user.Id;
            existingEvent.LastEditedDate = DateTime.UtcNow;
            existingEvent.StartTime = request.StartTime;
            existingEvent.EndTime = request.EndTime;
            existingEvent.Description = request.Description;

            existingEvent.EventTypes.Clear();
            ApplyEventTypes(existingEvent, request.EventTypeIds);
            ApplyStartAndEndImages(existingEvent);

            await _appDbContext.SaveChangesAsync();

            return GetEvent(existingEvent.Id);
        }

        [HttpDelete]
        public ActionResult<Event> Delete(int eventId){
            _logger.LogInformation("Deleting event {EventId}", eventId);

            Event Event = _access.VisibleEvents(_appDbContext.Events).FirstOrDefault(e => e.Id == eventId);

            if(Event==null){
                return new NotFoundResult();
            }
            if(!_access.CanEditEvent(Event.ViewpointId, Event.DeviceId)){
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }

            _appDbContext.Events.Remove(Event);
            _appDbContext.SaveChanges();
            return Event;
        }

        private string? ValidateEventRequest(DateTime startTime, DateTime endTime, List<int> eventTypeIds){
            if(startTime > endTime){
                return "End Time is not later than Start Time.";
            }
            if(eventTypeIds == null || eventTypeIds.Count == 0){
                return "At least one Event Type must be selected.";
            }
            return null;
        }

        private void ApplyEventTypes(Event Event, List<int> eventTypeIds){
            foreach(var eventTypeId in eventTypeIds){
                var eventType = _appDbContext.EventTypes.FirstOrDefault(et => et.Id == eventTypeId);
                if(eventType != null){
                    Event.EventTypes.Add(eventType);
                }
            }
        }

        // An event's imagery is its viewpoint's (across camera swaps); an event with no viewpoint
        // (camera was in maintenance) just uses its camera's.
        private void ApplyStartAndEndImages(Event Event){
            if(Event.ViewpointId is int viewpointId){
                // ViewpointImageNear doesn't track what it returns (it's also the dashboard's fast
                // path), and EF would insert an untracked image as a new row - so attach the
                // tracked one, by primary key.
                Event.StartImage = Tracked(_appDbContext.ViewpointImageNear(viewpointId, Event.StartTime, forwards: true));
                Event.EndImage = Tracked(_appDbContext.ViewpointImageNear(viewpointId, Event.EndTime, forwards: false));
            } else {
                var images = _appDbContext.Images.Where(i => i.DeviceId == Event.DeviceId);
                Event.StartImage = images.OrderBy(i => i.Timestamp).FirstOrDefault(i => i.Timestamp >= Event.StartTime);
                Event.EndImage = images.OrderByDescending(i => i.Timestamp).FirstOrDefault(i => i.Timestamp <= Event.EndTime);
            }
        }

        private Image? Tracked(Image? image) => image == null ? null : _appDbContext.Images.Find(image.Id);

        // For time-windowed queries only (bounded, so the join is cheap). Open-ended "nearest image"
        // searches go through ViewpointImageNear - see the note there.
        private IQueryable<Image> EventImageSource(Event Event) =>
            Event.ViewpointId != null
                ? _appDbContext.ViewpointImages(Event.ViewpointId.Value)
                : _appDbContext.Images.Where(i => i.DeviceId == Event.DeviceId);

        private static object? SiteSummary(Event Event) =>
            Event.Viewpoint == null ? null : new { Event.Viewpoint.Site.Id, Event.Viewpoint.Site.Name };

        private static object? ViewpointSummary(Event Event) =>
            Event.Viewpoint == null ? null : new { Event.Viewpoint.Id, Event.Viewpoint.Name };

        private object ToSummary(Event Event, Dictionary<string, string> userNames){
            return new {
                Event.Id,
                Event.StartTime,
                Event.EndTime,
                Event.Description,
                Event.CreatedDate,
                Device = new { Event.Device.Id, Event.Device.Name, Event.Device.Description },
                Site = SiteSummary(Event),
                Viewpoint = ViewpointSummary(Event),
                EventTypes = Event.EventTypes.OrderBy(et => et.Name).Select(et => new { et.Id, et.Name }),
                StartImage = Event.StartImage,
                EndImage = Event.EndImage,
                CreatedBy = userNames.GetValueOrDefault(Event.CreatedByUserId, "[unknown]")
            };
        }

        private Dictionary<string, string> GetUserNames(IEnumerable<string> userIds){
            var ids = userIds.Distinct().ToList();
            return _appDbContext.Users
                .Where(u => ids.Contains(u.Id))
                .ToDictionary(u => u.Id, u => u.UserName);
        }

        private AppUser? GetCurrentUser(){
            if(User?.Identity == null || !User.Identity.IsAuthenticated){
                return null;
            }
            return _appDbContext.Users.SingleOrDefault(u => u.UserName == User.Identity.Name);
        }
    }
}
