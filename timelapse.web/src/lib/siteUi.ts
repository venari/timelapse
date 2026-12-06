import { format } from 'date-fns';
import type { Site } from '@/types';

export const selectClass =
  'flex h-10 w-full rounded-md border border-input bg-background px-3 py-2 text-sm ring-offset-background focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring';

// datetime-local value <-> ISO. Empty = now (undefined).
export const toLocalInput = (iso: string | null | undefined) =>
  iso ? format(new Date(iso), "yyyy-MM-dd'T'HH:mm") : '';
export const fromLocalInput = (value: string) => (value ? new Date(value).toISOString() : undefined);

export const batteryColor = (percent: number) =>
  percent > 60 ? 'text-green-600' : percent > 30 ? 'text-yellow-600' : 'text-red-600';

// A single-camera site's one viewpoint ("Main") is an implementation detail - don't label it.
export const showViewpointNames = (site: Site) =>
  site.viewpoints.length > 1 || (!!site.viewpoints[0] && site.viewpoints[0].name !== 'Main');
