import { Link } from 'react-router-dom';
import { formatDistanceToNow } from 'date-fns';
import { Battery, Camera, Wrench } from 'lucide-react';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Badge } from '@/components/ui/badge';
import { LastSeen } from '@/components/DeviceCard';
import { getImageUrl } from '@/lib/imageUtils';
import type { Site, Viewpoint } from '@/types';
import { batteryColor, showViewpointNames } from '@/lib/siteUi';

function ViewpointTile({ site, viewpoint, labelled }: { site: Site; viewpoint: Viewpoint; labelled: boolean }) {
  const camera = viewpoint.currentCamera;
  const image = viewpoint.latestImage;
  const link = `/site/${site.id}${site.viewpoints.length > 1 ? `?viewpoint=${viewpoint.id}` : ''}`;
  return (
    <div className="space-y-1.5">
      {labelled && <p className="text-sm font-medium">{viewpoint.name}</p>}
      <Link to={link}>
        <div className="aspect-video bg-muted rounded-md overflow-hidden hover:opacity-80 transition-opacity flex items-center justify-center">
          {image ? (
            <img src={getImageUrl(image.id)} alt={`Latest from ${site.name}`} className="w-full h-full object-cover" />
          ) : (
            <p className="text-sm text-muted-foreground">No images yet</p>
          )}
        </div>
      </Link>
      {image && (
        <p className="text-xs text-muted-foreground">
          Latest image {formatDistanceToNow(new Date(image.timestamp), { addSuffix: true })}
        </p>
      )}
      {camera ? (
        <div className="space-y-0.5">
          <p className="text-xs flex items-center gap-1 text-muted-foreground">
            <Camera className="h-3 w-3" />
            {camera.name}
            {camera.batteryPercent != null && (
              <span className={`ml-2 flex items-center gap-0.5 font-medium ${batteryColor(camera.batteryPercent)}`}>
                <Battery className="h-3 w-3" />
                {Math.round(camera.batteryPercent)}%
              </span>
            )}
          </p>
          <LastSeen lastSeenAt={camera.lastSeenAt} />
        </div>
      ) : (
        <p className="text-xs flex items-center gap-1 text-amber-700 font-medium">
          <Wrench className="h-3 w-3" />
          No camera here at the moment
        </p>
      )}
    </div>
  );
}

export function SiteCard({ site, showTeam }: { site: Site; showTeam?: boolean }) {
  const labelled = !!showViewpointNames(site);
  return (
    <Card className="hover:shadow-lg transition-shadow">
      <CardHeader>
        <div className="flex justify-between items-start gap-2">
          <div>
            <CardTitle className="text-xl">
              <Link to={`/site/${site.id}`} className="hover:underline">
                {site.name}
              </Link>
            </CardTitle>
            <CardDescription>
              {[showTeam ? site.teamName : null, site.description !== site.name ? site.description : null].filter(Boolean).join(' · ')}
            </CardDescription>
          </div>
          {site.archived && <Badge variant="outline">Archived</Badge>}
        </div>
      </CardHeader>
      <CardContent>
        <div className={`grid gap-4 ${site.viewpoints.length > 1 ? 'grid-cols-1 md:grid-cols-2 xl:grid-cols-3' : 'grid-cols-1'}`}>
          {site.viewpoints.map((v) => (
            <ViewpointTile key={v.id} site={site} viewpoint={v} labelled={labelled} />
          ))}
        </div>
      </CardContent>
    </Card>
  );
}
