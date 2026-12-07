import { useEffect, useRef, type ReactNode } from 'react';
import { useMutation, useQueryClient, type QueryKey } from '@tanstack/react-query';
import { formatDistanceToNow } from 'date-fns';
import { Loader2, X } from 'lucide-react';
import { Button } from '@/components/ui/button';

// How often to re-check an outstanding request, to notice the board has done it - unless the
// button asks for faster (pollMs), which drops back to this once a request has been outstanding a
// while (the camera is probably asleep or offline).
const PENDING_POLL_MS = 30 * 1000;
const FAST_POLL_FOR_MS = 10 * 60 * 1000;

export interface DeviceRequestButtonProps {
  deviceId: number;
  // Non-null while a request is outstanding (UTC) - e.g. Device.adhocCaptureRequestedAt.
  requestedAt?: string | null;
  // When the outstanding request first went out to the board in a config response (see
  // Device.AdhocCaptureDeliveredAt) - null while it's still waiting for the board to check in.
  deliveredAt?: string | null;
  label: string;
  icon: ReactNode;
  // Button tooltip.
  description: string;
  // Shown while outstanding, after "<pendingLabel> <n minutes ago>".
  pendingLabel: string;
  pendingDescription: string;
  // Shown once the board has the request, after "sent to camera <n minutes ago>".
  deliveredLabel?: string;
  // If set, asked with window.confirm() before sending.
  confirmMessage?: string;
  // Small print beside the idle button, e.g. the last outcome.
  note?: ReactNode;
  request: (deviceId: number) => Promise<void>;
  cancel: (deviceId: number) => Promise<void>;
  // Query-key prefixes (after the device id) to refresh once the request clears.
  refreshOnDone?: string[];
  // Other queries showing the request (e.g. the site page's ['site', id]) - refreshed with the
  // device's, and again once the request clears.
  extraRefresh?: QueryKey[];
  // Faster checking while outstanding: before the board has the request, and once it has.
  pollMs?: { waiting: number; delivered: number };
  size?: 'sm' | 'default';
}

// A one-off request the board picks up from its next config response - the shared shape of
// the ad-hoc capture and remote setup-AP buttons (see Device.AdhocCaptureRequestId and
// Device.SetupApRequestId in timelapse.core). Polls while outstanding so the page notices
// when the board has done it.
export function DeviceRequestButton({
  deviceId,
  requestedAt,
  deliveredAt,
  label,
  icon,
  description,
  pendingLabel,
  pendingDescription,
  deliveredLabel,
  confirmMessage,
  note,
  request,
  cancel,
  refreshOnDone = [],
  extraRefresh = [],
  pollMs,
  size = 'sm',
}: DeviceRequestButtonProps) {
  const queryClient = useQueryClient();
  const pending = !!requestedAt;

  // Keys match the pages' own queries: ['device', <route param string>] and ['devices'].
  const refreshDevice = () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: ['device', String(deviceId)] }),
      queryClient.invalidateQueries({ queryKey: ['devices'] }),
      ...extraRefresh.map((queryKey) => queryClient.invalidateQueries({ queryKey })),
    ]);

  const requestMutation = useMutation({
    mutationFn: () => request(deviceId),
    onSuccess: refreshDevice,
  });
  const cancelMutation = useMutation({
    mutationFn: () => cancel(deviceId),
    onSuccess: refreshDevice,
  });

  // Each wait is worked out afresh, so fast checking drops back to normal once a request is old.
  const fastWaiting = pollMs?.waiting;
  const fastDelivered = pollMs?.delivered;
  useEffect(() => {
    if (!pending) return;
    let timer: number;
    const schedule = () => {
      const age = Date.now() - new Date(requestedAt!).getTime();
      const fast = deliveredAt ? fastDelivered : fastWaiting;
      timer = window.setTimeout(
        () => {
          refreshDevice();
          schedule();
        },
        fast && age < FAST_POLL_FOR_MS ? fast : PENDING_POLL_MS
      );
    };
    schedule();
    return () => window.clearTimeout(timer);
    // Restarted when the board picks the request up (deliveredAt), to switch speed.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [pending, deviceId, requestedAt, deliveredAt, fastWaiting, fastDelivered]);

  // Once it clears, pull in whatever the board sent. (Also fires after a cancel - harmless.)
  const wasPending = useRef(pending);
  useEffect(() => {
    if (wasPending.current && !pending) {
      for (const key of refreshOnDone) {
        queryClient.invalidateQueries({ queryKey: [key, String(deviceId)] });
      }
      for (const queryKey of extraRefresh) {
        queryClient.invalidateQueries({ queryKey });
      }
    }
    wasPending.current = pending;
  }, [pending, deviceId, queryClient, refreshOnDone, extraRefresh]);

  const failed = requestMutation.isError || cancelMutation.isError;

  if (pending) {
    const at = new Date(requestedAt!);
    const delivered = deliveredAt ? new Date(deliveredAt) : null;
    const title =
      `Requested ${at.toLocaleString()}` +
      (delivered ? `, sent to the camera ${delivered.toLocaleString()}` : ', not yet picked up by the camera') +
      ` - ${pendingDescription}`;
    return (
      <div className="flex items-center gap-2 text-sm">
        <Loader2 className="h-4 w-4 animate-spin text-primary" />
        <span className="text-muted-foreground" title={title}>
          {pendingLabel} {formatDistanceToNow(at, { addSuffix: true })},{' '}
          {delivered ? (
            <span className="text-foreground">
              sent to camera {formatDistanceToNow(delivered, { addSuffix: true })}
              {deliveredLabel && `, ${deliveredLabel}`}
            </span>
          ) : (
            'waiting for camera to check in'
          )}
        </span>
        <Button
          variant="ghost"
          size="sm"
          onClick={() => cancelMutation.mutate()}
          disabled={cancelMutation.isPending}
          aria-label="Cancel request"
          title="Cancel request"
        >
          <X className="h-4 w-4" />
        </Button>
        {failed && <span className="text-destructive">Failed - try again</span>}
      </div>
    );
  }

  return (
    <div className="flex items-center gap-2">
      <Button
        variant="outline"
        size={size}
        onClick={() => {
          if (confirmMessage && !window.confirm(confirmMessage)) return;
          requestMutation.mutate();
        }}
        disabled={requestMutation.isPending}
        title={description}
      >
        {requestMutation.isPending ? <Loader2 className="h-4 w-4 mr-2 animate-spin" /> : icon}
        {label}
      </Button>
      {failed && <span className="text-sm text-destructive">Failed - try again</span>}
      {!failed && note}
    </div>
  );
}
