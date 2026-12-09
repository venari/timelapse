using System.Text;
using System.Text.Encodings.Web;

namespace timelapse.Services;

// The one look for every email the app sends: a branded header, a heading, paragraphs, an
// optional call-to-action button, small print and a footer - rendered as HTML (table layout and
// inline styles, which is what email clients reliably support) plus a matching plain-text part.
// Text passed in is plain text and gets encoded; use the *Html overloads for the odd bit of markup
// (e.g. a bold team name), which also take the plain-text version.
//
//   var email = new BrandedEmail("Reset your password")
//       .Paragraph($"Someone asked to reset the password for your {BrandedEmail.Product} account.")
//       .Button("Choose a new password", link)
//       .SmallPrint("If you didn't ask for this, you can ignore this email.");
//   await emailSender.TrySendEmailAsync(logger, to, $"Reset your {BrandedEmail.Product} password", email);
public class BrandedEmail
{
    // Brand settings - the Email section of configuration (see EmailBrandOptions).
    public static EmailBrandOptions Brand { get; set; } = new();
    // The product's name, for subjects and sentences.
    public static string Product => Brand.ProductName;

    private readonly string _heading;
    private readonly List<(string Html, string Text, Kind Kind, string? Label)> _blocks = new();

    private enum Kind { Paragraph, Button, SmallPrint, Raw }

    private const string Font = "font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Helvetica,Arial,sans-serif;";
    // Width of the content column: the 600px card less its 32px side padding.
    private const int ContentWidth = 536;

    // Files that go with the email - the pictures added by Images(), referenced from the HTML by
    // content id (cid:), so they show without the reader signing in to anything.
    public List<EmailAttachment> Attachments { get; } = new();

    public BrandedEmail(string heading) => _heading = heading;

    public BrandedEmail Paragraph(string text) => Add(Encode(text), text, Kind.Paragraph);

    public BrandedEmail ParagraphHtml(string html, string text) => Add(html, text, Kind.Paragraph);

    // Shown as a button, with the link itself underneath for clients that block or mangle buttons.
    public BrandedEmail Button(string label, string url) => Add(Encode(url), $"{label}: {url}", Kind.Button, label);

    public BrandedEmail SmallPrint(string text) => Add(Encode(text), text, Kind.SmallPrint);

    public BrandedEmail SmallPrintHtml(string html, string text) => Add(html, text, Kind.SmallPrint);

    // A label/value table, e.g. an event's site, camera and times. Rows with no value are left out.
    public BrandedEmail Details(IEnumerable<(string Label, string? Value)> rows)
    {
        var present = rows.Where(r => !string.IsNullOrWhiteSpace(r.Value)).ToList();
        if(present.Count == 0){
            return this;
        }
        var html = new StringBuilder("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:0 0 20px 0;border-collapse:collapse;\">");
        foreach(var (label, value) in present){
            html.Append("<tr>")
                .Append($"<td valign=\"top\" style=\"{Font}padding:6px 12px 6px 0;border-bottom:1px solid #eef0ef;font-size:14px;color:#777777;white-space:nowrap;width:1%;\">{Encode(label)}</td>")
                .Append($"<td valign=\"top\" style=\"{Font}padding:6px 0;border-bottom:1px solid #eef0ef;font-size:14px;line-height:1.5;color:#1a1a1a;\">{Encode(value!)}</td>")
                .Append("</tr>");
        }
        html.Append("</table>");
        var text = string.Join("\n", present.Select(r => $"{r.Label}: {r.Value}"));
        return Add(html.ToString(), text, Kind.Raw);
    }

    // Up to a few pictures side by side, each with a caption, embedded in the email (see
    // Attachments). Pass small JPEGs - they travel inside the email.
    public BrandedEmail Images(IEnumerable<EmailImage> images)
    {
        var list = images.ToList();
        if(list.Count == 0){
            return this;
        }
        const int gap = 8;
        var width = (ContentWidth - gap * (list.Count - 1)) / list.Count;
        var html = new StringBuilder("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:0 0 20px 0;\"><tr>");
        for(int i = 0; i < list.Count; i++){
            var image = list[i];
            var contentId = $"image{Attachments.Count + 1}";
            Attachments.Add(new EmailAttachment($"{contentId}.jpg", "image/jpeg", image.Jpeg, contentId));
            var padding = i < list.Count - 1 ? $"padding-right:{gap}px;" : "";
            html.Append($"<td valign=\"top\" width=\"{width}\" style=\"{padding}\">")
                .Append($"<img src=\"cid:{contentId}\" width=\"{width}\" alt=\"{Encode(image.Caption)}\" style=\"display:block;width:100%;max-width:{width}px;height:auto;border:0;border-radius:4px;\">")
                .Append($"<p style=\"{Font}margin:4px 0 0 0;font-size:12px;line-height:1.4;color:#777777;\">{Encode(image.Caption)}</p>")
                .Append("</td>");
        }
        html.Append("</tr></table>");
        var text = list.Count == 1 ? "(1 picture in the HTML version of this email)" : $"({list.Count} pictures in the HTML version of this email)";
        return Add(html.ToString(), text, Kind.Raw);
    }

    private BrandedEmail Add(string html, string text, Kind kind, string? label = null)
    {
        _blocks.Add((html, text, kind, label));
        return this;
    }

    public static string Encode(string text) => HtmlEncoder.Default.Encode(text);

    public string ToHtml()
    {
        var b = Brand;
        var accent = Encode(b.AccentColour);
        var font = Font;
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">")
            .Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
            .Append($"<title>{Encode(_heading)}</title></head>")
            .Append($"<body style=\"margin:0;padding:0;background:#f3f5f4;{font}\">")
            // Preview text in the inbox list - the heading, rather than the wordmark.
            .Append($"<div style=\"display:none;max-height:0;overflow:hidden;\">{Encode(_heading)}</div>")
            .Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:#f3f5f4;\"><tr><td align=\"center\" style=\"padding:24px 12px;\">")
            .Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"max-width:600px;background:#ffffff;border-radius:8px;overflow:hidden;\">");

        // Header band: the logo if one is configured, else the product name as a wordmark.
        html.Append($"<tr><td style=\"background:{accent};padding:20px 32px;\">");
        if(!string.IsNullOrWhiteSpace(b.LogoUrl)){
            html.Append($"<img src=\"{Encode(b.LogoUrl)}\" alt=\"{Encode(b.DisplayName)}\" height=\"36\" style=\"display:block;height:36px;border:0;\">");
        } else {
            html.Append($"<span style=\"{font}font-size:22px;font-weight:700;color:#ffffff;letter-spacing:0.3px;\">{Encode(b.DisplayName)}</span>");
            if(!string.IsNullOrWhiteSpace(b.Tagline)){
                html.Append($"<br><span style=\"{font}font-size:13px;color:#ffffff;opacity:0.85;\">{Encode(b.Tagline)}</span>");
            }
        }
        html.Append("</td></tr>");

        html.Append("<tr><td style=\"padding:32px 32px 8px 32px;\">")
            .Append($"<h1 style=\"{font}margin:0 0 16px 0;font-size:20px;line-height:1.3;color:#1a1a1a;\">{Encode(_heading)}</h1>");
        foreach(var (blockHtml, _, kind, label) in _blocks){
            switch(kind){
                case Kind.Paragraph:
                    html.Append($"<p style=\"{font}margin:0 0 16px 0;font-size:15px;line-height:1.6;color:#333333;\">{blockHtml}</p>");
                    break;
                case Kind.Button:
                    // blockHtml is the encoded URL.
                    html.Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:8px 0 12px 0;\"><tr>")
                        .Append($"<td style=\"background:{accent};border-radius:6px;\">")
                        .Append($"<a href=\"{blockHtml}\" style=\"{font}display:inline-block;padding:12px 24px;font-size:15px;font-weight:600;color:#ffffff;text-decoration:none;\">{Encode(label ?? "Open")}</a>")
                        .Append("</td></tr></table>")
                        .Append($"<p style=\"{font}margin:0 0 20px 0;font-size:12px;line-height:1.5;color:#777777;word-break:break-all;\">")
                        .Append($"Or copy this link into your browser:<br><a href=\"{blockHtml}\" style=\"color:{accent};\">{blockHtml}</a></p>");
                    break;
                case Kind.SmallPrint:
                    html.Append($"<p style=\"{font}margin:0 0 12px 0;font-size:13px;line-height:1.5;color:#777777;\">{blockHtml}</p>");
                    break;
                case Kind.Raw:
                    html.Append(blockHtml);
                    break;
            }
        }
        html.Append("</td></tr>");

        // Footer.
        html.Append($"<tr><td style=\"padding:16px 32px 24px 32px;border-top:1px solid #e6e9e7;{font}font-size:12px;line-height:1.5;color:#999999;\">")
            .Append($"{Encode(b.DisplayName)}");
        if(!string.IsNullOrWhiteSpace(b.CompanyName)){
            html.Append($" &middot; {Encode(b.CompanyName)}");
        }
        if(!string.IsNullOrWhiteSpace(b.WebsiteUrl)){
            html.Append($"<br><a href=\"{Encode(b.WebsiteUrl)}\" style=\"color:#999999;\">{Encode(b.WebsiteUrl)}</a>");
        }
        html.Append("</td></tr></table></td></tr></table></body></html>");
        return html.ToString();
    }

    public string ToText()
    {
        var b = Brand;
        var text = new StringBuilder();
        text.AppendLine(_heading).AppendLine();
        foreach(var (_, blockText, _, _) in _blocks){
            text.AppendLine(blockText).AppendLine();
        }
        text.AppendLine("--");
        text.AppendLine(string.IsNullOrWhiteSpace(b.CompanyName) ? b.DisplayName : $"{b.DisplayName} - {b.CompanyName}");
        if(!string.IsNullOrWhiteSpace(b.WebsiteUrl)){
            text.AppendLine(b.WebsiteUrl);
        }
        return text.ToString();
    }
}

// A picture for BrandedEmail.Images().
public record EmailImage(byte[] Jpeg, string Caption);

// A file sent with an email. ContentId set = inline, referenced from the HTML as cid:<ContentId>.
public record EmailAttachment(string FileName, string ContentType, byte[] Content, string? ContentId = null);

// The "Email" configuration section. The defaults are deliberately neutral placeholders: each
// install sets its own branding in its App Service settings (Email__ProductName etc. - see the
// azure-helpers create scripts and the README).
public class EmailBrandOptions
{
    // Plain name, for subjects and sentences.
    public string ProductName { get; set; } = "Timelapse";
    // The name as shown in the header and footer, e.g. with a trademark symbol ("EnviroEyes™").
    // Defaults to ProductName.
    public string? Wordmark { get; set; }
    public string DisplayName => string.IsNullOrWhiteSpace(Wordmark) ? ProductName : Wordmark;
    public string? Tagline { get; set; }
    public string? CompanyName { get; set; } = "Example Ltd";
    // Header band and button colour.
    public string AccentColour { get; set; } = "#334155";
    // Absolute URL of a logo for the header (white or light, on the accent colour; shown 36px
    // tall). Without one, the product name is shown as text.
    public string? LogoUrl { get; set; }
    // Footer link; none if empty.
    public string? WebsiteUrl { get; set; }
    // IANA time zone for times shown in emails (e.g. an event's start), e.g. "Pacific/Auckland".
    public string TimeZone { get; set; } = "UTC";

}
