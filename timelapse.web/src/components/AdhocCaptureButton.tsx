import { Aperture } from 'lucide-react';
import { api } from '@/api/client';
import { DeviceRequestButton } from '@/components/DeviceRequestButton';

const REFRESH_ON_DONE = ['images', 'telemetry'];

interface AdhocCaptureButtonProps {
  deviceId: number;
  // Device.adhocCaptureRequestedAt - non-null while a request is outstanding.
  requestedAt?: string | null;
  // Device.adhocCaptureDeliveredAt.
  deliveredAt?: string | null;
  size?: 'sm' | 'default';
}

// One-off "take a photo and upload it, with telemetry" request - see Device.AdhocCaptureRequestId
// in timelapse.core. The board picks it up at its next config check (or full sync), instead of
// the photo/sync intervals having to be turned down and back up.
export function AdhocCaptureButton({ deviceId, requestedAt, deliveredAt, size }: AdhocCaptureButtonProps) {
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
      request={api.requestAdhocCapture}
      cancel={api.cancelAdhocCapture}
      refreshOnDone={REFRESH_ON_DONE}
    />
  );
}
