using timelapse.core.models;

namespace timelapse.api.Helpers
{
    // Log lines for an ad-hoc capture request's life (see Device.AdhocCaptureRequestId): made,
    // sent to the board, fulfilled or cancelled. All share the AdhocRequestId and DeviceId
    // properties, so one request can be followed in Grafana. Times are in seconds, as numbers, so
    // LogQL can unwrap them, e.g.
    //   {app="timelapse-api"} | json | RoundTripSeconds != "" | unwrap RoundTripSeconds
    public static class AdhocCaptureLog
    {
        // Call after bumping the request id. previousRequestedAt is the outstanding request this
        // one replaces, if any.
        public static void Requested(ILogger logger, Device device, string via, DateTime? previousRequestedAt)
        {
            if(previousRequestedAt != null){
                logger.LogInformation(
                    "Ad-hoc capture request {AdhocRequestId} for device {DeviceId} made via {RequestedVia}, replacing one outstanding for {OutstandingSeconds:F0}s",
                    device.AdhocCaptureRequestId, device.Id, via, Seconds(previousRequestedAt.Value, DateTime.UtcNow));
            } else {
                logger.LogInformation(
                    "Ad-hoc capture request {AdhocRequestId} for device {DeviceId} made via {RequestedVia}",
                    device.AdhocCaptureRequestId, device.Id, via);
            }
        }

        // Call before clearing AdhocCaptureRequestedAt.
        public static void Cancelled(ILogger logger, Device device, string via)
        {
            if(device.AdhocCaptureRequestedAt == null){
                return;
            }
            logger.LogInformation(
                "Ad-hoc capture request {AdhocRequestId} for device {DeviceId} cancelled via {RequestedVia} after {OutstandingSeconds:F0}s (delivered: {Delivered})",
                device.AdhocCaptureRequestId, device.Id, via,
                Seconds(device.AdhocCaptureRequestedAt.Value, DateTime.UtcNow), device.AdhocCaptureDeliveredAt != null);
        }

        // The request has just gone out to the board in a config-bearing response.
        public static void Delivered(ILogger logger, Device device, DateTime at)
        {
            logger.LogInformation(
                "Ad-hoc capture request {AdhocRequestId} sent to device {DeviceId} {DeliverySeconds:F1}s after it was made",
                device.AdhocCaptureRequestId, device.Id, Seconds(device.AdhocCaptureRequestedAt!.Value, at));
        }

        // An image upload carried the outstanding request's id. Call before clearing the request.
        // The capture/upload split relies on the board's clock (the image timestamp), so it can be
        // off - or negative - if the board's clock is; the round trip is all server time.
        public static void Fulfilled(ILogger logger, Device device, DateTime imageTimestamp)
        {
            var now = DateTime.UtcNow;
            var requestedAt = device.AdhocCaptureRequestedAt!.Value;
            double? delivery = device.AdhocCaptureDeliveredAt is DateTime d ? Seconds(requestedAt, d) : null;
            logger.LogInformation(
                "Ad-hoc capture request {AdhocRequestId} for device {DeviceId} fulfilled in {RoundTripSeconds:F1}s " +
                "(sent to board after {DeliverySeconds:F1}s, captured after {CaptureSeconds:F1}s, uploaded {UploadSeconds:F1}s after capture)",
                device.AdhocCaptureRequestId, device.Id, Seconds(requestedAt, now),
                delivery, Seconds(requestedAt, imageTimestamp), Seconds(imageTimestamp, now));
        }

        // An image upload carried a request id that isn't the outstanding one - a late upload for
        // a replaced or cancelled request, or one already fulfilled.
        public static void Stale(ILogger logger, Device device, int uploadedRequestId)
        {
            logger.LogInformation(
                "Device {DeviceId} uploaded an image for ad-hoc capture request {AdhocRequestId}, which is no longer outstanding (current {CurrentAdhocRequestId}, outstanding: {Outstanding})",
                device.Id, uploadedRequestId, device.AdhocCaptureRequestId, device.AdhocCaptureRequestedAt != null);
        }

        private static double Seconds(DateTime from, DateTime to) =>
            Math.Round((to.ToUniversalTime() - from.ToUniversalTime()).TotalSeconds, 1);
    }
}
