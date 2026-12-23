using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Dom;

namespace timelapse.api.ExternalImagery
{
    // A web page that shows a webcam image whose address keeps changing - e.g. a council page
    // whose <img> points at /captures/1797996007/snap_c4-1797996007.jpg, a new folder every few
    // minutes. Each poll fetches the page, finds the image with a CSS selector and fetches that
    // image through HttpImagerySource (so duplicates, retries and photo times work the same). One
    // feed per image: a page showing three webcams is three feeds with different selectors.
    //
    // Only the page's HTML is read - images a page adds with JavaScript aren't seen.
    public class WebPageImagerySource : IImagerySource
    {
        private readonly HttpImagerySource _http;

        public WebPageImagerySource(HttpImagerySource http)
        {
            _http = http;
            Descriptor = new(
                Type: "web-page",
                Name: "Image on a web page",
                Description: "Finds an image on a web page each poll and fetches it - for webcam pages whose image address changes every time.",
                Fields:
                [
                    new("pageUrl", "Web page", SourceFieldType.Url, Required: true,
                        Placeholder: "https://example.com/webcams/",
                        Help: "The address of the page showing the image."),
                    new("selector", "Which image", SourceFieldType.ImageSelector, Required: true,
                        Placeholder: "img[src*=\"camera1-\"]",
                        Help: "Press Find images and pick one. Behind the scenes this is a CSS selector, which you can edit if the page is unusual."),
                    // Everything about fetching - authentication (sent only to the page's own
                    // site), photo times, extra headers - is the HTTP source's, minus its URL.
                    .. http.Descriptor.Fields.Where(f => f.Key != "url"),
                ]);
        }

        public SourceDescriptor Descriptor { get; }

        public IEnumerable<string> Validate(FeedConfig config)
        {
            foreach (var problem in _http.Validate(config))
            {
                yield return problem;
            }
            if (WebPageImages.SelectorProblem(config.Get("selector")) is { } selectorProblem)
            {
                yield return selectorProblem;
            }
        }

        private record PageState(string? ImageUrl, string? Image);

        public async Task<FetchResult> FetchAsync(FeedConfig config, string? state, CancellationToken cancellationToken)
        {
            var (document, page) = await LoadAsync(config, cancellationToken);
            var selector = config.Get("selector").Trim();
            var element = document.QuerySelector(selector)
                ?? throw new ImagerySourceException("The page no longer has the chosen image (nothing matches its selector). The page may have changed - press Find images and pick it again.");
            var imageUrl = WebPageImages.ImageUrlOf(element, BaseOf(document, page))
                ?? throw new ImagerySourceException($"The chosen element (<{element.LocalName}>) has no image address.");

            var previous = ParseState(state);
            // Same address as last time: a conditional request, normally a cheap "not modified".
            // A new address: only the content hash carries over, so a re-published identical
            // photo is still skipped.
            var imageState = imageUrl.AbsoluteUri == previous.ImageUrl ? previous.Image : HttpImagerySource.ForNewAddress(previous.Image);
            var imageConfig = config
                .With("url", imageUrl.AbsoluteUri)
                .With(HttpImagerySource.AuthOriginKey, page.FinalUrl.GetLeftPart(UriPartial.Authority));
            var result = await _http.FetchAsync(imageConfig, imageState, cancellationToken);
            return result with { State = JsonSerializer.Serialize(new PageState(imageUrl.AbsoluteUri, result.State)) };
        }

        // Every image on the page, each with a selector that picks it out - for the form's picker.
        public async Task<(Uri PageUrl, IReadOnlyList<WebPageImages.Candidate> Images)> FindImagesAsync(FeedConfig config, CancellationToken cancellationToken)
        {
            var (document, page) = await LoadAsync(config, cancellationToken);
            return (page.FinalUrl, WebPageImages.Find(document, BaseOf(document, page)));
        }

        private async Task<(IDocument Document, HttpImagerySource.WebPage Page)> LoadAsync(FeedConfig config, CancellationToken cancellationToken)
        {
            var page = await _http.FetchPageAsync(config.With("url", config.Get("pageUrl").Trim()), cancellationToken);
            var context = BrowsingContext.New(Configuration.Default);
            var document = await context.OpenAsync(r => r.Content(page.Html).Address(page.FinalUrl.AbsoluteUri), cancellationToken);
            return (document, page);
        }

        // Relative addresses resolve against the page's <base href>, if it has one.
        private static Uri BaseOf(IDocument document, HttpImagerySource.WebPage page) =>
            Uri.TryCreate(document.BaseUri, UriKind.Absolute, out var baseUri) ? baseUri : page.FinalUrl;

        private static PageState ParseState(string? state)
        {
            if (string.IsNullOrEmpty(state))
            {
                return new PageState(null, null);
            }
            try
            {
                return JsonSerializer.Deserialize<PageState>(state) ?? new PageState(null, null);
            }
            catch (JsonException)
            {
                return new PageState(null, null);
            }
        }
    }

    // Finding images in a page: their addresses, and selectors that keep finding them.
    public static partial class WebPageImages
    {
        public record Candidate(string Url, string Selector, string Kind, string? Alt, int? Width, int? Height);

        // Elements that can carry an image address, in the order a person reading the page sees them.
        private const string ImageElements = "img, picture source[srcset], video[poster], a[href], meta[property='og:image'], meta[name='twitter:image'], link[rel='image_src']";
        private const int MaxCandidates = 60;

        public static string? SelectorProblem(string selector)
        {
            if (string.IsNullOrWhiteSpace(selector))
            {
                return null; // "required" is reported by the descriptor check
            }
            try
            {
                var document = BrowsingContext.New(Configuration.Default).OpenNewAsync().GetAwaiter().GetResult();
                document.QuerySelector(selector);
                return null;
            }
            catch (DomException)
            {
                return $"\"{selector}\" isn't a valid CSS selector.";
            }
        }

        // The image address an element carries, resolved against the page: an <img>'s src (or the
        // lazy-loading attributes sites use instead), the largest srcset entry, a link's href, a
        // preview meta tag's content, a video's poster, or a CSS background image.
        public static Uri? ImageUrlOf(IElement element, Uri baseUri) =>
            AddressOf(element) is { } found ? Resolve(found.Value, baseUri) : null;

        private static (string Attribute, string Value)? AddressOf(IElement element)
        {
            string? Attr(string name) => element.GetAttribute(name) is { Length: > 0 } v && !v.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? v.Trim() : null;
            switch (element.LocalName)
            {
                case "img":
                    foreach (var name in new[] { "src", "data-src", "data-original", "data-lazy-src" })
                    {
                        if (Attr(name) is { } v)
                        {
                            return (name, v);
                        }
                    }
                    return Attr("srcset") is { } imgSet && LargestInSrcset(imgSet) is { } best ? ("srcset", best) : null;
                case "source":
                    return Attr("srcset") is { } set && LargestInSrcset(set) is { } largest ? ("srcset", largest) : null;
                case "video":
                    return Attr("poster") is { } poster ? ("poster", poster) : null;
                case "a":
                case "link":
                    return Attr("href") is { } href ? ("href", href) : null;
                case "meta":
                    return Attr("content") is { } content ? ("content", content) : null;
                default:
                    var style = element.GetAttribute("style") ?? "";
                    var match = BackgroundUrl().Match(style);
                    return match.Success ? ("style", match.Groups[1].Value) : null;
            }
        }

        // srcset "a.jpg 640w, b.jpg 1280w" (or 1x/2x): the biggest.
        private static string? LargestInSrcset(string srcset) =>
            srcset.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(entry => entry.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Where(parts => parts.Length > 0 && !parts[0].StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                .Select(parts => (Url: parts[0], Size: parts.Length > 1 && double.TryParse(parts[1].TrimEnd('w', 'x', 'W', 'X'), System.Globalization.CultureInfo.InvariantCulture, out var size) ? size : 1))
                .OrderByDescending(e => e.Size)
                .Select(e => e.Url)
                .FirstOrDefault();

        private static Uri? Resolve(string value, Uri baseUri) =>
            Uri.TryCreate(baseUri, System.Net.WebUtility.HtmlDecode(value), out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;

        public static IReadOnlyList<Candidate> Find(IDocument document, Uri baseUri)
        {
            var seen = new HashSet<string>();
            var found = new List<Candidate>();
            foreach (var element in document.QuerySelectorAll(ImageElements))
            {
                var url = ImageUrlOf(element, baseUri);
                if (url == null || !LooksLikeImage(element, url) || !seen.Add(url.AbsoluteUri))
                {
                    continue;
                }
                var kind = element.LocalName switch
                {
                    "a" => "link",
                    "meta" or "link" => "page preview",
                    "video" => "video poster",
                    _ => "image",
                };
                found.Add(new Candidate(url.AbsoluteUri, SelectorFor(element, document), kind,
                    element.GetAttribute("alt") is { Length: > 0 } alt ? alt.Trim() : null,
                    int.TryParse(element.GetAttribute("width"), out var w) ? w : null,
                    int.TryParse(element.GetAttribute("height"), out var h) ? h : null));
                if (found.Count >= MaxCandidates)
                {
                    break;
                }
            }
            return found;
        }

        // Links only count when they point at an image file; icons and SVG logos never do.
        private static bool LooksLikeImage(IElement element, Uri url)
        {
            var path = url.AbsolutePath.ToLowerInvariant();
            if (path.EndsWith(".svg") || path.EndsWith(".ico"))
            {
                return false;
            }
            return element.LocalName != "a" || ImageExtension().IsMatch(path);
        }

        // A selector matching only this element - one that should still match it when the page is
        // republished with new image addresses. In order of preference: a stable id; a piece of
        // the image's address that doesn't change (the address minus long digit runs such as
        // timestamps: "snap_c4-" from snap_c4-1797996007.jpg); its alt text; its classes; and
        // last, its position in the page.
        public static string SelectorFor(IElement element, IDocument document)
        {
            bool Unique(string selector)
            {
                try
                {
                    var matches = document.QuerySelectorAll(selector);
                    return matches.Length == 1 && matches[0] == element;
                }
                catch (DomException)
                {
                    return false;
                }
            }
            var tag = element.LocalName;

            if (element.Id is { Length: > 0 } id && !LongDigits().IsMatch(id) && Unique($"#{CssIdent(id)}"))
            {
                return $"#{CssIdent(id)}";
            }
            if (tag == "meta")
            {
                var key = element.HasAttribute("property") ? "property" : "name";
                var selector = $"meta[{key}=\"{CssString(element.GetAttribute(key) ?? "")}\"]";
                if (Unique(selector))
                {
                    return selector;
                }
            }
            if (AddressOf(element) is { Attribute: not "style" } address)
            {
                foreach (var piece in StablePieces(address.Value))
                {
                    var selector = $"{tag}[{address.Attribute}*=\"{CssString(piece)}\"]";
                    if (Unique(selector))
                    {
                        return selector;
                    }
                }
            }
            if (element.GetAttribute("alt") is { Length: > 0 } alt && !LongDigits().IsMatch(alt))
            {
                var selector = $"{tag}[alt=\"{CssString(alt)}\"]";
                if (Unique(selector))
                {
                    return selector;
                }
            }
            var classes = element.ClassList.Where(c => !LongDigits().IsMatch(c)).ToList();
            if (classes.Count > 0)
            {
                var selector = tag + string.Concat(classes.Select(c => "." + CssIdent(c)));
                if (Unique(selector))
                {
                    return selector;
                }
            }
            return PositionSelector(element, Unique);
        }

        // Parts of an address that should survive republishing, best first: from the file name,
        // then the folder and file name together, each split at long digit runs (timestamps,
        // counters) and kept only if they have a letter in them and some length.
        private static IEnumerable<string> StablePieces(string address)
        {
            var path = address.Split('?', '#')[0];
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
            {
                yield break;
            }
            var tries = new List<string> { segments[^1] };
            if (segments.Length > 1)
            {
                tries.Add(segments[^2] + "/" + segments[^1]);
            }
            var emitted = new HashSet<string>();
            foreach (var text in tries)
            {
                foreach (var piece in LongDigits().Split(text).Where(p => p.Length >= 4 && p.Any(char.IsLetter)).OrderByDescending(p => p.Length))
                {
                    if (emitted.Add(piece))
                    {
                        yield return piece;
                    }
                }
            }
        }

        // tag:nth-of-type(n) steps up from the element, stopping at the first that makes it unique
        // (or at an ancestor with a stable id).
        private static string PositionSelector(IElement element, Func<string, bool> unique)
        {
            var steps = new List<string>();
            for (var node = element; node != null && node.LocalName is not ("html" or "body"); node = node.ParentElement)
            {
                if (node != element && node.Id is { Length: > 0 } id && !LongDigits().IsMatch(id))
                {
                    steps.Insert(0, $"#{CssIdent(id)}");
                    var anchored = string.Join(" > ", steps);
                    if (unique(anchored))
                    {
                        return anchored;
                    }
                    steps.RemoveAt(0);
                }
                var index = 1;
                for (var sibling = node.PreviousElementSibling; sibling != null; sibling = sibling.PreviousElementSibling)
                {
                    if (sibling.LocalName == node.LocalName)
                    {
                        index++;
                    }
                }
                steps.Insert(0, $"{node.LocalName}:nth-of-type({index})");
                var selector = string.Join(" > ", steps);
                if (unique(selector))
                {
                    return selector;
                }
            }
            return "body > " + string.Join(" > ", steps);
        }

        private static string CssString(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ");

        private static string CssIdent(string value) =>
            string.Concat(value.Select((c, i) => char.IsAsciiLetterOrDigit(c) && !(i == 0 && char.IsAsciiDigit(c)) || c is '-' or '_' ? c.ToString() : $"\\{(int)c:x} "));

        [GeneratedRegex(@"\d{4,}")]
        private static partial Regex LongDigits();

        [GeneratedRegex(@"\.(jpe?g|png|webp|gif|bmp|avif)$")]
        private static partial Regex ImageExtension();

        [GeneratedRegex(@"background(?:-image)?\s*:[^;]*url\(\s*['""]?([^'"")]+)['""]?\s*\)", RegexOptions.IgnoreCase)]
        private static partial Regex BackgroundUrl();
    }
}
