using SkiaSharp;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.Helpers
{
    // Storing a new photo for a device: burn in its privacy masks, upload it to blob storage and
    // add its Image row. Shared by camera uploads (ImageController) and external feeds
    // (ExternalFeedPoller), so masking can't be forgotten on either path.
    internal static class ImageIngest
    {
        // Adds the Image to the context (the caller saves) and returns it - or returns null if the
        // photo needed masking but couldn't be decoded, in which case nothing was stored: an
        // unmasked copy must never be kept. `content` is read once and not disposed.
        public static Image? Store(AppDbContext db, StorageHelper storage, ILogger logger, Device device,
            Stream content, string fileName, DateTime timestamp)
        {
            var image = new Image
            {
                DeviceId = device.Id,
                Timestamp = timestamp,
                ReceivedAt = DateTime.UtcNow,
            };

            var masks = PrivacyMask.ForUpload(db, device, image.Timestamp.ToUniversalTime());
            Stream upload = content;
            if (masks.Count > 0)
            {
                using var original = new MemoryStream();
                content.CopyTo(original);
                var masked = PrivacyMask.Apply(original.ToArray(), masks);
                if (masked == null)
                {
                    logger.LogWarning("Dropped image {FileName} from device {DeviceId}: it has a privacy mask but the photo couldn't be decoded ({Bytes} bytes)",
                        fileName, device.Id, original.Length);
                    return null;
                }
                upload = new MemoryStream(masked);
            }

            try
            {
                image.BlobUri = storage.Upload(device.Id + "_" + fileName, upload);
            }
            finally
            {
                if (!ReferenceEquals(upload, content))
                {
                    upload.Dispose();
                }
            }
            db.Images.Add(image);
            return image;
        }

        // A photo from somewhere other than our cameras, made ready to store: JPEG (what the rest
        // of the system - the image proxy, timelapse export - assumes), right way up. A JPEG
        // without an EXIF rotation passes through untouched; anything else is decoded and
        // re-encoded. Null if it isn't an image SkiaSharp can read.
        public static (byte[] Jpeg, int Width, int Height)? NormaliseToJpeg(byte[] bytes, int quality = 90)
        {
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec == null)
            {
                return null;
            }
            var origin = codec.EncodedOrigin;
            var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
                or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            var width = swap ? codec.Info.Height : codec.Info.Width;
            var height = swap ? codec.Info.Width : codec.Info.Height;
            if (codec.EncodedFormat == SKEncodedImageFormat.Jpeg && origin == SKEncodedOrigin.TopLeft)
            {
                return (bytes, width, height);
            }

            using var source = SKBitmap.Decode(codec);
            if (source == null)
            {
                return null;
            }
            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            if (surface == null)
            {
                return null;
            }
            // Transparent areas (PNG, WebP) come out white rather than black.
            surface.Canvas.Clear(SKColors.White);
            surface.Canvas.SetMatrix(PrivacyMask.OrientationMatrix(origin, source.Width, source.Height));
            surface.Canvas.DrawBitmap(source, 0, 0);
            using var snapshot = surface.Snapshot();
            using var encoded = snapshot.Encode(SKEncodedImageFormat.Jpeg, quality);
            return encoded == null ? null : (encoded.ToArray(), width, height);
        }

        // A smaller JPEG for previews (the feed page's "Test" button).
        public static byte[]? Thumbnail(byte[] jpeg, int maxWidth = 640, int quality = 75)
        {
            using var source = SKBitmap.Decode(jpeg);
            if (source == null)
            {
                return null;
            }
            if (source.Width <= maxWidth)
            {
                return jpeg;
            }
            var height = Math.Max(1, (int)Math.Round(source.Height * (double)maxWidth / source.Width));
            using var resized = source.Resize(new SKImageInfo(maxWidth, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            if (resized == null)
            {
                return null;
            }
            using var image = SKImage.FromBitmap(resized);
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality);
            return encoded?.ToArray();
        }
    }
}
