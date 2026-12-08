import { Link } from 'react-router-dom';
import { Archive, MapPin, Wrench } from 'lucide-react';
import { formatDistanceToNow } from 'date-fns';
import type { Device } from '@/types';

// Where a camera is: on a site (linked), on a site the user can't see (leased out), retired, or in
// maintenance (not on any site - its images show only on its own camera page).
export function PlacementLine({ device }: { device: Device }) {
  const current = device.currentAssignment;
  if (current) {
    return (
      <p className="text-xs flex items-center gap-1 text-muted-foreground">
        <MapPin className="h-3 w-3" />
        {current.siteId != null ? (
          <>
            On{' '}
            <Link to={`/site/${current.siteId}`} className="text-primary hover:underline">
              {current.siteName}
            </Link>
            {current.viewpointName && current.viewpointName !== 'Main' && <> · {current.viewpointName}</>}
          </>
        ) : (
          <>On another team's site</>
        )}
        <span>since {formatDistanceToNow(new Date(current.startTime), { addSuffix: true })}</span>
      </p>
    );
  }

  const last = device.lastAssignment;
  const lastSite = last && (
    <span className="font-normal text-muted-foreground">
      {' '}
      - off {last.siteName ?? "another team's site"} {formatDistanceToNow(new Date(last.endTime!), { addSuffix: true })}
      {last.endReason && ` (${last.endReason})`}
    </span>
  );
  if (device.retired) {
    return (
      <p className="text-xs flex items-center gap-1 text-muted-foreground font-medium">
        <Archive className="h-3 w-3" />
        Retired
        {lastSite}
      </p>
    );
  }
  return (
    <p className="text-xs flex items-center gap-1 text-amber-700 font-medium">
      <Wrench className="h-3 w-3" />
      In maintenance
      {lastSite}
    </p>
  );
}
