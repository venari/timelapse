using System.Text.Json;
using SkiaSharp;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.Helpers
{
    public enum MaskStyle { Black, Pixelate }

    // One stored mask: its polygons and how they're hidden.
    public record MaskSet(MaskStyle Style, List<double[][]> Polygons);

    // Privacy masks: polygons painted out of a camera's photos before they're stored (see
    // Device.PrivacyMask and Viewpoint.PrivacyMask). Done here at upload rather than on the camera:
    // an ESP32 would have to decode a 2560x1920 JPEG (~10 MB as pixels, more than its PSRAM) and
    // re-encode it on battery, and the Pi cameras would need a second implementation. Burnt in, so
    // the unmasked photo is never stored - which also means a mask edit only affects later photos.
    //
    // Stored as {"style":"black"|"pixelate","polygons":[[[x,y],...],...]}, x/y as fractions of the
    // image width/height so a mask survives a change of capture resolution. A bare polygon array
    // (the first version's format) reads as black.
    public static class PrivacyMask
    {
        public const int MaxPolygons = 50;
        public const int MaxPoints = 100;
        private const int JpegQuality = 90;
        // Pixelation blocks: the image width divided into this many (64 px on a 2560-wide photo).
        // Deliberately coarse - fine pixelation of faces or text can be partly reversed.
        private const int PixelateBlocksAcross = 40;

        public static string StyleName(MaskStyle style) => style == MaskStyle.Pixelate ? "pixelate" : "black";

        public static MaskStyle? ParseStyle(string? name) => name?.Trim().ToLowerInvariant() switch
        {
            null or "" or "black" => MaskStyle.Black,
            "pixelate" => MaskStyle.Pixelate,
            _ => null,
        };

        public static MaskSet Parse(string? json)
        {
            var empty = new MaskSet(MaskStyle.Black, new());
            if (string.IsNullOrWhiteSpace(json))
            {
                return empty;
            }
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    return new MaskSet(MaskStyle.Black, root.Deserialize<List<double[][]>>() ?? new());
                }
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return empty;
                }
                var style = root.TryGetProperty("style", out var s) && s.ValueKind == JsonValueKind.String
                    ? ParseStyle(s.GetString()) ?? MaskStyle.Black
                    : MaskStyle.Black;
                var polygons = root.TryGetProperty("polygons", out var p) && p.ValueKind == JsonValueKind.Array
                    ? p.Deserialize<List<double[][]>>() ?? new()
                    : new();
                return new MaskSet(style, polygons);
            }
            catch (JsonException)
            {
                return empty;
            }
        }

        // Checks and tidies a mask from the editor. Returns the JSON to store (null for no mask),
        // or sets error.
        public static string? Normalise(List<double[][]>? polygons, string? styleName, out string? error)
        {
            error = null;
            var style = ParseStyle(styleName);
            if (style == null)
            {
                error = "Style must be \"black\" or \"pixelate\".";
                return null;
            }
            if (polygons == null || polygons.Count == 0)
            {
                return null;
            }
            if (polygons.Count > MaxPolygons)
            {
                error = $"At most {MaxPolygons} areas.";
                return null;
            }
            var tidy = new List<double[][]>();
            foreach (var polygon in polygons)
            {
                if (polygon == null || polygon.Length < 3)
                {
                    error = "Each area needs at least 3 points.";
                    return null;
                }
                if (polygon.Length > MaxPoints)
                {
                    error = $"Each area can have at most {MaxPoints} points.";
                    return null;
                }
                var points = new double[polygon.Length][];
                for (var i = 0; i < polygon.Length; i++)
                {
                    var p = polygon[i];
                    if (p == null || p.Length != 2 || !double.IsFinite(p[0]) || !double.IsFinite(p[1]))
                    {
                        error = "Each point must be an [x, y] pair.";
                        return null;
                    }
                    points[i] = new[] { Math.Round(Math.Clamp(p[0], 0, 1), 5), Math.Round(Math.Clamp(p[1], 0, 1), 5) };
                }
                tidy.Add(points);
            }
            return JsonSerializer.Serialize(new { style = StyleName(style.Value), polygons = tidy });
        }

        // Every mask that applies to a photo from this device taken at `taken`: the camera's own
        // mask, plus the mask of the viewpoint it was on when the photo was taken AND the one it's
        // on now. Both viewpoints because the photo's timestamp can be wrong (a board's clock
        // before its first sync) and assignment dates get corrected later - either way the photo
        // could end up shown at the current spot, so err on the side of masking.
        public static List<MaskSet> ForUpload(AppDbContext db, Device device, DateTime taken)
        {
            var masks = new List<MaskSet> { Parse(device.PrivacyMask) };
            var now = DateTime.UtcNow;
            var viewpointMasks = db.CameraAssignments
                .Where(a => a.DeviceId == device.Id
                    && ((a.StartTime <= taken && (a.EndTime == null || a.EndTime > taken))
                        || (a.StartTime <= now && (a.EndTime == null || a.EndTime > now))))
                .Select(a => a.Viewpoint.PrivacyMask)
                .ToList();
            masks.AddRange(viewpointMasks.Select(Parse));
            return masks.Where(m => m.Polygons.Count > 0).ToList();
        }

        // Hides the masked areas of a JPEG, returning the new JPEG - or null if it can't be decoded,
        // in which case the caller must not store the original. A JPEG cut short still decodes
        // (the missing part comes out black). An EXIF orientation is applied first, since that's
        // how a browser shows the photo and so how the mask was drawn; the output carries no EXIF.
        //
        // Where black and pixelated areas overlap, black wins - and black areas are painted before
        // the pixelation is sampled too, so a block straddling the edge of a black area doesn't
        // average in what's under it.
        public static byte[]? Apply(byte[] jpeg, IReadOnlyList<MaskSet> masks)
        {
            using var data = SKData.CreateCopy(jpeg);
            using var codec = SKCodec.Create(data);
            if (codec == null)
            {
                return null;
            }
            using var source = SKBitmap.Decode(codec);
            if (source == null)
            {
                return null;
            }

            var origin = codec.EncodedOrigin;
            var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
                or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            var width = swap ? source.Height : source.Width;
            var height = swap ? source.Width : source.Height;

            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            if (surface == null)
            {
                return null;
            }
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Black);
            canvas.Save();
            canvas.SetMatrix(OrientationMatrix(origin, source.Width, source.Height));
            canvas.DrawBitmap(source, 0, 0);
            canvas.Restore();

            // Areas are widened by this much all round, so anti-aliasing at the edge can't leave a
            // half-hidden fringe of pixels inside the line the user drew.
            var edge = Math.Max(2f, width / 640f);
            using var black = OutlinePath(masks.Where(m => m.Style == MaskStyle.Black), width, height, edge);
            using var pixelate = OutlinePath(masks.Where(m => m.Style == MaskStyle.Pixelate), width, height, edge);

            using var blackPaint = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Fill, IsAntialias = true };
            canvas.DrawPath(black, blackPaint);

            if (!pixelate.IsEmpty)
            {
                using var snapshot = surface.Snapshot();
                var blocksAcross = Math.Min(PixelateBlocksAcross, width);
                var blocksDown = Math.Max(1, (int)Math.Round(height * (double)blocksAcross / width));
                using var small = SKSurface.Create(new SKImageInfo(blocksAcross, blocksDown, SKColorType.Rgba8888, SKAlphaType.Opaque));
                if (small == null)
                {
                    return null;
                }
                // Mipmapped downscale: each block becomes the average of the pixels it covers.
                small.Canvas.DrawImage(snapshot, new SKRect(0, 0, blocksAcross, blocksDown),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                using var blocks = small.Snapshot();
                canvas.Save();
                // Not anti-aliased: an edge pixel is either a block or untouched, never a blend
                // with the original.
                canvas.ClipPath(pixelate, SKClipOperation.Intersect, antialias: false);
                canvas.DrawImage(blocks, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Nearest));
                canvas.Restore();
                canvas.DrawPath(black, blackPaint);
            }

            using var image = surface.Snapshot();
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
            return encoded?.ToArray();
        }

        // The masks' polygons in pixels, widened by `edge` all round.
        private static SKPath OutlinePath(IEnumerable<MaskSet> masks, int width, int height, float edge)
        {
            using var path = new SKPath { FillType = SKPathFillType.Winding };
            foreach (var polygon in masks.SelectMany(m => m.Polygons))
            {
                if (polygon.Length < 3)
                {
                    continue;
                }
                path.MoveTo((float)(polygon[0][0] * width), (float)(polygon[0][1] * height));
                for (var i = 1; i < polygon.Length; i++)
                {
                    path.LineTo((float)(polygon[i][0] * width), (float)(polygon[i][1] * height));
                }
                path.Close();
            }
            using var widen = new SKPaint
            {
                Style = SKPaintStyle.StrokeAndFill,
                StrokeWidth = edge,
                StrokeJoin = SKStrokeJoin.Round,
            };
            var outline = new SKPath();
            if (!path.IsEmpty)
            {
                widen.GetFillPath(path, outline);
            }
            return outline;
        }

        // Maps the stored pixels (w x h) to how the EXIF orientation says they're displayed.
        internal static SKMatrix OrientationMatrix(SKEncodedOrigin origin, int w, int h) => origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
    }
}
