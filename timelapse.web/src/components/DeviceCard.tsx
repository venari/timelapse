import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Badge } from '@/components/ui/badge';
import { Battery, Thermometer, HardDrive, Camera, Pencil, ScrollText, Radio } from 'lucide-react';
import type { Device } from '@/types';
import { formatDistanceToNow } from 'date-fns';
import { Link } from 'react-router-dom';
import { getImageUrl } from '@/lib/imageUtils';
import { AdhocCaptureButton } from './AdhocCaptureButton';
import { SetupApButton } from './SetupApButton';
import { PlacementLine } from './PlacementLine';

interface DeviceCardProps {
  device: Device;
}

// Over this long since the board last reached the server, "last seen" is shown as a warning.
const LAST_SEEN_WARN_MS = 60 * 60 * 1000;

// Heartbeat - see Device.lastSeenAt.
export function LastSeen({ lastSeenAt }: { lastSeenAt?: string | null }) {
  if (!lastSeenAt) {
    return <p className="text-xs text-muted-foreground">Last seen: not yet recorded</p>;
  }
  const seen = new Date(lastSeenAt);
  const stale = Date.now() - seen.getTime() > LAST_SEEN_WARN_MS;
  return (
    <p
      className={`text-xs flex items-center gap-1 ${stale ? 'text-amber-600 font-medium' : 'text-muted-foreground'}`}
      title={seen.toLocaleString()}
    >
      <Radio className="h-3 w-3" />
      Last seen {formatDistanceToNow(seen, { addSuffix: true })}
    </p>
  );
}

export function DeviceCard({ device }: DeviceCardProps) {
  const telemetry = device.latestTelemetry;
  const image = device.latestImage;

  const getBatteryColor = (percent: number) => {
    if (percent > 60) return 'text-green-600';
    if (percent > 30) return 'text-yellow-600';
    return 'text-red-600';
  };

  const getStatusBadges = () => {
    const badges = [];
    if (device.supportMode) badges.push({ label: 'Support Mode', variant: 'destructive' as const });
    if (device.monitoringMode) badges.push({ label: 'Monitoring', variant: 'default' as const });
    if (device.service) badges.push({ label: 'Service', variant: 'secondary' as const });
    if (device.hibernateMode) badges.push({ label: 'Hibernate', variant: 'outline' as const });
    if (device.powerOff) badges.push({ label: 'Power Off', variant: 'destructive' as const });
    if (device.retired) badges.push({ label: 'Retired', variant: 'outline' as const });
    return badges;
  };

  return (
    <Card className="hover:shadow-lg transition-shadow">
      <CardHeader>
        <div className="flex justify-between items-start">
          <div>
            <CardTitle className="text-xl">
              <Link to={`/device/${device.id}`} className="hover:underline">
                {device.name}
              </Link>
            </CardTitle>
            <CardDescription>{device.serialNumber}</CardDescription>
            <LastSeen lastSeenAt={device.lastSeenAt} />
            <PlacementLine device={device} />
            {device.canManage && (
              <div className="mt-2 flex flex-col items-start gap-2">
                <AdhocCaptureButton
                  deviceId={device.id}
                  requestedAt={device.adhocCaptureRequestedAt}
                  deliveredAt={device.adhocCaptureDeliveredAt}
                />
                <SetupApButton device={device} />
              </div>
            )}
          </div>
          <div className="flex items-start gap-2">
            <div className="flex gap-2 flex-wrap justify-end">
              {getStatusBadges().map((badge) => (
                <Badge key={badge.label} variant={badge.variant}>
                  {badge.label}
                </Badge>
              ))}
            </div>
            {device.canManage && (
              <Link
                to={`/device/${device.id}/edit`}
                className="text-muted-foreground hover:text-foreground"
                aria-label="Edit device"
              >
                <Pencil className="h-4 w-4" />
              </Link>
            )}
          </div>
        </div>
      </CardHeader>
      <CardContent>
        <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
          {/* Latest Image */}
          <div className="space-y-2">
            <h4 className="text-sm font-semibold flex items-center gap-2">
              <Camera className="h-4 w-4" />
              Latest Image
            </h4>
            {image ? (
              <Link to={`/image-view/${device.id}`}>
                <div className="aspect-video bg-muted rounded-md overflow-hidden cursor-pointer hover:opacity-80 transition-opacity">
                  <img
                    src={getImageUrl(image.id)}
                    alt={`Latest from ${device.name}`}
                    className="w-full h-full object-cover"
                  />
                </div>
                <p className="text-xs text-muted-foreground mt-1">
                  {formatDistanceToNow(new Date(image.timestamp), { addSuffix: true })}
                </p>
              </Link>
            ) : (
              <div className="aspect-video bg-muted rounded-md flex items-center justify-center">
                <p className="text-sm text-muted-foreground">No image available</p>
              </div>
            )}
          </div>

          {/* Telemetry */}
          <div className="space-y-3">
            <h4 className="text-sm font-semibold">Current Status</h4>
            {telemetry ? (
              <div className="space-y-2">
                <div className="flex items-center justify-between">
                  <div className="flex items-center gap-2">
                    <Battery className={`h-4 w-4 ${getBatteryColor(telemetry.batteryPercent)}`} />
                    <span className="text-sm">Battery</span>
                  </div>
                  <span className={`text-sm font-semibold ${getBatteryColor(telemetry.batteryPercent)}`}>
                    {telemetry.batteryPercent.toFixed(1)}%
                  </span>
                </div>

                <div className="flex items-center justify-between">
                  <div className="flex items-center gap-2">
                    <Thermometer className="h-4 w-4 text-blue-600" />
                    <span className="text-sm">Temperature</span>
                  </div>
                  <span className="text-sm font-semibold">{telemetry.temperatureC.toFixed(1)}°C</span>
                </div>

                {telemetry.diskSpaceFree != null && (
                  <div className="flex items-center justify-between">
                    <div className="flex items-center gap-2">
                      <HardDrive className="h-4 w-4 text-purple-600" />
                      <span className="text-sm">Disk Space</span>
                    </div>
                    <span className="text-sm font-semibold">
                      {telemetry.diskSpaceFree.toFixed(1)} GB
                    </span>
                  </div>
                )}

                <p className="text-xs text-muted-foreground pt-2">
                  Updated {formatDistanceToNow(new Date(telemetry.timestamp), { addSuffix: true })}
                </p>

                <div className="flex items-center gap-4">
                  <Link
                    to={`/telemetry/${device.id}`}
                    className="text-sm text-primary hover:underline inline-block"
                  >
                    View detailed charts →
                  </Link>
                  <Link
                    to={`/logs/${device.id}`}
                    className="text-sm text-primary hover:underline inline-flex items-center gap-1"
                  >
                    <ScrollText className="h-3.5 w-3.5" />
                    Logs
                  </Link>
                </div>
              </div>
            ) : (
              <p className="text-sm text-muted-foreground">No telemetry available</p>
            )}
          </div>
        </div>
      </CardContent>
    </Card>
  );
}
