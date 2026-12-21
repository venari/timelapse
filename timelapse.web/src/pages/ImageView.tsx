import { useParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';
import { ImagePlayer } from '@/components/ImagePlayer';
import { AdhocCaptureButton } from '@/components/AdhocCaptureButton';
import { SetupApButton } from '@/components/SetupApButton';
import { PlacementLine } from '@/components/PlacementLine';
import { LocationHistoryCard } from '@/components/LocationHistoryCard';
import { DeviceNav, TelemetryPreview } from '@/components/DeviceNav';
import { timelineSchedule } from '@/lib/siteUi';
import { Loader2 } from 'lucide-react';

// A camera's own feed - every image it has taken, whichever site it was on. For the camera's
// owner team (maintenance, bench testing); site users browse the site instead.
export function ImageView() {
  const { deviceId } = useParams<{ deviceId: string }>();

  const { data: device, isLoading, error } = useQuery({
    queryKey: ['device', deviceId],
    queryFn: () => api.getDevice(Number(deviceId)),
    enabled: !!deviceId,
  });

  if (isLoading) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <Loader2 className="h-8 w-8 animate-spin text-primary" />
      </div>
    );
  }

  if (error || !device) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <div className="text-center">
          <h2 className="text-2xl font-bold text-destructive mb-2">Error Loading Camera</h2>
          <p className="text-muted-foreground">{errorMessage(error)}</p>
        </div>
      </div>
    );
  }

  const { night, gapThresholdMs } = timelineSchedule(device);

  return (
    <div className="container mx-auto py-8 px-4">
      <div className="mb-6 flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="text-4xl font-bold mb-2">{device.name}</h1>
          <p className="text-muted-foreground">Camera feed - every image this camera has taken</p>
          <PlacementLine device={device} />
          <DeviceNav device={device} />
        </div>
        {/* A feed has no board to ask for a photo or a setup hotspot - see its feed page. */}
        {device.canManage && !device.retired && device.externalFeedId == null && (
          <div className="flex flex-col items-end gap-2">
            <AdhocCaptureButton
              deviceId={device.id}
              requestedAt={device.adhocCaptureRequestedAt}
              deliveredAt={device.adhocCaptureDeliveredAt}
            />
            <SetupApButton device={device} />
          </div>
        )}
      </div>

      {device.externalFeedId == null && (
        <div className="mb-6">
          <TelemetryPreview device={device} />
        </div>
      )}

      <ImagePlayer
        source={{ kind: 'device', id: device.id }}
        night={night}
        gapThresholdMs={gapThresholdMs}
        latestAt={device.latestImage?.timestamp}
      />

      <div className="mt-6">
        <LocationHistoryCard device={device} />
      </div>
    </div>
  );
}
