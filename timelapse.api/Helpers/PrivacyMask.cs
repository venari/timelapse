using System.Text.Json;
using SkiaSharp;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.Helpers
{
    // Privacy masks: polygons painted out of a camera's photos before they're stored (see
    // Device.PrivacyMask and Viewpoint.PrivacyMask). Done here at upload rather than on the camera:
    // an ESP32 would have to decode a 2560x1920 JPEG (~10 MB as pixels, more than its PSRAM) and
    // re-encode it on battery, and the Pi cameras would need a second implementation. Burnt in, so
    // the unmasked photo is never stored - which also means a mask edit only affects later photos.
    //
    // Polygons are kept as fractions of the image width/height, [[[x,y],...],...], so a mask
    // survives a change of capture resolution.
    public static class PrivacyMask
    {
        public const int MaxPolygons = 50;
        public const int MaxPoints = 100;
        private const int JpegQuality = 90;

        public static List<double[][]> Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new();
            }
            try
            {
                return JsonSerializer.Deserialize<List<double[][]>>(json) ?? new();
            }
            catch (JsonException)
            {
                return new();
            }
        }

        // Checks and tidies polygons from the editor. Returns the JSON to store (null for no
        // mask), or sets error.
        public static string? Normalise(List<double[][]>? polygons, out string? error)
        {
            error = null;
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
            return JsonSerializer.Serialize(tidy);
        }

        // Every polygon that applies to a photo from this device taken at `taken`: the camera's own
        // mask, plus the mask of the viewpoint it was on when the photo was taken AND the one it's
        // on now. Both viewpoints because the photo's timestamp can be wrong (a board's clock
        // before its first sync) and assignment dates get corrected later - either way the photo
        // could end up shown at the current spot, so err on the side of masking.
        public static List<double[][]> ForUpload(AppDbContext db, Device device, DateTime taken)
        {
            var polygons = Parse(device.PrivacyMask);
            var now = DateTime.UtcNow;
            var viewpointMasks = db.CameraAssignments
                .Where(a => a.DeviceId == device.Id
                    && ((a.StartTime <= taken && (a.EndTime == null || a.EndTime > taken))
                        || (a.StartTime <= now && (a.EndTime == null || a.EndTime > now))))
                .Select(a => a.Viewpoint.PrivacyMask)
                .ToList();
            foreach (var mask in viewpointMasks)
            {
                polygons.AddRange(Parse(mask));
            }
            return polygons;
        }

        // Paints the polygons out of a JPEG, returning the new JPEG - or null if it can't be decoded,
        // in which case the caller must not store the original. A JPEG cut short still decodes
        // (the missing part comes out black). An EXIF orientation is applied first, since that's how
        // a browser shows the photo and so how the mask was drawn; the output carries no EXIF.
        public static byte[]? Apply(byte[] jpeg, IReadOnlyList<double[][]> polygons)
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

            using var path = new SKPath { FillType = SKPathFillType.Winding };
            foreach (var polygon in polygons)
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
            // Stroked as well as filled, so anti-aliasing at the edge can't leave a half-masked
            // fringe of pixels inside the line the user drew.
            using var paint = new SKPaint
            {
                Color = SKColors.Black,
                Style = SKPaintStyle.StrokeAndFill,
                StrokeWidth = Math.Max(2f, width / 640f),
                StrokeJoin = SKStrokeJoin.Round,
                IsAntialias = true,
            };
            canvas.DrawPath(path, paint);

            using var image = surface.Snapshot();
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
            return encoded?.ToArray();
        }

        // Maps the stored pixels (w x h) to how the EXIF orientation says they're displayed.
        private static SKMatrix OrientationMatrix(SKEncodedOrigin origin, int w, int h) => origin switch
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
