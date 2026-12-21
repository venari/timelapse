using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace timelapse.api.ExternalImagery
{
    // Reading the date and time burnt into a photo (a webcam's caption, "21-12-2026 10:19:45"), for
    // feeds whose photos carry no usable time otherwise. Works for any source: a feed opts in with
    // its "timestamp" field set to "overlay" (see OverlayTimeFields) and the poller does the rest.

    // The feed form fields this needs. A source offers it by adding OverlayTimeFields.Option to its
    // "timestamp" select and OverlayTimeFields.Fields to its descriptor.
    public static class OverlayTimeFields
    {
        public const string TimestampKey = "timestamp";
        public const string OverlayValue = "overlay";
        public const string RegionKey = "overlayRegion";
        public const string DateOrderKey = "overlayDateOrder";
        public const string TimeZoneKey = "overlayTimeZone";
        public const string ClockKey = "overlayClock";
        public const string Section = "Photo time";
        public const string DefaultTimeZone = "Pacific/Auckland";

        public static readonly SourceFieldOption Option = new(OverlayValue, "Read from the date and time shown in the image");

        private static readonly SourceFieldCondition WhenOverlay = new(TimestampKey, new[] { OverlayValue });

        public static readonly SourceField[] Fields =
        {
            new(RegionKey, "Where the date and time are shown", SourceFieldType.Region, Required: true,
                Help: "Draw a box around the date and time on a sample photo (press Test to get one). A snug box reads best; other text inside it is ignored.",
                ShowWhen: WhenOverlay, Section: Section),
            new(DateOrderKey, "Date order", SourceFieldType.Select, Default: "dmy", Options: new SourceFieldOption[]
            {
                new("dmy", "Day first (21-12-2026)"),
                new("mdy", "Month first (12-21-2026)"),
                new("ymd", "Year first (2026-12-21)"),
            },
                Help: "Only matters for all-number dates. Dates with a month name, or a four-digit year first, are read either way.",
                ShowWhen: WhenOverlay, Section: Section),
            new(TimeZoneKey, "Time zone of the shown time", SourceFieldType.Text, Default: DefaultTimeZone,
                Placeholder: DefaultTimeZone,
                Help: "A time zone name such as Pacific/Auckland, Australia/Sydney or UTC - daylight saving is allowed for. Ignored when the text includes its own offset, like +13:00 or Z.",
                ShowWhen: WhenOverlay, Section: Section),
            new(ClockKey, "Clock correction", SourceFieldType.Select, Default: "none", Options: new SourceFieldOption[]
            {
                new("none", "None - the camera's clock is right"),
                new("standard", "Shows standard time all year (never changes for daylight saving)"),
                new("plus1h", "Add 1 hour (the camera's clock is an hour slow)"),
                new("minus1h", "Subtract 1 hour (the camera's clock is an hour fast)"),
            },
                Help: "For a camera whose clock wasn't changed for daylight saving. \"Standard time all year\" suits a clock left on NZST: it's then right in winter and an hour slow in summer, which this allows for. Add or subtract an hour for a clock that's simply out by one.",
                ShowWhen: WhenOverlay, Section: Section),
        };

        public static bool Enabled(FeedConfig config) => config.Get(TimestampKey) == OverlayValue;
    }

    // What came of reading a photo's time. Utc is null when it couldn't be read (or was implausible),
    // and the photo keeps its other time. Note says what happened, for the feed page.
    // ClockOffset is how far the time read (after any clock correction) was from the fetch time,
    // whether or not it was believed - for spotting a camera clock that's out by an hour (see
    // ClockSuggestion). Null when no time could be read.
    public record OverlayTimeResult(DateTime? Utc, string Note, string? TextRead = null, DateTime? LocalTime = null, TimeSpan? ClockOffset = null);

    public static class OverlayTime
    {
        // A reading further out than this is taken as a misread rather than believed.
        public static readonly TimeSpan MaxFuture = TimeSpan.FromMinutes(10);
        public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

        // Problems with the overlay fields, for the feed form. None when the feed doesn't use them.
        public static IEnumerable<string> Validate(FeedConfig config)
        {
            if (!OverlayTimeFields.Enabled(config))
            {
                yield break;
            }
            if (ParseRegion(config.Get(OverlayTimeFields.RegionKey)) == null)
            {
                yield return "Draw a box around the date and time on a sample photo.";
            }
            if (FindZone(config.Get(OverlayTimeFields.TimeZoneKey, OverlayTimeFields.DefaultTimeZone)) == null)
            {
                yield return $"Time zone '{config.Get(OverlayTimeFields.TimeZoneKey)}' isn't one this server knows - use a name like Pacific/Auckland or UTC.";
            }
        }

        public static OverlayTimeResult Read(OverlayTextReader reader, FeedConfig config, byte[] jpeg, DateTime fetchedAtUtc)
        {
            var region = ParseRegion(config.Get(OverlayTimeFields.RegionKey));
            var zone = FindZone(config.Get(OverlayTimeFields.TimeZoneKey, OverlayTimeFields.DefaultTimeZone));
            if (region == null || zone == null)
            {
                return new OverlayTimeResult(null, "The date and time box or time zone isn't set, so the fetch time was used.");
            }
            using var bitmap = SKBitmap.Decode(jpeg);
            if (bitmap == null)
            {
                return new OverlayTimeResult(null, "Couldn't decode the photo to read its time; used the fetch time.");
            }

            List<string> lines;
            try
            {
                lines = reader.ReadLines(bitmap, region.Value);
            }
            catch (Exception ex) when (ex is OnnxRuntimeException or FileNotFoundException or DllNotFoundException or TypeInitializationException)
            {
                return new OverlayTimeResult(null, $"Text reading isn't working on this server ({ex.GetType().Name}); used the fetch time.");
            }

            var order = config.Get(OverlayTimeFields.DateOrderKey, "dmy");
            var clock = config.Get(OverlayTimeFields.ClockKey, "none");
            var correction = clock switch
            {
                "standard" => " (as standard time)",
                "plus1h" => " (plus 1 hour)",
                "minus1h" => " (less 1 hour)",
                _ => "",
            };
            string? rejected = null;
            TimeSpan? rejectedOffset = null;
            foreach (var line in lines)
            {
                if (!OverlayTimestampParser.TryParse(line, order, out var local, out var offset))
                {
                    continue;
                }
                var utc = offset is TimeSpan o
                    ? DateTime.SpecifyKind(local - o, DateTimeKind.Utc)
                    : clock == "standard"
                        ? DateTime.SpecifyKind(local - zone.BaseUtcOffset, DateTimeKind.Utc)
                        : ToUtc(local, zone, fetchedAtUtc);
                utc += ClockShift(clock);
                if (utc > fetchedAtUtc + MaxFuture || utc < fetchedAtUtc - MaxAge)
                {
                    rejectedOffset ??= utc - fetchedAtUtc;
                    rejected ??= utc < fetchedAtUtc - MaxAge
                        ? $"Read \"{line}\" as {local:yyyy-MM-dd HH:mm:ss}, but that's {Describe(utc - fetchedAtUtc)} the fetch time - either the source hasn't updated its image since then, or the camera's clock is wrong. Used the fetch time."
                        : $"Read \"{line}\" as {local:yyyy-MM-dd HH:mm:ss}, but that's {Describe(utc - fetchedAtUtc)} the fetch time, so it looks like a misread; used the fetch time.";
                    continue;
                }
                return new OverlayTimeResult(utc, $"Read \"{line}\" from the photo{correction}.", line, local, utc - fetchedAtUtc);
            }
            if (rejected != null)
            {
                return new OverlayTimeResult(null, rejected, null, null, rejectedOffset);
            }
            var seen = lines.Where(l => l.Trim().Length > 0).Select(l => $"\"{l}\"").ToList();
            return new OverlayTimeResult(null, seen.Count == 0
                ? "Found no text in the date and time box; used the fetch time. Check the box is around the date and time."
                : $"Couldn't find a date and time in what the box shows ({string.Join(", ", seen.Take(3))}); used the fetch time.");
        }

        // A camera clock that's out by an hour (see OverlayTimeFields.ClockKey). Moving the result
        // is the same as moving the reading: "the clock is an hour slow" means the true time is an
        // hour later than shown.
        public static TimeSpan ClockShift(string clock) => clock switch
        {
            "plus1h" => TimeSpan.FromHours(1),
            "minus1h" => TimeSpan.FromHours(-1),
            _ => TimeSpan.Zero,
        };

        // Local wall-clock time in a zone, to UTC. In the hour daylight saving repeats, the reading
        // closest to the fetch time wins; in the hour it skips (a clock that wasn't changed yet),
        // the standard offset applies.
        public static DateTime ToUtc(DateTime local, TimeZoneInfo zone, DateTime fetchedAtUtc)
        {
            local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(local))
            {
                return DateTime.SpecifyKind(local - zone.BaseUtcOffset, DateTimeKind.Utc);
            }
            if (zone.IsAmbiguousTime(local))
            {
                return zone.GetAmbiguousTimeOffsets(local)
                    .Select(o => DateTime.SpecifyKind(local - o, DateTimeKind.Utc))
                    .OrderBy(u => Math.Abs((u - fetchedAtUtc).Ticks))
                    .First();
            }
            return TimeZoneInfo.ConvertTimeToUtc(local, zone);
        }

        public static TimeZoneInfo? FindZone(string id) =>
            TimeZoneInfo.TryFindSystemTimeZoneById(id.Trim(), out var zone) ? zone : null;

        // "x,y,w,h" as fractions of the photo's width and height.
        public static (double X, double Y, double W, double H)? ParseRegion(string text)
        {
            var parts = text.Split(',');
            if (parts.Length != 4)
            {
                return null;
            }
            var v = new double[4];
            for (var i = 0; i < 4; i++)
            {
                if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || v[i] < 0 || v[i] > 1)
                {
                    return null;
                }
            }
            if (v[2] < 0.005 || v[3] < 0.005 || v[0] + v[2] > 1.0001 || v[1] + v[3] > 1.0001)
            {
                return null;
            }
            return (v[0], v[1], v[2], v[3]);
        }

        private static string Describe(TimeSpan difference) =>
            difference > TimeSpan.Zero
                ? $"{FormatSpan(difference)} after"
                : $"{FormatSpan(-difference)} before";

        private static string FormatSpan(TimeSpan span) =>
            span.TotalDays >= 2 ? $"{span.TotalDays:0} days" : span.TotalHours >= 2 ? $"{span.TotalHours:0} hours" : $"{span.TotalMinutes:0} minutes";
    }

    // Finds a date and time in a line of OCR'd text: ISO 8601 (2026-12-21T10:19:45+13:00), all-number
    // dates in the feed's date order (21-12-2026, 21/12/26, 21.12.2026), and dates with month names
    // (21 Dec 2026, Dec 21, 2026, 2026 Dec 21); the time may come before or after the date, with or
    // without seconds, 24-hour or am/pm. An offset right after the time (Z, +13:00, -0500) is used
    // instead of the feed's time zone.
    public static class OverlayTimestampParser
    {
        private const string Months = "jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec";
        private const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

        private static readonly Regex YearFirst = new(@"(?<!\d)(?<y>\d{4})\s*[-/.]\s*(?<m>\d{1,2})\s*[-/.]\s*(?<d>\d{1,2})(?!\d)", Opts, Timeout);
        private static readonly Regex Numeric = new(@"(?<!\d)(?<a>\d{1,2})\s*[-/.]\s*(?<b>\d{1,2})\s*[-/.]\s*(?<c>\d{4}|\d{2})(?!\d)", Opts, Timeout);
        // OCR sometimes drops spaces, so a date's last number can run straight into the time
        // ("2026Apr3012:40") - allowed only where what follows is an hour:minute.
        private const string EndOrTime = @"(?:(?!\d)|(?=\d{1,2}\s*[:.]\s*\d{2}))";
        private static readonly Regex DayMonthName = new($@"(?<!\d)(?<d>\d{{1,2}})(?:st|nd|rd|th)?[\s\-/.,]*(?<m>{Months})[a-z]*\.?[\s\-/.,]*(?<y>\d{{4}}|\d{{2}}){EndOrTime}", Opts, Timeout);
        private static readonly Regex MonthNameDay = new($@"(?<![a-z])(?<m>{Months})[a-z]*\.?[\s\-/.,]*(?<d>\d{{1,2}})(?:st|nd|rd|th)?[\s,]+(?<y>\d{{4}}){EndOrTime}", Opts, Timeout);
        private static readonly Regex YearMonthName = new($@"(?<!\d)(?<y>\d{{4}})[\s\-/.,]*(?<m>{Months})[a-z]*\.?[\s\-/.,]*(?<d>\d{{1,2}}){EndOrTime}", Opts, Timeout);
        private static readonly Regex Time = new(
            @"(?<!\d)(?<h>\d{1,2})\s*[:.h]\s*(?<mi>\d{2})(?:\s*[:.]\s*(?<s>\d{2}))?(?:[.,]\d{1,6})?(?<!\.)" +
            @"(?:\s*(?<ap>a\.?\s?m\.?|p\.?\s?m\.?)(?!(?-i:[a-z])))?" +
            @"(?:\s*(?<z>Z(?![a-z])|[+\-]\d{2}:?\d{2}))?",
            Opts, Timeout);

        public static bool TryParse(string text, string dateOrder, out DateTime local, out TimeSpan? offset)
        {
            local = default;
            offset = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            var normalised = Normalise(text);
            try
            {
                if (!FindDate(normalised, dateOrder, out var date, out var dateStart, out var dateLength))
                {
                    return false;
                }
                // Look for the time with the date blanked out, so "21.12.2026" can't read as 21:12.
                var rest = normalised[..dateStart] + new string(' ', dateLength) + normalised[(dateStart + dateLength)..];
                foreach (Match m in Time.Matches(rest))
                {
                    if (TryTime(m, out var time, out offset))
                    {
                        local = date + time;
                        return true;
                    }
                }
            }
            catch (RegexMatchTimeoutException)
            {
            }
            return false;
        }

        // OCR confuses a few letters and digits; put digits back where they sit among digits.
        private static string Normalise(string text)
        {
            var s = Regex.Replace(text, @"(?<=[\d:/.\-]|^|\s)[Oo](?=[\d:/.\-])|(?<=\d)[Oo](?=\d|\s|$)", "0");
            s = Regex.Replace(s, @"(?<=[\d:/.\-])[Il|](?=[\d:/.\-])|(?<=\d)[Il|](?=\d)|(?<=[\s:]|^)[Il|](?=\d)", "1");
            return s;
        }

        private static bool FindDate(string s, string order, out DateTime date, out int start, out int length)
        {
            date = default;
            start = length = 0;
            Match m;

            // Unambiguous forms first.
            if ((m = YearFirst.Match(s)).Success && Make(m, "y", "m", "d", out date)) return Found(m, out start, out length);
            if ((m = DayMonthName.Match(s)).Success && MakeNamed(m, out date)) return Found(m, out start, out length);
            if ((m = MonthNameDay.Match(s)).Success && MakeNamed(m, out date)) return Found(m, out start, out length);
            if ((m = YearMonthName.Match(s)).Success && MakeNamed(m, out date)) return Found(m, out start, out length);

            foreach (Match n in Numeric.Matches(s))
            {
                var ok = order switch
                {
                    "mdy" => Make(n, "c", "a", "b", out date),
                    "ymd" => Make(n, "a", "b", "c", out date),
                    _ => Make(n, "c", "b", "a", out date),
                };
                if (ok) return Found(n, out start, out length);
            }
            return false;
        }

        private static bool Found(Match m, out int start, out int length)
        {
            start = m.Index;
            length = m.Length;
            return true;
        }

        private static bool Make(Match m, string y, string mo, string d, out DateTime date) =>
            Build(Year(m.Groups[y].Value), int.Parse(m.Groups[mo].Value), int.Parse(m.Groups[d].Value), out date);

        private static bool MakeNamed(Match m, out DateTime date)
        {
            var month = Array.IndexOf(Months.Split('|'), m.Groups["m"].Value[..3].ToLowerInvariant()) + 1;
            return Build(Year(m.Groups["y"].Value), month, int.Parse(m.Groups["d"].Value), out date);
        }

        private static int Year(string text)
        {
            var y = int.Parse(text);
            return text.Length == 2 ? 2000 + y : y;
        }

        private static bool Build(int year, int month, int day, out DateTime date)
        {
            date = default;
            if (year < 2000 || year > 2100 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            {
                return false;
            }
            date = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified);
            return true;
        }

        private static bool TryTime(Match m, out TimeSpan time, out TimeSpan? offset)
        {
            time = default;
            offset = null;
            var h = int.Parse(m.Groups["h"].Value);
            var mi = int.Parse(m.Groups["mi"].Value);
            var s = m.Groups["s"].Success ? int.Parse(m.Groups["s"].Value) : 0;
            if (m.Groups["ap"].Success)
            {
                if (h < 1 || h > 12) return false;
                var pm = char.ToLowerInvariant(m.Groups["ap"].Value[0]) == 'p';
                h = h % 12 + (pm ? 12 : 0);
            }
            if (h > 23 || mi > 59 || s > 59)
            {
                return false;
            }
            time = new TimeSpan(h, mi, s);
            if (m.Groups["z"].Success)
            {
                var z = m.Groups["z"].Value.Replace(":", "");
                if (z.Equals("Z", StringComparison.OrdinalIgnoreCase))
                {
                    offset = TimeSpan.Zero;
                }
                else
                {
                    var oh = int.Parse(z.Substring(1, 2));
                    var om = int.Parse(z.Substring(3, 2));
                    if (oh > 14 || om > 59) return false;
                    offset = new TimeSpan(oh, om, 0) * (z[0] == '-' ? -1 : 1);
                }
            }
            return true;
        }
    }

    // Reads lines of text in an area of a photo with PaddleOCR's text-line recognition model (see
    // Ocr/README.md), run by ONNX Runtime in-process. Recognition only: it expects one line of text,
    // so the area is first narrowed to the band of text in it and split into separate runs (a date
    // on the left of a caption bar, a copyright notice on the right), each read on its own.
    //
    // One per app, loaded on first use (about 11 MB of model, ~0.1 s of CPU per line). Single-
    // threaded inference, to keep CPU use predictable on a small App Service plan.
    public sealed class OverlayTextReader : IDisposable
    {
        private const int ModelHeight = 48;
        // Lines longer than this (in model pixels) are cut, bounding the work per read.
        private const int MaxModelWidth = 2400;
        private const int MaxSegments = 6;

        private readonly Lazy<(InferenceSession Session, string[] Chars, bool[] Allowed)> _model;
        private readonly ILogger<OverlayTextReader> _logger;

        public OverlayTextReader(ILogger<OverlayTextReader> logger)
        {
            _logger = logger;
            _model = new Lazy<(InferenceSession, string[], bool[])>(Load, LazyThreadSafetyMode.ExecutionAndPublication);
        }

        private (InferenceSession, string[], bool[]) Load()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "ExternalImagery", "Ocr");
            var options = new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
            var session = new InferenceSession(Path.Combine(dir, "ch_PP-OCRv4_rec_infer.onnx"), options);
            // Class 0 is the CTC blank, then the dictionary, then a space.
            var chars = new[] { "" }.Concat(File.ReadAllLines(Path.Combine(dir, "ppocr_keys_v1.txt"))).Append(" ").ToArray();
            // Only ASCII is of any use for dates and times; masking the rest stops a smudge reading
            // as a CJK character.
            var allowed = chars.Select((c, i) => i == 0 || (c.Length == 1 && c[0] >= ' ' && c[0] <= '~')).ToArray();
            _logger.LogInformation("OCR model loaded ({Classes} classes)", chars.Length);
            return (session, chars, allowed);
        }

        // Every line of text found in the area (fractions of the photo), best guess first: each run
        // of text the narrowing finds, then the whole area as drawn.
        public List<string> ReadLines(SKBitmap photo, (double X, double Y, double W, double H) area)
        {
            var rect = SKRectI.Create(
                (int)Math.Round(area.X * photo.Width), (int)Math.Round(area.Y * photo.Height),
                Math.Max(1, (int)Math.Round(area.W * photo.Width)), Math.Max(1, (int)Math.Round(area.H * photo.Height)));
            rect.Intersect(SKRectI.Create(0, 0, photo.Width, photo.Height));
            if (rect.Width < 4 || rect.Height < 4)
            {
                return new List<string>();
            }

            using var crop = new SKBitmap(rect.Width, rect.Height);
            if (!photo.ExtractSubset(crop, rect))
            {
                return new List<string>();
            }
            var lines = new List<string>();
            foreach (var segment in TextSegments(crop).Take(MaxSegments).Append(SKRectI.Create(0, 0, crop.Width, crop.Height)))
            {
                using var part = new SKBitmap(segment.Width, segment.Height);
                if (crop.ExtractSubset(part, segment))
                {
                    var text = Recognise(part).Trim();
                    if (text.Length > 0 && !lines.Contains(text))
                    {
                        lines.Add(text);
                    }
                }
            }
            return lines;
        }

        private string Recognise(SKBitmap line)
        {
            var (session, chars, allowed) = _model.Value;
            var width = Math.Clamp((int)Math.Ceiling(line.Width * (double)ModelHeight / line.Height), 8, MaxModelWidth);
            using var scaled = line.Resize(new SKImageInfo(width, ModelHeight, SKColorType.Rgba8888, SKAlphaType.Opaque),
                new SKSamplingOptions(SKCubicResampler.Mitchell));
            if (scaled == null)
            {
                return "";
            }

            // BGR, scaled to [-1, 1] - how PaddleOCR trained it.
            var input = new DenseTensor<float>(new[] { 1, 3, ModelHeight, width });
            var pixels = scaled.Pixels;
            for (var y = 0; y < ModelHeight; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var c = pixels[y * width + x];
                    input[0, 0, y, x] = c.Blue / 127.5f - 1f;
                    input[0, 1, y, x] = c.Green / 127.5f - 1f;
                    input[0, 2, y, x] = c.Red / 127.5f - 1f;
                }
            }

            using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.First(), input) });
            var output = results.First().AsTensor<float>(); // [1, steps, classes]
            int steps = output.Dimensions[1], classes = Math.Min(output.Dimensions[2], chars.Length);

            // Greedy CTC: best class per step, repeats merged, blanks dropped.
            var text = new StringBuilder();
            var previous = -1;
            for (var t = 0; t < steps; t++)
            {
                var best = 0;
                var bestScore = float.MinValue;
                for (var k = 0; k < classes; k++)
                {
                    if (allowed[k] && output[0, t, k] > bestScore)
                    {
                        bestScore = output[0, t, k];
                        best = k;
                    }
                }
                if (best != 0 && best != previous)
                {
                    text.Append(chars[best]);
                }
                previous = best;
            }
            return text.ToString();
        }

        // Runs of text in an image: the rows with the most sharp left-right changes in brightness
        // (text is mostly upright strokes, unlike clouds or a caption bar's edge), split where
        // there's a gap wider than the text is tall. Biggest first.
        private static List<SKRectI> TextSegments(SKBitmap image)
        {
            int w = image.Width, h = image.Height;
            var pixels = image.Pixels;
            var grey = new float[w * h];
            for (var i = 0; i < grey.Length; i++)
            {
                var c = pixels[i];
                grey[i] = 0.299f * c.Red + 0.587f * c.Green + 0.114f * c.Blue;
            }
            var edge = new bool[w * h];
            var rows = new int[h];
            for (var y = 0; y < h; y++)
            {
                for (var x = 1; x < w - 1; x++)
                {
                    if (Math.Abs(grey[y * w + x + 1] - grey[y * w + x - 1]) > 90)
                    {
                        edge[y * w + x] = true;
                        rows[y]++;
                    }
                }
            }

            // Bands of rows with text in, heaviest first.
            var rowMin = Math.Max(2, w / 100);
            var bands = new List<(int Start, int End, int Mass)>();
            for (var y = 0; y < h;)
            {
                if (rows[y] < rowMin)
                {
                    y++;
                    continue;
                }
                var start = y;
                var mass = 0;
                while (y < h && rows[y] >= rowMin)
                {
                    mass += rows[y];
                    y++;
                }
                bands.Add((start, y, mass));
            }

            var segments = new List<(SKRectI Rect, int Mass)>();
            foreach (var band in bands.OrderByDescending(b => b.Mass).Take(3))
            {
                var bandHeight = band.End - band.Start;
                if (bandHeight < 4)
                {
                    continue;
                }
                var cols = new int[w];
                for (var y = band.Start; y < band.End; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        if (edge[y * w + x]) cols[x]++;
                    }
                }
                var gap = Math.Max(3, bandHeight);
                var pad = Math.Max(2, bandHeight / 4);
                int runStart = -1, lastInk = -1, runMass = 0;
                for (var x = 0; x <= w; x++)
                {
                    var ink = x < w && cols[x] > 0;
                    if (ink)
                    {
                        if (runStart < 0) runStart = x;
                        lastInk = x;
                        runMass += cols[x];
                    }
                    if (runStart >= 0 && (x == w || (!ink && x - lastInk > gap)))
                    {
                        if (lastInk - runStart + 1 >= bandHeight)
                        {
                            var left = Math.Max(0, runStart - pad);
                            var top = Math.Max(0, band.Start - pad);
                            segments.Add((SKRectI.Create(left, top, Math.Min(w, lastInk + 1 + pad) - left, Math.Min(h, band.End + pad) - top), runMass));
                        }
                        runStart = -1;
                        runMass = 0;
                    }
                }
            }
            return segments.OrderByDescending(s => s.Mass).Select(s => s.Rect).ToList();
        }

        public void Dispose()
        {
            if (_model.IsValueCreated)
            {
                _model.Value.Session.Dispose();
            }
        }
    }
}

namespace timelapse.api.ExternalImagery
{
    // Spots a camera whose clock is out by an hour - usually one never changed for daylight saving -
    // from how far the times read from its photos have been from when they were fetched. Live
    // webcams serve photos seconds or minutes old, so a steady gap of about an hour points at the
    // clock. Only ever a suggestion: an image that genuinely updates hourly, or has stalled, looks
    // the same, and "standard time all year" and "add 1 hour" can't be told apart until daylight
    // saving next changes.
    public static class ClockSuggestion
    {
        public const int Keep = 8;
        private const int Window = 6;
        private const int MinMatches = 4;
        private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(10);

        public record Suggestion(string Direction, int Matches, int Samples, string Message);

        // Adds a reading to the stored list (JSON array of seconds), keeping the most recent few.
        public static string Append(string? stored, TimeSpan offset)
        {
            var list = Parse(stored);
            list.Add((int)Math.Round(offset.TotalSeconds));
            return System.Text.Json.JsonSerializer.Serialize(list.TakeLast(Keep));
        }

        public static List<int> Parse(string? stored)
        {
            if (string.IsNullOrEmpty(stored)) return new List<int>();
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<List<int>>(stored) ?? new List<int>();
            }
            catch (System.Text.Json.JsonException)
            {
                return new List<int>();
            }
        }

        // From the feed's recent readings, if they make a case.
        public static Suggestion? FromHistory(string? stored, string clock, TimeZoneInfo? zone)
        {
            var recent = Parse(stored).TakeLast(Window).Select(s => TimeSpan.FromSeconds(s)).ToList();
            if (recent.Count < MinMatches) return null;
            foreach (var behind in new[] { true, false })
            {
                var matches = recent.Count(o => AboutAnHour(o, behind));
                if (matches >= MinMatches)
                {
                    var evidence = $"The times read from {matches} of the last {recent.Count} photos were about an hour {(behind ? "behind" : "ahead of")} when they were fetched.";
                    return new Suggestion(behind ? "behind" : "ahead", matches, recent.Count, evidence + " " + Advice(behind, clock, zone));
                }
            }
            return null;
        }

        // From a single reading (the Test button) - worded as a maybe, being one photo.
        public static Suggestion? FromOne(TimeSpan? offset, string clock, TimeZoneInfo? zone)
        {
            if (offset is not TimeSpan o) return null;
            foreach (var behind in new[] { true, false })
            {
                if (AboutAnHour(o, behind))
                {
                    return new Suggestion(behind ? "behind" : "ahead", 1, 1,
                        $"The time in this photo is about an hour {(behind ? "behind" : "ahead of")} now. " + Advice(behind, clock, zone));
                }
            }
            return null;
        }

        private static bool AboutAnHour(TimeSpan offset, bool behind) =>
            (offset - (behind ? TimeSpan.FromHours(-1) : TimeSpan.FromHours(1))).Duration() <= Tolerance;

        private static string Advice(bool behind, string clock, TimeZoneInfo? zone)
        {
            if (clock != "none")
            {
                return "That's with the current clock correction applied - the camera's clock may have been put right, or daylight saving has changed since. Check the Clock correction setting.";
            }
            if (!behind)
            {
                return "If the camera's clock is an hour fast, set Clock correction to \"Subtract 1 hour\".";
            }
            var inDaylightSaving = zone != null && zone.IsDaylightSavingTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
            return inDaylightSaving
                ? "If the camera's clock wasn't changed for daylight saving, set Clock correction to \"Shows standard time all year\" (or \"Add 1 hour\" if it's simply an hour slow). If the source only updates its image about once an hour, leave it as it is."
                : "If the camera's clock is an hour slow, set Clock correction to \"Add 1 hour\". If the source only updates its image about once an hour, leave it as it is.";
        }
    }
}
