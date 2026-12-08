using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using timelapse.api.Areas.Identity.Data;
using timelapse.api.Helpers;
using timelapse.Services;

namespace timelapse.api{

    public record EmailRequest([Required, EmailAddress] string Email);
    public record ResetPasswordRequest([Required, EmailAddress] string Email, [Required] string Code, [Required] string Password);
    public record ConfirmEmailRequest([Required] string UserId, [Required] string Code);
    public record ConfirmEmailChangeRequest([Required] string UserId, [Required, EmailAddress] string Email, [Required] string Code);
    public record ChangePasswordRequest([Required] string CurrentPassword, [Required] string NewPassword);

    // Password reset, email confirmation and account settings for the React app (these used to be
    // the Identity Razor pages). Emailed links point at React routes, which post the token back here.
    //
    // Anonymous endpoints give the same answer whether or not an account exists - including when
    // the email fails to send, which is only logged - so they can't be used to find out who has an
    // account.
    [Route("api/[controller]")]
    [ApiController]
    public class AccountController : ControllerBase{

        public AccountController(UserManager<AppUser> userManager, SignInManager<AppUser> signInManager,
            IEmailSender emailSender, IConfiguration configuration, IHostEnvironment environment, ILogger<AccountController> logger){
            _userManager = userManager;
            _signInManager = signInManager;
            _emailSender = emailSender;
            _configuration = configuration;
            _environment = environment;
            _logger = logger;
        }

        private readonly UserManager<AppUser> _userManager;
        private readonly SignInManager<AppUser> _signInManager;
        private readonly IEmailSender _emailSender;
        private readonly IConfiguration _configuration;
        private readonly IHostEnvironment _environment;
        private readonly ILogger _logger;

        [AllowAnonymous]
        [HttpPost("ForgotPassword")]
        public async Task<ActionResult> ForgotPassword(EmailRequest request){
            var user = await _userManager.FindByEmailAsync(request.Email);
            if(user != null && await _userManager.IsEmailConfirmedAsync(user)){
                var code = Encode(await _userManager.GeneratePasswordResetTokenAsync(user));
                var link = Link("/reset-password", ("email", user.Email!), ("code", code));
                await Send(user.Email!, link, "Reset your EnviroEyes password",
                    $"<p>Someone (hopefully you) asked to reset the password for your EnviroEyes account.</p>" +
                    $"<p><a href='{HtmlEncoder.Default.Encode(link)}'>Choose a new password</a></p>" +
                    $"<p>If you didn't ask for this, you can ignore this email - your password hasn't changed.</p>");
            }
            return Ok();
        }

        [AllowAnonymous]
        [HttpPost("ResetPassword")]
        public async Task<ActionResult> ResetPassword(ResetPasswordRequest request){
            var user = await _userManager.FindByEmailAsync(request.Email);
            // Don't reveal that the account doesn't exist.
            if(user == null) return Ok();

            if(!TryDecode(request.Code, out var code)) return InvalidLink();
            var result = await _userManager.ResetPasswordAsync(user, code, request.Password);
            if(result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken))) return InvalidLink();
            if(!result.Succeeded) return IdentityError(result);
            return Ok();
        }

        [AllowAnonymous]
        [HttpPost("ConfirmEmail")]
        public async Task<ActionResult> ConfirmEmail(ConfirmEmailRequest request){
            var user = await _userManager.FindByIdAsync(request.UserId);
            if(user == null || !TryDecode(request.Code, out var code)) return InvalidLink();
            var result = await _userManager.ConfirmEmailAsync(user, code);
            if(!result.Succeeded) return InvalidLink();
            return Ok(new { email = user.Email });
        }

        [AllowAnonymous]
        [HttpPost("ResendConfirmation")]
        public async Task<ActionResult> ResendConfirmation(EmailRequest request){
            var user = await _userManager.FindByEmailAsync(request.Email);
            if(user != null && !await _userManager.IsEmailConfirmedAsync(user)){
                var code = Encode(await _userManager.GenerateEmailConfirmationTokenAsync(user));
                var link = Link("/confirm-email", ("userId", user.Id), ("code", code));
                await Send(user.Email!, link, "Confirm your email", ConfirmEmailBody(link));
            }
            return Ok();
        }

        [AllowAnonymous]
        [HttpPost("ConfirmEmailChange")]
        public async Task<ActionResult> ConfirmEmailChange(ConfirmEmailChangeRequest request){
            var user = await _userManager.FindByIdAsync(request.UserId);
            if(user == null || !TryDecode(request.Code, out var code)) return InvalidLink();

            var result = await _userManager.ChangeEmailAsync(user, request.Email, code);
            if(!result.Succeeded) return InvalidLink();

            // Email and user name are one and the same here, so the user name follows the email.
            var renamed = await _userManager.SetUserNameAsync(user, request.Email);
            if(!renamed.Succeeded) return IdentityError(renamed);

            // Only refresh the cookie if it's this user's - the link might be opened in another
            // browser, or one signed in as someone else.
            if(_userManager.GetUserId(User) == user.Id) await _signInManager.RefreshSignInAsync(user);
            return Ok(new { email = request.Email });
        }

        [Authorize]
        [HttpPost("ChangePassword")]
        public async Task<ActionResult> ChangePassword(ChangePasswordRequest request){
            var user = await _userManager.GetUserAsync(User);
            if(user == null) return Unauthorized();

            var result = await _userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
            if(!result.Succeeded) return IdentityError(result);

            await _signInManager.RefreshSignInAsync(user);
            _logger.LogInformation("User changed their password");
            return Ok();
        }

        // Emails a link to the new address; the change happens when it's opened.
        [Authorize]
        [HttpPost("ChangeEmail")]
        public async Task<ActionResult> ChangeEmail(EmailRequest request){
            var user = await _userManager.GetUserAsync(User);
            if(user == null) return Unauthorized();

            var newEmail = request.Email.Trim();
            if(string.Equals(newEmail, user.Email, StringComparison.OrdinalIgnoreCase)){
                return BadRequest(new { error = "That's already your email address." });
            }
            // Checked now rather than when the link is opened, where the user name change would fail.
            if(await _userManager.FindByEmailAsync(newEmail) != null || await _userManager.FindByNameAsync(newEmail) != null){
                return BadRequest(new { error = "Another account already uses that email address." });
            }

            var code = Encode(await _userManager.GenerateChangeEmailTokenAsync(user, newEmail));
            var link = Link("/confirm-email-change", ("userId", user.Id), ("email", newEmail), ("code", code));
            var sent = await Send(newEmail, link, "Confirm your new email address",
                $"<p>To finish changing your EnviroEyes sign-in to this address, " +
                $"<a href='{HtmlEncoder.Default.Encode(link)}'>confirm it here</a>.</p>" +
                $"<p>If you didn't ask for this, you can ignore this email.</p>");
            if(!sent){
                return StatusCode(StatusCodes.Status502BadGateway,
                    new { error = "We couldn't send the confirmation email. Please try again later." });
            }
            return Ok();
        }

        // Sends (failures are logged, not thrown). Local dev usually has no SendGrid key, so there
        // the link is logged instead, as with team invites.
        private async Task<bool> Send(string to, string link, string subject, string html){
            var sent = await _emailSender.TrySendEmailAsync(_logger, to, subject, html);
            if(!sent && _environment.IsDevelopment()){
                _logger.LogWarning("DEV ONLY - {Subject} link for {Email}: {Link}", subject, to, link);
            }
            return sent;
        }

        private static string ConfirmEmailBody(string link) =>
            "Welcome to EnviroEyes™ by Zealandia!<br><br>"
            + "To activate your account and start exploring EnviroEyes™, please confirm your account by clicking here:<br><br>"
            + $"<a href='{HtmlEncoder.Default.Encode(link)}'>Confirm My Account</a>.<br><br>"
            + "Once your account is confirmed, you'll gain access to your organisation's EnviroEyes™ deployments. If you have any questions, our team is here to assist.<br><br>"
            + "Thank you for joining us in advancing environmental monitoring with EnviroEyes™!<br><br>"
            + "Best regards,<br>"
            + "The EnviroEyes™ Team<br>"
            + "Zealandia Consulting Ltd";

        private string Link(string path, params (string Key, string Value)[] query) =>
            Request.PublicUrl(_configuration, path + "?" + string.Join("&", query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}")));

        // Tokens travel base64url-encoded, as the Identity pages did - so links in emails sent
        // before the move to React still work.
        private static string Encode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

        private static bool TryDecode(string code, out string token){
            try {
                token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
                return true;
            } catch(FormatException) {
                token = "";
                return false;
            }
        }

        private BadRequestObjectResult InvalidLink() =>
            BadRequest(new { error = "This link is invalid or has expired." });

        private BadRequestObjectResult IdentityError(IdentityResult result) =>
            BadRequest(new { error = string.Join(" ", result.Errors.Select(e => e.Description)) });
    }
}
