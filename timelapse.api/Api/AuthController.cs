using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using timelapse.api.Areas.Identity.Data;

namespace timelapse.api{

    public class LoginRequest{
        public string Email {get; set;}
        public string Password {get; set;}
        public bool RememberMe {get; set;}
    }

    [Route("api/[controller]")]
    [ApiController]
    public class AuthController : ControllerBase{

        public AuthController(SignInManager<AppUser> signInManager, ILogger<AuthController> logger, timelapse.api.Services.AccessService access, timelapse.infrastructure.AppDbContext db){
            _signInManager = signInManager;
            _logger = logger;
            _access = access;
            _db = db;
        }

        private timelapse.api.Services.AccessService _access;
        private timelapse.infrastructure.AppDbContext _db;

        private SignInManager<AppUser> _signInManager;
        private ILogger _logger;

        // Signs in with the Identity cookie; errors come back as { error }.
        [AllowAnonymous]
        [HttpPost("Login")]
        public async Task<ActionResult<object>> Login([FromBody] LoginRequest request){
            var result = await _signInManager.PasswordSignInAsync(request.Email, request.Password, request.RememberMe, lockoutOnFailure: false);

            if(result.Succeeded){
                _logger.LogInformation("User logged in.");
                return new { email = request.Email };
            }

            if(result.RequiresTwoFactor){
                // Nobody used two-factor sign-in, and the pages for it went with the Razor UI.
                return new UnauthorizedObjectResult(new { error = "This account has two-factor sign-in turned on, which is no longer supported. Please ask Venari to turn it off." });
            }

            // NotAllowed = email not confirmed. SignInManager says so before checking the password,
            // so check it here - otherwise anyone could find out which addresses have accounts.
            if(result.IsNotAllowed){
                var user = await _signInManager.UserManager.FindByEmailAsync(request.Email);
                if(user != null && await _signInManager.UserManager.CheckPasswordAsync(user, request.Password)){
                    return new UnauthorizedObjectResult(new { error = "Please confirm your email address before signing in.", needsConfirmation = true });
                }
            }

            if(result.IsLockedOut){
                _logger.LogWarning("User account locked out.");
                return new UnauthorizedObjectResult(new { error = "Account locked out." });
            }

            return new UnauthorizedObjectResult(new { error = "Invalid login attempt." });
        }

        [AllowAnonymous]
        [HttpPost("Logout")]
        public async Task<ActionResult> Logout(){
            await _signInManager.SignOutAsync();
            return new OkResult();
        }

        [AllowAnonymous]
        [HttpGet("Me")]
        public ActionResult<object> Me(){
            if(User?.Identity == null || !User.Identity.IsAuthenticated){
                return new UnauthorizedResult();
            }

            // isStaff = Venari staff (Identity "Admin" role). teams = the user's teams and their
            // role in each, so the UI can decide what to offer (it's re-checked server-side).
            var teamIds = _access.TeamRoles.Keys.ToList();
            var teamNames = _db.Teams.Where(t => teamIds.Contains(t.Id)).ToDictionary(t => t.Id, t => t.Name);
            return new {
                email = User.Identity.Name,
                isStaff = _access.IsStaff,
                teams = _access.TeamRoles
                    .Select(kv => new { id = kv.Key, name = teamNames.GetValueOrDefault(kv.Key, ""), role = kv.Value.ToString() })
                    .OrderBy(t => t.name)
            };
        }
    }
}
