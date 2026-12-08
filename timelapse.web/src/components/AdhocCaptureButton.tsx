import { Aperture } from 'lucide-react';
import { api } from '@/api/client';
import { DeviceRequestButton } from '@/components/DeviceRequestButton';

const REFRESH_ON_DONE = ['telemetry'];
// Until the photo is in: check every 15 s for the camera collecting the request, then every 5 s
// for the upload, which follows within moments.
const POLL_MS = { waiting: 15 * 1000, delivered: 5 * 1000 };

interface AdhocCaptureButtonProps {
  deviceId: number;
  // Device.adhocCaptureRequestedAt - non-null while a request is outstanding.
  requestedAt?: string | null;
  // Device.adhocCaptureDeliveredAt.
  deliveredAt?: string | null;
  size?: 'sm' | 'default';
  // On the site page: ask through the viewpoint (allowed for the site's team, who may not manage
  // the camera itself), and refresh the site and its images.
  viewpoint?: { id: number; siteId: number };
}

// One-off "take a photo and upload it, with telemetry" request - see Device.AdhocCaptureRequestId
// in timelapse.core. The board picks it up at its next config check (or full sync), instead of
// the photo/sync intervals having to be turned down and back up.
export function AdhocCaptureButton({ deviceId, requestedAt, deliveredAt, size, viewpoint }: AdhocCaptureButtonProps) {
  return (
    <DeviceRequestButton
      deviceId={deviceId}
      requestedAt={requestedAt}
      deliveredAt={deliveredAt}
      size={size}
      label="Request photo now"
      icon={<Aperture className="h-4 w-4 mr-2" />}
      description="Ask the camera for one photo and a telemetry upload at its next config check or sync"
      pendingLabel="Photo requested"
      pendingDescription="the camera picks it up at its next config check or sync"
      deliveredLabel="photo due shortly"
      request={viewpoint ? () => api.requestViewpointPhoto(viewpoint.id) : api.requestAdhocCapture}
      cancel={viewpoint ? () => api.cancelViewpointPhoto(viewpoint.id) : api.cancelAdhocCapture}
      refreshOnDone={REFRESH_ON_DONE}
      pollMs={POLL_MS}
      // On the site page the request shows on the site itself, so only that is polled - not the
      // device lists the page also has open (the camera assignment panels).
      pollKeys={viewpoint ? [['site', viewpoint.siteId]] : undefined}
      // Once the request clears (the photo is uploaded), the image player shows it straight away
      // rather than at its next 30 s refresh.
      extraRefresh={viewpoint ? [['images', 'viewpoint', viewpoint.id]] : [['images', 'device', deviceId]]}
    />
  );
}
