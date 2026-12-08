import { useMemo, useState } from 'react';
import { format } from 'date-fns';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Loader2, LocateFixed, Trash2 } from 'lucide-react';
import { ViewpointMap, type MapPoint, type MapViewpoint } from '@/components/ViewpointMap';
import type { Site, Viewpoint, ViewpointRequest } from '@/types';

const num = (v: string) => (v.trim() === '' ? null : Number(v));
// For the map: a usable number or nothing.
const finite = (v: string) => {
  const n = num(v);
  return n != null && Number.isFinite(n) ? n : null;
};
const str = (v: number | null | undefined) => (v == null ? '' : String(v));

interface Props {
  site: Site;
  /** Editing; omit to add a viewpoint to the site. */
  viewpoint?: Viewpoint;
  onDone: () => void;
  onCancel: () => void;
}

// One camera position on a site, e.g. "North end", with where it is and which way it looks.
export function ViewpointForm({ site, viewpoint, onDone, onCancel }: Props) {
  const siteId = site.id;
  const queryClient = useQueryClient();
  const [name, setName] = useState(viewpoint?.name ?? '');
  const [description, setDescription] = useState(viewpoint?.description ?? '');
  const [sortOrder, setSortOrder] = useState(str(viewpoint?.sortOrder ?? 0));
  const [latitude, setLatitude] = useState(str(viewpoint?.latitude));
  const [longitude, setLongitude] = useState(str(viewpoint?.longitude));
  const [heading, setHeading] = useState(str(viewpoint?.heading));
  const [pitch, setPitch] = useState(str(viewpoint?.pitch));
  const [heightMM, setHeightMM] = useState(str(viewpoint?.heightMM));
  const [archived, setArchived] = useState(viewpoint?.archived ?? false);

  const [locating, setLocating] = useState<string | null>(null);

  const { data: basemap } = useQuery({ queryKey: ['basemap'], queryFn: api.getBasemapConfig, staleTime: Infinity });
  // Recent GPS fixes from the camera here now, if the user can see that camera - a quick way to
  // put the viewpoint where the camera actually is.
  const camera = viewpoint?.currentCamera ?? null;
  const { data: recorded, isError: fixesFailed } = useQuery({
    queryKey: ['recordedLocations', camera?.deviceId, 14],
    queryFn: () => api.getRecordedLocations(camera!.deviceId, 14),
    enabled: !!camera,
    retry: false,
  });
  const fixes = useMemo<MapPoint[] | undefined>(() => {
    if (!camera || fixesFailed) return [];
    return recorded?.map((r) => ({
      latitude: r.latitude,
      longitude: r.longitude,
      label: `${camera.name} GPS fix, ${format(new Date(r.timestamp), 'PPp')} - click to put the camera here`,
    }));
  }, [camera, recorded, fixesFailed]);
  const sitePin = useMemo<MapPoint | null>(
    () => (site.latitude != null && site.longitude != null ? { latitude: site.latitude, longitude: site.longitude, label: site.name } : null),
    [site.latitude, site.longitude, site.name]
  );
  const others = useMemo<MapViewpoint[]>(
    () =>
      site.viewpoints
        .filter((v) => v.id !== viewpoint?.id && !v.archived && v.latitude != null && v.longitude != null)
        .map((v) => ({ name: v.name, latitude: v.latitude!, longitude: v.longitude!, heading: v.heading })),
    [site.viewpoints, viewpoint?.id]
  );

  const placeHere = () => {
    if (!navigator.geolocation) {
      setLocating('This browser cannot share its location.');
      return;
    }
    setLocating('Finding you…');
    navigator.geolocation.getCurrentPosition(
      (p) => {
        setLatitude(p.coords.latitude.toFixed(6));
        setLongitude(p.coords.longitude.toFixed(6));
        setLocating(`Placed at your location (±${Math.round(p.coords.accuracy)} m).`);
      },
      (e) => setLocating(`Couldn't get your location: ${e.message}`),
      { enableHighAccuracy: true, timeout: 20000 }
    );
  };

  const invalidate = () => {
    queryClient.invalidateQueries({ queryKey: ['site', siteId] });
    queryClient.invalidateQueries({ queryKey: ['sites'] });
  };
  const save = useMutation({
    mutationFn: () => {
      const payload: ViewpointRequest = {
        name: name.trim(),
        description,
        sortOrder: Number(sortOrder) || 0,
        latitude: num(latitude),
        longitude: num(longitude),
        heading: num(heading),
        pitch: num(pitch),
        heightMM: num(heightMM),
        archived,
      };
      return viewpoint ? api.updateViewpoint(viewpoint.id, payload) : api.createViewpoint(siteId, payload);
    },
    onSuccess: () => {
      invalidate();
      onDone();
    },
  });
  const remove = useMutation({
    mutationFn: () => api.deleteViewpoint(viewpoint!.id),
    onSuccess: () => {
      invalidate();
      onDone();
    },
  });

  const numbersOk = [latitude, longitude, heading, pitch, heightMM, sortOrder].every((v) => v.trim() === '' || !isNaN(Number(v)));

  return (
    <form
      className="space-y-4"
      onSubmit={(e) => {
        e.preventDefault();
        if (name.trim() && numbersOk) save.mutate();
      }}
    >
      <div className="space-y-2">
        <div className="flex flex-wrap items-end justify-between gap-2">
          <div>
            <Label>Position and direction</Label>
            <p className="text-xs text-muted-foreground">
              {finite(latitude) == null || finite(longitude) == null
                ? 'Click the map where the camera is mounted.'
                : finite(heading) == null
                  ? 'Now click what the camera is pointing at.'
                  : 'Drag the red dot to move the camera; click the map or drag the white handle to point it.'}
              {fixes && fixes.length > 0 && ' Blue dots are recent GPS fixes from the camera here - click one to use it.'}
            </p>
          </div>
          <div className="flex gap-2">
            <Button type="button" variant="outline" size="sm" onClick={placeHere}>
              <LocateFixed className="h-4 w-4 mr-2" />
              I'm at the camera
            </Button>
            {(latitude || longitude || heading) && (
              <Button
                type="button"
                variant="ghost"
                size="sm"
                onClick={() => {
                  setLatitude('');
                  setLongitude('');
                  setHeading('');
                }}
              >
                Clear
              </Button>
            )}
          </div>
        </div>
        {locating && <p className="text-xs text-muted-foreground">{locating}</p>}
        <ViewpointMap
          latitude={finite(latitude)}
          longitude={finite(longitude)}
          heading={finite(heading)}
          fov={camera?.wideAngle ? 120 : 75}
          basemapUrl={basemap?.url ?? null}
          site={sitePin}
          others={others}
          fixes={fixes}
          onPlace={(lat, lon) => {
            setLatitude(String(lat));
            setLongitude(String(lon));
          }}
          onAim={(h) => setHeading(String(h))}
        />
      </div>
      <div className="grid grid-cols-1 md:grid-cols-3 gap-4">
        <div className="space-y-2">
          <Label htmlFor="vp-name">Name</Label>
          <Input id="vp-name" value={name} onChange={(e) => setName(e.target.value)} placeholder="e.g. North end" />
        </div>
        <div className="space-y-2 md:col-span-2">
          <Label htmlFor="vp-description">Description</Label>
          <Input id="vp-description" value={description} onChange={(e) => setDescription(e.target.value)} />
        </div>
        <div className="space-y-2">
          <Label htmlFor="vp-lat">Latitude</Label>
          <Input id="vp-lat" value={latitude} onChange={(e) => setLatitude(e.target.value)} />
        </div>
        <div className="space-y-2">
          <Label htmlFor="vp-lon">Longitude</Label>
          <Input id="vp-lon" value={longitude} onChange={(e) => setLongitude(e.target.value)} />
        </div>
        <div className="space-y-2">
          <Label htmlFor="vp-order">Order on the page</Label>
          <Input id="vp-order" value={sortOrder} onChange={(e) => setSortOrder(e.target.value)} />
        </div>
        <div className="space-y-2">
          <Label htmlFor="vp-heading">Heading (°)</Label>
          <Input id="vp-heading" value={heading} onChange={(e) => setHeading(e.target.value)} />
        </div>
        <div className="space-y-2">
          <Label htmlFor="vp-pitch">Pitch (°)</Label>
          <Input id="vp-pitch" value={pitch} onChange={(e) => setPitch(e.target.value)} />
        </div>
        <div className="space-y-2">
          <Label htmlFor="vp-height">Height (mm)</Label>
          <Input id="vp-height" value={heightMM} onChange={(e) => setHeightMM(e.target.value)} />
        </div>
      </div>
      {viewpoint && (
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={archived} onChange={(e) => setArchived(e.target.checked)} />
          Archived (hidden; history kept)
        </label>
      )}
      {(save.error || remove.error) && (
        <p className="text-sm text-destructive">{errorMessage(save.error ?? remove.error)}</p>
      )}
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={!name.trim() || !numbersOk || save.isPending}>
          {save.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
          {viewpoint ? 'Save viewpoint' : 'Add viewpoint'}
        </Button>
        <Button type="button" variant="outline" onClick={onCancel}>
          Cancel
        </Button>
        {viewpoint && (
          <Button
            type="button"
            variant="ghost"
            className="text-destructive ml-auto"
            disabled={remove.isPending}
            onClick={() => window.confirm(`Delete viewpoint "${viewpoint.name}"?`) && remove.mutate()}
          >
            <Trash2 className="h-4 w-4 mr-2" />
            Delete (only if it has no history)
          </Button>
        )}
      </div>
    </form>
  );
}
