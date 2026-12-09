using Microsoft.Extensions.Options;
using SendGrid;
using SendGrid.Helpers.Mail;

namespace timelapse.Services;

// Our own interface - the one we used to borrow came with the Identity UI package, which is gone.
public interface IEmailSender
{
    // Throws if the email couldn't be handed to SendGrid. Callers that can carry on without the
    // email use TrySendEmailAsync instead.
    // textMessage is the plain-text part, for text-only mail clients (and spam filters, which
    // distrust HTML-only mail). BrandedEmail builds both.
    Task SendEmailAsync(string toEmail, string subject, string htmlMessage, string? textMessage = null,
        IReadOnlyList<EmailAttachment>? attachments = null);
}

public static class EmailSenderExtensions
{
    // Sends, logging rather than throwing on failure. True if SendGrid accepted the email.
    public static Task<bool> TrySendEmailAsync(this IEmailSender sender, ILogger logger, string toEmail, string subject, BrandedEmail email) =>
        sender.TrySendEmailAsync(logger, toEmail, subject, email.ToHtml(), email.ToText(), email.Attachments);

    public static async Task<bool> TrySendEmailAsync(this IEmailSender sender, ILogger logger, string toEmail, string subject, string htmlMessage,
        string? textMessage = null, IReadOnlyList<EmailAttachment>? attachments = null)
    {
        try
        {
            await sender.SendEmailAsync(toEmail, subject, htmlMessage, textMessage, attachments);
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

    public async Task SendEmailAsync(string toEmail, string subject, string htmlMessage, string? textMessage = null,
        IReadOnlyList<EmailAttachment>? attachments = null)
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
        await Execute(Options.SendGridAPIKey, subject, htmlMessage, textMessage, attachments, toEmail, Options.SendGridFromAddress, Options.SendGridFromName ?? BrandedEmail.Product);
    }

    // Throws HttpRequestException/TaskCanceledException if SendGrid can't be reached, and
    // InvalidOperationException if it rejects the email.
    public async Task Execute(string apiKey, string subject, string htmlMessage, string? textMessage,
        IReadOnlyList<EmailAttachment>? attachments, string toEmail, string fromEmail, string fromName)
    {
        var client = new SendGridClient(apiKey);
        var msg = new SendGridMessage()
        {
            From = new EmailAddress(fromEmail, fromName),
            Subject = subject,
            HtmlContent = htmlMessage,
            // A real text version when there is one (BrandedEmail); never the HTML again, which
            // showed raw tags in text-only mail clients.
            PlainTextContent = textMessage
        };
        msg.AddTo(new EmailAddress(toEmail));
        foreach (var a in attachments ?? Array.Empty<EmailAttachment>())
        {
            msg.AddAttachment(new Attachment
            {
                Content = Convert.ToBase64String(a.Content),
                Type = a.ContentType,
                Filename = a.FileName,
                // Inline ones are shown in the body (cid: links), not listed as attachments.
                Disposition = a.ContentId != null ? "inline" : "attachment",
                ContentId = a.ContentId,
            });
        }

        // Disable click tracking.
        // See https://sendgrid.com/docs/User_Guide/Settings/tracking.html
        msg.SetClickTracking(false, false);
        var response = await client.SendEmailAsync(msg);
        if (!response.IsSuccessStatusCode)
        {
            // Throw rather than just log, so callers (invites, password reset) know it didn't go.
            var body = await response.Body.ReadAsStringAsync();
            throw new InvalidOperationException($"SendGrid rejected the email to {toEmail} from {fromEmail}: {(int)response.StatusCode} {body}");
        }
        _logger.LogInformation("Email {Subject} to {Email} queued", subject, toEmail);
    }
}
