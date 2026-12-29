import { useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { format, formatDistanceToNow } from 'date-fns';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Button } from '@/components/ui/button';
import { Badge } from '@/components/ui/badge';
import { Tabs, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { ImagePlayer } from '@/components/ImagePlayer';
import { SiteForm } from '@/components/SiteForm';
import { ViewpointForm } from '@/components/ViewpointForm';
import { CameraAssignPanel } from '@/components/CameraAssignPanel';
import { AssignmentHistory } from '@/components/AssignmentHistory';
import { LastSeen } from '@/components/DeviceCard';
import { AdhocCaptureButton } from '@/components/AdhocCaptureButton';
import { DeviceClaimCard } from '@/components/DeviceClaimCard';
import { PrivacyMaskEditor } from '@/components/PrivacyMaskEditor';
import { batteryColor, showViewpointNames, timelineSchedule } from '@/lib/siteUi';
import type { TimelineMarker } from '@/components/ImageTimeline';
import { Battery, Camera, EyeOff, Loader2, Pencil, Plus, Trash2, Wrench } from 'lucide-react';
import type { Site, Viewpoint } from '@/types';

// A site: one tab per viewpoint (hidden for a single-camera site), each showing its imagery
// across camera swaps, its camera history, and - for team admins - the controls to swap cameras
// and correct the history.
export function SiteView() {
  const { siteId } = useParams<{ siteId: string }>();
  const [searchParams, setSearchParams] = useSearchParams();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const [editingSite, setEditingSite] = useState(false);
  const [addingViewpoint, setAddingViewpoint] = useState(false);

  const { data: site, isLoading, error } = useQuery({
    queryKey: ['site', Number(siteId)],
    queryFn: () => api.getSite(Number(siteId)),
    enabled: !!siteId,
    refetchInterval: 60000,
  });

  const { data: events } = useQuery({
    queryKey: ['events', 'site', Number(siteId)],
    queryFn: () => api.getEvents(3650, Number(siteId)),
    enabled: !!siteId,
  });

  const deleteSite = useMutation({
    mutationFn: () => api.deleteSite(Number(siteId)),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['sites'] });
      navigate('/dashboard');
    },
  });

  if (isLoading) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <Loader2 className="h-8 w-8 animate-spin text-primary" />
      </div>
    );
  }

  if (error || !site) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <div className="text-center">
          <h2 className="text-2xl font-bold text-destructive mb-2">Error Loading Site</h2>
          <p className="text-muted-foreground">{errorMessage(error)}</p>
        </div>
      </div>
    );
  }

  const viewpoints = site.viewpoints.filter((v) => !v.archived);
  const requested = Number(searchParams.get('viewpoint'));
  const viewpoint = viewpoints.find((v) => v.id === requested) ?? viewpoints[0];
  const tabbed = !!showViewpointNames(site) && viewpoints.length > 0;
  const refresh = () => queryClient.invalidateQueries({ queryKey: ['site', site.id] });

  return (
    <div className="container mx-auto py-8 px-4 space-y-6">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div>
          <p className="text-sm text-muted-foreground">
            {site.teamName}
            {site.projectName && <> · {site.projectName}</>}
          </p>
          <h1 className="text-4xl font-bold mb-1 flex items-center gap-3">
            {site.name}
            {site.archived && <Badge variant="outline">Archived</Badge>}
          </h1>
          {site.description && site.description !== site.name && <p className="text-muted-foreground">{site.description}</p>}
        </div>
        {site.canManage && !editingSite && (
          <div className="flex gap-2">
            <Button variant="outline" onClick={() => setEditingSite(true)}>
              <Pencil className="h-4 w-4 mr-2" />
              Edit site
            </Button>
            <Button variant="outline" onClick={() => setAddingViewpoint(true)}>
              <Plus className="h-4 w-4 mr-2" />
              Add viewpoint
            </Button>
          </div>
        )}
      </div>

      {editingSite && (
        <Card>
          <CardHeader>
            <CardTitle>Edit site</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <SiteForm site={site} onDone={() => setEditingSite(false)} onCancel={() => setEditingSite(false)} />
            <div className="border-t pt-4">
              <Button
                variant="ghost"
                className="text-destructive"
                disabled={deleteSite.isPending}
                onClick={() => window.confirm(`Delete ${site.name}?`) && deleteSite.mutate()}
              >
                <Trash2 className="h-4 w-4 mr-2" />
                Delete site
              </Button>
              <p className="text-xs text-muted-foreground">
                Only possible once no camera has ever been here and it has no events - e.g. after moving its camera
                history to another site. Otherwise archive it.
              </p>
              {deleteSite.isError && <p className="text-sm text-destructive">{errorMessage(deleteSite.error)}</p>}
            </div>
          </CardContent>
        </Card>
      )}

      {addingViewpoint && (
        <Card>
          <CardHeader>
            <CardTitle>Add viewpoint</CardTitle>
          </CardHeader>
          <CardContent>
            <p className="text-sm text-muted-foreground mb-4">
              A viewpoint is one camera position on the site, e.g. "North end". Each has its own camera and image stream.
            </p>
            <ViewpointForm site={site} onDone={() => setAddingViewpoint(false)} onCancel={() => setAddingViewpoint(false)} />
          </CardContent>
        </Card>
      )}

      {tabbed && (
        <Tabs value={String(viewpoint.id)} onValueChange={(v) => setSearchParams({ viewpoint: v })}>
          <TabsList>
            {viewpoints.map((v) => (
              <TabsTrigger key={v.id} value={String(v.id)}>
                {v.name}
              </TabsTrigger>
            ))}
          </TabsList>
        </Tabs>
      )}

      {viewpoint ? (
        <ViewpointSection key={viewpoint.id} site={site} viewpoint={viewpoint} onChanged={refresh} />
      ) : (
        <p className="text-muted-foreground">This site has no viewpoints.</p>
      )}

      <Card>
        <CardHeader>
          <CardTitle>Events at this site</CardTitle>
        </CardHeader>
        <CardContent>
          {events && events.length > 0 ? (
            <ul className="divide-y">
              {events.map((e) => (
                <li key={e.id} className="py-2">
                  <Link to={`/event/${e.id}`} className="hover:underline font-medium">
                    {e.eventTypes.map((t) => t.name).join(', ') || 'Event'}
                  </Link>
                  {tabbed && e.viewpoint && <span className="text-muted-foreground"> · {e.viewpoint.name}</span>}
                  <span className="text-sm text-muted-foreground"> · {format(new Date(e.startTime), 'PPp')}</span>
                  {e.description && <p className="text-sm text-muted-foreground truncate">{e.description}</p>}
                </li>
              ))}
            </ul>
          ) : (
            <p className="text-sm text-muted-foreground">No events recorded here.</p>
          )}
        </CardContent>
      </Card>
    </div>
  );
}

function ViewpointSection({ site, viewpoint, onChanged }: { site: Site; viewpoint: Viewpoint; onChanged: () => void }) {
  const [editing, setEditing] = useState(false);
  const [masking, setMasking] = useState(false);
  const camera = viewpoint.currentCamera;
  const assignments = viewpoint.assignments ?? [];

  // The camera's schedule, so the timeline knows what counts as a gap. A site user may not be
  // able to see the camera itself (e.g. leased in), so this is optional.
  const { data: device } = useQuery({
    queryKey: ['device', camera?.deviceId],
    queryFn: () => api.getDevice(camera!.deviceId),
    enabled: !!camera,
    retry: false,
  });
  const schedule = device ? timelineSchedule(device) : undefined;

  // Swaps on the timeline: each camera after the first going in, and a camera coming off with
  // nothing replacing it.
  const ordered = [...assignments].sort((a, b) => a.startTime.localeCompare(b.startTime));
  const markers: TimelineMarker[] = [];
  ordered.forEach((a, i) => {
    const prev = ordered[i - 1];
    if (prev) {
      const contiguous = prev.endTime === a.startTime;
      markers.push({
        time: new Date(a.startTime).getTime(),
        label: contiguous ? `${prev.deviceName} → ${a.deviceName}` : `${a.deviceName} installed`,
      });
    }
    const next = ordered[i + 1];
    if (a.endTime && (!next || next.startTime !== a.endTime)) {
      markers.push({ time: new Date(a.endTime).getTime(), label: `${a.deviceName} removed` });
    }
  });
  const names = new Map(assignments.map((a) => [a.deviceId, a.deviceName]));

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        {camera ? (
          <div className="space-y-0.5">
            <p className="text-sm flex items-center gap-2">
              <Camera className="h-4 w-4" />
              <span className="font-medium">{camera.name}</span>
              <span className="text-muted-foreground">
                here since {format(new Date(camera.since), 'PP')} ({formatDistanceToNow(new Date(camera.since))})
              </span>
              {camera.batteryPercent != null && (
                <span className={`flex items-center gap-1 font-medium ${batteryColor(camera.batteryPercent)}`}>
                  <Battery className="h-4 w-4" />
                  {Math.round(camera.batteryPercent)}%
                </span>
              )}
            </p>
            <LastSeen lastSeenAt={camera.lastSeenAt} />
          </div>
        ) : (
          <p className="text-sm flex items-center gap-2 text-amber-700 font-medium">
            <Wrench className="h-4 w-4" />
            No camera here at the moment
          </p>
        )}
        <div className="flex flex-wrap items-center gap-2">
          {camera?.canRequestPhoto && (
            <AdhocCaptureButton
              deviceId={camera.deviceId}
              requestedAt={camera.adhocCaptureRequestedAt}
              deliveredAt={camera.adhocCaptureDeliveredAt}
              viewpoint={{ id: viewpoint.id, siteId: site.id }}
            />
          )}
          {site.canManage && !editing && (
            <Button variant="ghost" size="sm" onClick={() => setEditing(true)}>
              <Pencil className="h-4 w-4 mr-2" />
              {showViewpointNames(site) ? 'Edit viewpoint' : 'Camera position'}
            </Button>
          )}
          {site.canManage && (
            <Button variant="ghost" size="sm" onClick={() => setMasking(!masking)}>
              <EyeOff className="h-4 w-4 mr-2" />
              {masking ? 'Hide privacy mask' : 'Privacy mask'}
            </Button>
          )}
        </div>
      </div>

      {editing && (
        <Card>
          <CardHeader>
            <CardTitle>Edit viewpoint</CardTitle>
          </CardHeader>
          <CardContent>
            <ViewpointForm site={site} viewpoint={viewpoint} onDone={() => setEditing(false)} onCancel={() => setEditing(false)} />
          </CardContent>
        </Card>
      )}

      {masking && (
        <PrivacyMaskEditor
          description="Areas to hide in every photo taken from this spot, whichever camera is here - e.g. a neighbour's windows or yard."
          queryKey={['privacyMask', 'viewpoint', viewpoint.id]}
          load={() => api.getViewpointPrivacyMask(viewpoint.id)}
          save={(polygons, style) => api.setViewpointPrivacyMask(viewpoint.id, polygons, style)}
        />
      )}

      <ImagePlayer
        source={{ kind: 'viewpoint', id: viewpoint.id }}
        markers={markers}
        cameraName={assignments.length > 1 ? (id) => names.get(id) : undefined}
        latestAt={viewpoint.latestImage?.timestamp}
        night={schedule?.night}
        gapThresholdMs={schedule?.gapThresholdMs}
      />

      {site.canManage && (
        <Card>
          <CardHeader>
            <CardTitle>{camera ? 'Swap or remove camera' : 'Put a camera here'}</CardTitle>
          </CardHeader>
          <CardContent className="space-y-6">
            <CameraAssignPanel viewpoint={viewpoint} onChanged={onChanged} />
            <div className="border-t pt-4">
              <DeviceClaimCard
                embedded
                teamId={site.teamId}
                viewpointId={viewpoint.id}
                title="Or add a new camera here"
                description={
                  camera
                    ? `A camera that isn't on EnviroEyes yet (or one your team owns). It replaces ${camera.name}, which goes to maintenance.`
                    : "A camera that isn't on EnviroEyes yet (or one your team owns) - it goes straight onto this spot."
                }
              />
            </div>
          </CardContent>
        </Card>
      )}

      <Card>
        <CardHeader>
          <CardTitle>Camera history</CardTitle>
        </CardHeader>
        <CardContent>
          <AssignmentHistory assignments={assignments} canManage={site.canManage} onChanged={onChanged} />
        </CardContent>
      </Card>
    </div>
  );
}
