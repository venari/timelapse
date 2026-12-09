namespace timelapse.Services;

public class AuthMessageSenderOptions
{
    public string? SendGridAPIKey { get; set; }
    public string? SendGridFromAddress { get; set; }
    // Defaults to the email brand's product name (Email:ProductName).
    public string? SendGridFromName { get; set; }
}