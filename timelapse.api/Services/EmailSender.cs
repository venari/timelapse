using Microsoft.Extensions.Options;
using SendGrid;
using SendGrid.Helpers.Mail;

namespace timelapse.Services;

// Our own interface - the one we used to borrow came with the Identity UI package, which is gone.
public interface IEmailSender
{
    // Throws if the email couldn't be handed to SendGrid. Callers that can carry on without the
    // email use TrySendEmailAsync instead.
    Task SendEmailAsync(string toEmail, string subject, string htmlMessage);
}

public static class EmailSenderExtensions
{
    // Sends, logging rather than throwing on failure. True if SendGrid accepted the email.
    public static async Task<bool> TrySendEmailAsync(this IEmailSender sender, ILogger logger, string toEmail, string subject, string htmlMessage)
    {
        try
        {
            await sender.SendEmailAsync(toEmail, subject, htmlMessage);
            return true;
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to send email {Subject} to {Email}", subject, toEmail);
            return false;
        }
    }
}

public class EmailSender : IEmailSender
{
    private readonly ILogger _logger;

    public EmailSender(IOptions<AuthMessageSenderOptions> optionsAccessor,
                       ILogger<EmailSender> logger)
    {
        Options = optionsAccessor.Value;
        _logger = logger;
    }

    public AuthMessageSenderOptions Options { get; } //Set with Secret Manager.

    public async Task SendEmailAsync(string toEmail, string subject, string htmlMessage)
    {
        _logger.LogInformation("Sending email {Subject} to {Email}", subject, toEmail);
        if (string.IsNullOrEmpty(Options.SendGridAPIKey))
        {
            throw new InvalidOperationException("SendGridAPIKey isn't configured");
        }
        if (string.IsNullOrEmpty(Options.SendGridFromAddress))
        {
            throw new InvalidOperationException("SendGridFromAddress isn't configured");
        }
        await Execute(Options.SendGridAPIKey, subject, htmlMessage, toEmail, Options.SendGridFromAddress, Options.SendGridFromName);
    }

    // Throws HttpRequestException/TaskCanceledException if SendGrid can't be reached, and
    // InvalidOperationException if it rejects the email.
    public async Task Execute(string apiKey, string subject, string htmlMessage, string toEmail, string fromEmail, string fromName)
    {
        var client = new SendGridClient(apiKey);
        var msg = new SendGridMessage()
        {
            From = new EmailAddress(fromEmail, fromName),
            Subject = subject,
            // HTML only - the messages are HTML, and sending the same markup as the plain-text
            // part showed raw tags in text-only mail clients.
            HtmlContent = htmlMessage
        };
        msg.AddTo(new EmailAddress(toEmail));

        // Disable click tracking.
        // See https://sendgrid.com/docs/User_Guide/Settings/tracking.html
        msg.SetClickTracking(false, false);
        var response = await client.SendEmailAsync(msg);
        if (!response.IsSuccessStatusCode)
        {
            // Throw rather than just log, so callers (invites, password reset) know it didn't go.
            var body = await response.Body.ReadAsStringAsync();
            throw new InvalidOperationException($"SendGrid rejected the email to {toEmail}: {(int)response.StatusCode} {body}");
        }
        _logger.LogInformation("Email {Subject} to {Email} queued", subject, toEmail);
    }
}
