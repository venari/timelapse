import { useSyncExternalStore } from 'react';

// What's running: the web app's commit (stamped at build, see vite.config.ts) and the API's (its
// X-App-Version header, which the API sends on signed-in users' responses - read off the calls
// the app makes anyway, in api/client.ts). The deploy workflow builds both from one commit, so
// once deployed they only differ when this tab loaded an older web app than the API now runs.

export const WEB_COMMIT: string = __APP_COMMIT__;

let apiCommit: string | null = null;
const listeners = new Set<() => void>();

export function noteApiVersion(value: unknown) {
  if (typeof value !== 'string' || !value || value === apiCommit) return;
  apiCommit = value;
  listeners.forEach((l) => l());
}

export function useApiCommit(): string | null {
  return useSyncExternalStore(
    (l) => {
      listeners.add(l);
      return () => listeners.delete(l);
    },
    () => apiCommit,
  );
}

export const shortCommit = (commit: string) =>
  /^[0-9a-f]{7,}/i.test(commit) ? commit.slice(0, 7) + (commit.endsWith('-dirty') ? '-dirty' : '') : commit;

// Both real commits, and different. Not in `npm run dev`, where the two are built separately.
export function isStale(web: string, api: string | null): boolean {
  if (import.meta.env.DEV || !api) return false;
  const clean = (c: string) => c.replace(/-dirty$/, '').toLowerCase();
  const sha = /^[0-9a-f]{7,40}$/;
  return sha.test(clean(web)) && sha.test(clean(api)) && clean(web) !== clean(api);
}
