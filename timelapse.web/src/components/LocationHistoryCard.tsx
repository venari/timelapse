import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { format, formatDistanceStrict } from 'date-fns';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Archive, Crosshair, Loader2, MapPin, PenLine, Wrench } from 'lucide-react';
import { LocationHistoryMap, type MapFocus } from '@/components/LocationHistoryMap';
import type { Device, LocationHistory } from '@/types';

type Entry =
  | { kind: 'placement'; start: number; end: number | null; p: LocationHistory['placements'][number] }
  | { kind: 'gap'; start: number; end: number | null }
  | { kind: 'manual'; start: number; m: LocationHistory['manualPositions'][number] };

const t = (iso: string) => new Date(iso).getTime();
const when = (ms: number) => format(new Date(ms), 'PP');

// Everywhere a camera has been, on its camera page: a map plus a newest-first timeline of its
// site placements, the maintenance gaps between them, and hand-entered positions from before
// sites existed. Each row says how many GPS fixes the camera reported during it.
export function LocationHistoryCard({ device }: { device: Device }) {
  const [focus, setFocus] = useState<MapFocus | null>(null);
  const { data: history, isLoading, error } = useQuery({
    queryKey: ['locationHistory', device.id],
    queryFn: () => api.getLocationHistory(device.id),
  });
  const { data: basemap } = useQuery({ queryKey: ['basemap'], queryFn: api.getBasemapConfig, staleTime: Infinity });

  // Viewpoints numbered in the order the camera first went there - same numbers on map and list.
  const viewpointNumbers = useMemo(() => {
    const numbers = new Map<number, number>();
    history?.placements.forEach((p) => {
      if (p.viewpointId != null && p.latitude != null && !numbers.has(p.viewpointId)) numbers.set(p.viewpointId, numbers.size + 1);
    });
    return numbers;
  }, [history]);

  const entries = useMemo<Entry[]>(() => {
    if (!history) return [];
    const list: Entry[] = [];
    const placements = history.placements;
    placements.forEach((p, i) => {
      const start = t(p.startTime);
      const end = p.endTime ? t(p.endTime) : null;
      list.push({ kind: 'placement', start, end, p });
      // Off-site time until the next placement (or until now, if this was the last one).
      if (end != null) {
        const next = placements[i + 1];
        const nextStart = next ? t(next.startTime) : null;
        if (nextStart == null || nextStart > end) list.push({ kind: 'gap', start: end, end: nextStart });
      }
    });
    history.manualPositions.forEach((m) => list.push({ kind: 'manual', start: t(m.timestamp), m }));
    return list.sort((a, b) => b.start - a.start);
  }, [history]);

  const fixesIn = (start: number, end: number | null) =>
    history?.gpsFixes.filter((f) => t(f.timestamp) >= start && (end == null || t(f.timestamp) < end)) ?? [];

  if (isLoading) {
    return (
      <Card>
        <CardContent className="py-8 flex justify-center">
          <Loader2 className="h-6 w-6 animate-spin" />
        </CardContent>
      </Card>
    );
  }
  if (error || !history) {
    return (
      <Card>
        <CardContent className="py-6 text-sm text-destructive">{errorMessage(error)}</CardContent>
      </Card>
    );
  }

  const fixes = history.gpsFixes;
  const hasMapPoints =
    fixes.length > 0 || history.manualPositions.length > 0 || history.placements.some((p) => p.latitude != null && p.longitude != null);

  return (
    <Card>
      <CardHeader>
        <CardTitle>Location history</CardTitle>
        <CardDescription>
          Every site this camera has been on, time off-site, and where it reported itself.
          {fixes.length > 0 && (
            <>
              {' '}
              {fixes.length} GPS {fixes.length === 1 ? 'fix' : 'fixes'} between {when(t(fixes[0].timestamp))} and{' '}
              {when(t(fixes[fixes.length - 1].timestamp))}.
            </>
          )}
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-4">
        {hasMapPoints && (
          <>
            <LocationHistoryMap
              history={history}
              viewpointNumbers={viewpointNumbers}
              fov={device.wideAngle ? 120 : 75}
              basemapUrl={basemap?.url ?? null}
              focus={focus}
            />
            <p className="text-xs text-muted-foreground flex flex-wrap gap-x-4 gap-y-1">
              <span>
                <span className="inline-block h-2.5 w-2.5 rounded-full bg-red-600 mr-1 align-middle" />
                Viewpoint (numbered as below) and its view
              </span>
              <span>
                <span className="inline-block h-2.5 w-2.5 rounded-full bg-blue-600 mr-1 align-middle" />
                GPS fix
              </span>
              <span>
                <span className="inline-block h-2.5 w-2.5 rounded-full bg-gray-400 mr-1 align-middle" />
                Hand-entered position (before sites)
              </span>
            </p>
          </>
        )}

        {entries.length === 0 ? (
          <p className="text-sm text-muted-foreground">
            {fixes.length > 0 ? 'This camera has never been put on a site.' : 'No location history yet.'}
          </p>
        ) : (
          <ol className="divide-y border rounded-md">
            {entries.map((e) => {
              const during = e.kind === 'manual' ? [] : fixesIn(e.start, e.end);
              // Where clicking the row should take the map.
              const target =
                e.kind === 'placement' && e.p.latitude != null && e.p.longitude != null
                  ? { latitude: e.p.latitude, longitude: e.p.longitude }
                  : e.kind === 'manual'
                    ? { latitude: e.m.latitude, longitude: e.m.longitude }
                    : during.length > 0
                      ? { latitude: during[during.length - 1].latitude, longitude: during[during.length - 1].longitude }
                      : null;
              const key = e.kind === 'placement' ? `p${e.p.assignmentId}` : `${e.kind}${e.start}`;
              return (
                <li
                  key={key}
                  className={`px-4 py-3 text-sm flex gap-3 ${target && hasMapPoints ? 'cursor-pointer hover:bg-accent' : ''}`}
                  onClick={() => target && hasMapPoints && setFocus({ ...target, key: Date.now() })}
                >
                  <EntryIcon entry={e} retired={device.retired} number={e.kind === 'placement' && e.p.viewpointId != null ? viewpointNumbers.get(e.p.viewpointId) : undefined} />
                  <div className="flex-1 min-w-0">
                    <EntryTitle entry={e} retired={device.retired} />
                    <p className="text-muted-foreground">
                      {e.kind === 'manual' ? (
                        <>
                          {format(new Date(e.start), 'PPp')} · {e.m.latitude.toFixed(6)}, {e.m.longitude.toFixed(6)}
                          {e.m.heading != null && <> · heading {e.m.heading}°</>}
                        </>
                      ) : (
                        <>
                          {when(e.start)} – {e.end != null ? when(e.end) : 'now'} ({formatDistanceStrict(e.start, e.end ?? Date.now())})
                          {e.kind === 'placement' && e.p.endReason && <> · {e.p.endReason}</>}
                        </>
                      )}
                    </p>
                    {during.length > 0 && (
                      <p className="text-xs text-muted-foreground mt-0.5">
                        {during.length} GPS {during.length === 1 ? 'fix' : 'fixes'}, last at {during[during.length - 1].latitude.toFixed(5)},{' '}
                        {during[during.length - 1].longitude.toFixed(5)}
                      </p>
                    )}
                  </div>
                  {target && hasMapPoints && <Crosshair className="h-4 w-4 text-muted-foreground shrink-0 mt-0.5" aria-label="Show on map" />}
                </li>
              );
            })}
          </ol>
        )}
      </CardContent>
    </Card>
  );
}

function EntryIcon({ entry, number, retired }: { entry: Entry; number?: number; retired: boolean }) {
  if (number != null) {
    return (
      <span className="h-5 w-5 shrink-0 rounded-full bg-red-600 text-white text-xs font-semibold flex items-center justify-center">
        {number}
      </span>
    );
  }
  const Icon =
    entry.kind === 'placement' ? MapPin : entry.kind === 'manual' ? PenLine : entry.end == null && retired ? Archive : Wrench;
  return <Icon className="h-5 w-5 shrink-0 text-muted-foreground" />;
}

function EntryTitle({ entry, retired }: { entry: Entry; retired: boolean }) {
  if (entry.kind === 'placement') {
    const p = entry.p;
    return p.siteId != null ? (
      <p className="font-medium">
        <Link to={`/site/${p.siteId}`} className="hover:underline" onClick={(e) => e.stopPropagation()}>
          {p.siteName}
        </Link>
        {p.viewpointName && p.viewpointName !== 'Main' && <span className="font-normal"> · {p.viewpointName}</span>}
        {p.latitude == null && <span className="font-normal text-muted-foreground"> (position not set)</span>}
      </p>
    ) : (
      <p className="font-medium">On another team's site</p>
    );
  }
  if (entry.kind === 'manual') {
    return (
      <p className="font-medium">
        Hand-entered position{entry.m.description ? `: ${entry.m.description}` : ''}
      </p>
    );
  }
  // The open-ended gap after a retired camera's last placement is its retirement, not maintenance.
  return entry.end == null && retired ? (
    <p className="font-medium">Retired</p>
  ) : (
    <p className="font-medium text-amber-700">In maintenance (not on a site)</p>
  );
}
