import { Wifi } from 'lucide-react';
import { formatDistanceToNow } from 'date-fns';
import { api } from '@/api/client';
import { DeviceRequestButton } from '@/components/DeviceRequestButton';
import type { Device } from '@/types';

interface SetupApButtonProps {
  device: Pick<Device, 'id' | 'setupApRequestedAt' | 'setupApDeliveredAt' | 'setupApLastResult' | 'setupApLastResultAt'>;
  size?: 'sm' | 'default';
}

// Remote setup-AP window - see Device.SetupApRequestId in timelapse.core. The board opens its
// setup hotspot and page (10 minutes, or until closed from the page) on the wake after it picks
// the request up, so an installer on site can re-point it without opening the housing.
export function SetupApButton({ device, size }: SetupApButtonProps) {
  const note = device.setupApLastResult && device.setupApLastResultAt && (
    <span
      className="text-xs text-muted-foreground"
      title={`Reported ${new Date(device.setupApLastResultAt).toLocaleString()}, when the window closed`}
    >
      Last: {device.setupApLastResult.toLowerCase()},{' '}
      {formatDistanceToNow(new Date(device.setupApLastResultAt), { addSuffix: true })}
    </span>
  );
  return (
    <DeviceRequestButton
      deviceId={device.id}
      requestedAt={device.setupApRequestedAt}
      deliveredAt={device.setupApDeliveredAt}
      deliveredLabel="hotspot opens about a minute after"
      size={size}
      label="Open setup hotspot"
      icon={<Wifi className="h-4 w-4 mr-2" />}
      description="Ask the camera to open its setup hotspot and page for 10 minutes, so an installer on site can re-point it"
      pendingLabel="Setup hotspot requested"
      // The board can only confirm once the window has closed - it runs before that wake's uplink.
      pendingDescription="the camera picks it up at its next config check or sync and opens the hotspot about a minute later. It only confirms here once the hotspot has closed again (up to 10 minutes), so this keeps showing while the hotspot is open"
      confirmMessage={
        "Open this camera's setup hotspot?\n\nAt its next wake after picking this up, the camera turns on its " +
        'setup WiFi network and page for 10 minutes (or until the installer closes it). That uses extra ' +
        'battery, and photos and uploads wait until it closes.'
      }
      note={note}
      request={api.requestSetupAp}
      cancel={api.cancelSetupAp}
    />
  );
}
