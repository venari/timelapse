import { Link, NavLink } from 'react-router-dom';
import { formatDistanceToNow } from 'date-fns';
import { Battery, HardDrive, Image as ImageIcon, LineChart, Pencil, Rss, ScrollText, Thermometer } from 'lucide-react';
import { ImageThumb } from '@/components/ImageThumb';
import { batteryColor } from '@/lib/siteUi';
import type { Device } from '@/types';

// Links between a camera's own pages - photos, telemetry, logs and (for its owner team's admins)
// settings - shown under the page title on each, so none is a dead end.
export function DeviceNav({ device }: { device: Device }) {
  // An external feed has no board, so no telemetry or logs - its feed page instead.
  const isFeed = device.externalFeedId != null;
  const items = [
    { to: `/device/${device.id}`, label: 'Photos', icon: ImageIcon },
    ...(isFeed
      ? [{ to: `/team/${device.ownerTeamId}/feeds/${device.externalFeedId}`, label: 'Feed', icon: Rss }]
      : [
          { to: `/telemetry/${device.id}`, label: 'Telemetry', icon: LineChart },
          { to: `/logs/${device.id}`, label: 'Logs', icon: ScrollText },
        ]),
    ...(device.canManage ? [{ to: `/device/${device.id}/edit`, label: 'Edit camera', icon: Pencil }] : []),
  ];
  return (
    <nav aria-label="Camera pages" className="mt-3 inline-flex flex-wrap gap-1 rounded-md border p-1">
      {items.map(({ to, label, icon: Icon }) => (
        <NavLink
          key={to}
          to={to}
          end
          className={({ isActive }) =>
            `inline-flex items-center gap-1.5 rounded px-3 py-1.5 text-sm transition-colors ${
              isActive ? 'bg-primary text-primary-foreground' : 'text-muted-foreground hover:bg-muted hover:text-foreground'
            }`
          }
        >
          <Icon className="h-4 w-4" />
          {label}
        </NavLink>
      ))}
    </nav>
  );
}

// The camera's latest telemetry in one line, for its photos page.
export function TelemetryPreview({ device }: { device: Device }) {
  const telemetry = device.latestTelemetry;
  return (
    <div className="flex flex-wrap items-center gap-x-5 gap-y-2 rounded-md border px-4 py-3 text-sm">
      {telemetry ? (
        <>
          <span className={`flex items-center gap-1.5 font-medium ${batteryColor(telemetry.batteryPercent)}`}>
            <Battery className="h-4 w-4" />
            {telemetry.batteryPercent.toFixed(1)}%
          </span>
          <span className="flex items-center gap-1.5">
            <Thermometer className="h-4 w-4 text-blue-600" />
            {telemetry.temperatureC.toFixed(1)}°C
          </span>
          {telemetry.diskSpaceFree != null && (
            <span className="flex items-center gap-1.5">
              <HardDrive className="h-4 w-4 text-purple-600" />
              {telemetry.diskSpaceFree.toFixed(1)} GB free
            </span>
          )}
          <span className="text-muted-foreground">
            updated {formatDistanceToNow(new Date(telemetry.timestamp), { addSuffix: true })}
          </span>
        </>
      ) : (
        <span className="text-muted-foreground">No telemetry yet</span>
      )}
      <Link to={`/telemetry/${device.id}`} className="ml-auto text-primary hover:underline">
        Telemetry charts →
      </Link>
    </div>
  );
}

// The camera's latest photo as a thumbnail, for its telemetry page.
export function LatestPhotoPreview({ device }: { device: Device }) {
  const image = device.latestImage;
  return (
    <Link
      to={`/device/${device.id}`}
      className="group block w-56 overflow-hidden rounded-md border hover:border-primary"
      aria-label="Latest photo - open the camera's photos"
    >
      <div className="aspect-[4/3] bg-muted">
        {image ? (
          <ImageThumb imageId={image.id} alt="Latest photo" />
        ) : (
          <div className="flex h-full items-center justify-center text-sm text-muted-foreground">No photos yet</div>
        )}
      </div>
      <div className="flex items-end justify-between gap-2 px-2 py-1.5 text-xs">
        <span className="text-muted-foreground">
          Latest photo
          {image && <span className="block">{formatDistanceToNow(new Date(image.timestamp), { addSuffix: true })}</span>}
        </span>
        <span className="whitespace-nowrap text-primary group-hover:underline">Photos →</span>
      </div>
    </Link>
  );
}
