import { useEffect, useRef } from 'react';
import { Link } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { formatDistanceToNow } from 'date-fns';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Button } from '@/components/ui/button';
import { CheckCircle2, KeyRound, Loader2, TriangleAlert, X } from 'lucide-react';
import type { DeviceClaim } from '@/types';

// "Add a camera": makes a one-time code to type into a new camera's setup page (see
// DeviceClaimsController). With a viewpoint, the camera goes straight onto it; without, it just
// joins the team (in maintenance). Polls while a code is waiting, so the camera showing up - or
// being turned away - appears here without a refresh.
export function DeviceClaimCard({
  teamId,
  viewpointId,
  title = 'Add a camera',
  description,
  embedded = false,
}: {
  teamId: number;
  viewpointId?: number;
  title?: string;
  description?: string;
  // Inside another card (the site page's camera panel): no card of its own.
  embedded?: boolean;
}) {
  const queryClient = useQueryClient();
  const queryKey = ['deviceClaims', teamId, viewpointId ?? null];
  const { data: claims } = useQuery({
    queryKey,
    queryFn: () => api.getDeviceClaims(teamId, viewpointId),
    refetchInterval: (query) => (query.state.data?.some((c) => c.status === 'Waiting') ? 5000 : false),
  });

  // A code just used: the camera lists, site and team counts are out of date.
  const seenUsed = useRef<Set<number> | null>(null);
  useEffect(() => {
    if (!claims) return;
    const used = new Set(claims.filter((c) => c.status === 'Used').map((c) => c.id));
    if (seenUsed.current && [...used].some((id) => !seenUsed.current!.has(id))) {
      queryClient.invalidateQueries({ queryKey: ['devices'] });
      queryClient.invalidateQueries({ queryKey: ['sites'] });
      queryClient.invalidateQueries({ queryKey: ['site'] });
      queryClient.invalidateQueries({ queryKey: ['team', teamId] });
    }
    seenUsed.current = used;
  }, [claims, queryClient, teamId]);

  const refresh = () => queryClient.invalidateQueries({ queryKey });
  const create = useMutation({ mutationFn: () => api.createDeviceClaim(teamId, viewpointId), onSuccess: refresh });
  const cancel = useMutation({ mutationFn: (id: number) => api.cancelDeviceClaim(id), onSuccess: refresh });

  // Waiting codes, plus anything that finished in the last day.
  const dayAgo = Date.now() - 24 * 60 * 60 * 1000;
  const shown = (claims ?? []).filter(
    (c) => c.status === 'Waiting' || new Date(c.usedAt ?? c.cancelledAt ?? c.expiresAt).getTime() > dayAgo
  );
  const waiting = shown.filter((c) => c.status === 'Waiting');
  const error = create.error ?? cancel.error;

  const body = (
    <div className="space-y-4">
      {shown.length > 0 && (
        <ul className="space-y-3">
          {shown.map((c) => (
            <ClaimRow key={c.id} claim={c} onCancel={() => cancel.mutate(c.id)} cancelling={cancel.isPending} showPlace={!viewpointId} />
          ))}
        </ul>
      )}
      {error && <p className="text-sm text-destructive">{errorMessage(error)}</p>}
      <Button variant={waiting.length ? 'outline' : 'default'} disabled={create.isPending} onClick={() => create.mutate()}>
        {create.isPending ? <Loader2 className="h-4 w-4 mr-2 animate-spin" /> : <KeyRound className="h-4 w-4 mr-2" />}
        {waiting.length ? 'Get another code' : 'Get a camera code'}
      </Button>
      <p className="text-xs text-muted-foreground">
        On the camera's setup page (join its EnviroCam-… hotspot, then open 192.168.4.1), enter the code under "Add to
        EnviroEyes". The camera uses it on its next connection. Each code works once, for 24 hours.
      </p>
    </div>
  );

  if (embedded) {
    return (
      <div className="space-y-2">
        <p className="text-sm font-medium">{title}</p>
        {description && <p className="text-sm text-muted-foreground">{description}</p>}
        {body}
      </div>
    );
  }
  return (
    <Card>
      <CardHeader>
        <CardTitle>{title}</CardTitle>
        {description && <CardDescription>{description}</CardDescription>}
      </CardHeader>
      <CardContent>{body}</CardContent>
    </Card>
  );
}

function ClaimRow({
  claim: c,
  onCancel,
  cancelling,
  showPlace,
}: {
  claim: DeviceClaim;
  onCancel: () => void;
  cancelling: boolean;
  showPlace: boolean;
}) {
  const place = c.siteName ? `${c.siteName}${c.viewpointName && c.viewpointName !== 'Main' ? ` · ${c.viewpointName}` : ''}` : null;

  if (c.status === 'Used') {
    return (
      <li className="flex items-start gap-2 text-sm">
        <CheckCircle2 className="h-4 w-4 mt-0.5 text-green-700 shrink-0" />
        <span>
          {c.deviceId ? (
            <Link to={`/device/${c.deviceId}`} className="font-medium hover:underline">
              {c.deviceName}
            </Link>
          ) : (
            <span className="font-medium">A camera</span>
          )}{' '}
          joined {c.teamName}
          {place && <> and went on {place}</>} {formatDistanceToNow(new Date(c.usedAt!), { addSuffix: true })} (code {c.code}).
        </span>
      </li>
    );
  }

  if (c.status !== 'Waiting') {
    return (
      <li className="text-sm text-muted-foreground">
        Code {c.code} {c.status === 'Expired' ? 'expired' : 'cancelled'} unused{showPlace && place ? ` (for ${place})` : ''}.
      </li>
    );
  }

  return (
    <li className="rounded-md border p-3 space-y-2">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div>
          <p className="font-mono text-3xl tracking-widest font-semibold">{c.code}</p>
          <p className="text-xs text-muted-foreground">
            {showPlace && place ? <>For {place} · </> : !c.viewpointId ? <>Camera joins the team in maintenance · </> : null}
            Expires {formatDistanceToNow(new Date(c.expiresAt), { addSuffix: true })}
          </p>
        </div>
        <div className="flex items-center gap-2">
          <span className="flex items-center gap-1 text-sm text-muted-foreground">
            <Loader2 className="h-4 w-4 animate-spin" />
            Waiting for the camera
          </span>
          <Button variant="ghost" size="icon" aria-label={`Cancel code ${c.code}`} disabled={cancelling} onClick={onCancel}>
            <X className="h-4 w-4" />
          </Button>
        </div>
      </div>
      {c.lastError && (
        <p className="text-sm text-amber-700 flex items-start gap-1">
          <TriangleAlert className="h-4 w-4 mt-0.5 shrink-0" />
          <span>
            Camera {c.lastErrorSerialNumber} tried this code {c.lastErrorAt && formatDistanceToNow(new Date(c.lastErrorAt), { addSuffix: true })}:{' '}
            {c.lastError}
          </span>
        </p>
      )}
    </li>
  );
}
