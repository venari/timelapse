import { RefreshCw } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { WEB_COMMIT, isStale, shortCommit, useApiCommit } from '@/lib/version';

// Which build of the web app and the API this is - for bug reports, and to see that a deploy
// has landed.
export function VersionFooter() {
  const api = useApiCommit();
  return (
    <footer className="container mx-auto px-4 py-6 text-xs text-muted-foreground">
      Envirocam · <span title={`Web app commit ${WEB_COMMIT}`}>web {shortCommit(WEB_COMMIT)}</span>
      {api && (
        <>
          {' · '}
          <span title={`API commit ${api}`}>API {shortCommit(api)}</span>
        </>
      )}
    </footer>
  );
}

// Shown when the API has been updated since this tab loaded the web app.
export function StaleVersionBanner() {
  const api = useApiCommit();
  if (!isStale(WEB_COMMIT, api)) return null;
  return (
    <div role="status" className="border-b bg-muted/60">
      <div className="container mx-auto flex flex-wrap items-center gap-3 px-4 py-2 text-sm">
        <span>A new version of Envirocam is available.</span>
        <Button size="sm" variant="outline" onClick={() => window.location.reload()}>
          <RefreshCw className="mr-1.5 h-3.5 w-3.5" /> Reload
        </Button>
      </div>
    </div>
  );
}
