import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Loader2, ArrowRightLeft, Wrench } from 'lucide-react';
import type { Viewpoint } from '@/types';
import { selectClass, fromLocalInput } from '@/lib/siteUi';

// Put a camera on this viewpoint (a swap, if one is already there - the old camera goes to
// maintenance), or take the current camera off. Both can be back-dated, e.g. recording a swap
// done on site yesterday.
export function CameraAssignPanel({ viewpoint, onChanged }: { viewpoint: Viewpoint; onChanged: () => void }) {
  const queryClient = useQueryClient();
  const current = viewpoint.currentCamera;
  const { data: devices } = useQuery({ queryKey: ['devices'], queryFn: () => api.getDevices() });
  const candidates = (devices ?? []).filter((d) => d.id !== current?.deviceId && d.canManage);

  const [deviceId, setDeviceId] = useState<number | null>(null);
  const [at, setAt] = useState('');
  const [reason, setReason] = useState('');

  const refresh = () => {
    queryClient.invalidateQueries({ queryKey: ['devices'] });
    queryClient.invalidateQueries({ queryKey: ['sites'] });
    queryClient.invalidateQueries({ queryKey: ['images'] });
    setDeviceId(null);
    setAt('');
    setReason('');
    onChanged();
  };

  const assign = useMutation({
    mutationFn: () =>
      api.assignCamera({ deviceId: deviceId!, viewpointId: viewpoint.id, at: fromLocalInput(at), endReason: reason.trim() }),
    onSuccess: refresh,
  });
  const remove = useMutation({
    mutationFn: () => api.endAssignment(current!.assignmentId, { at: fromLocalInput(at), endReason: reason.trim() }),
    onSuccess: refresh,
  });
  const error = assign.error ?? remove.error;
  const busy = assign.isPending || remove.isPending;

  const selected = candidates.find((d) => d.id === deviceId);

  return (
    <div className="space-y-4">
      <div className="grid grid-cols-1 md:grid-cols-3 gap-4">
        <div className="space-y-2">
          <Label htmlFor={`assign-device-${viewpoint.id}`}>{current ? 'Swap in camera' : 'Put camera here'}</Label>
          <select
            id={`assign-device-${viewpoint.id}`}
            className={selectClass}
            value={deviceId ?? ''}
            onChange={(e) => setDeviceId(e.target.value === '' ? null : Number(e.target.value))}
          >
            <option value="">Choose a camera…</option>
            {candidates.map((d) => (
              <option key={d.id} value={d.id}>
                {d.name}
                {d.currentAssignment
                  ? ` - on ${d.currentAssignment.siteName ?? "another team's site"}`
                  : ' - in maintenance'}
              </option>
            ))}
          </select>
          {selected?.currentAssignment && (
            <p className="text-xs text-amber-700">
              It'll be taken off {selected.currentAssignment.siteName ?? "the site it's on"} at the same moment.
            </p>
          )}
          {devices && candidates.length === 0 && (
            <p className="text-xs text-muted-foreground">
              No cameras you can move. Cameras owned by another team (e.g. leased from Venari) are assigned by Venari.
            </p>
          )}
        </div>
        <div className="space-y-2">
          <Label htmlFor={`assign-at-${viewpoint.id}`}>When</Label>
          <Input id={`assign-at-${viewpoint.id}`} type="datetime-local" value={at} onChange={(e) => setAt(e.target.value)} />
          <p className="text-xs text-muted-foreground">Leave blank for now. Can be in the past.</p>
        </div>
        <div className="space-y-2">
          <Label htmlFor={`assign-reason-${viewpoint.id}`}>Reason {current ? `${current.name} came off` : ''}</Label>
          <Input
            id={`assign-reason-${viewpoint.id}`}
            value={reason}
            onChange={(e) => setReason(e.target.value)}
            placeholder="e.g. Battery replacement"
          />
        </div>
      </div>
      {error && <p className="text-sm text-destructive">{errorMessage(error)}</p>}
      <div className="flex flex-wrap gap-2">
        <Button disabled={deviceId == null || busy} onClick={() => assign.mutate()}>
          {assign.isPending ? <Loader2 className="h-4 w-4 mr-2 animate-spin" /> : <ArrowRightLeft className="h-4 w-4 mr-2" />}
          {current ? 'Swap camera' : 'Put camera here'}
        </Button>
        {current && (
          <Button variant="outline" disabled={busy} onClick={() => remove.mutate()}>
            {remove.isPending ? <Loader2 className="h-4 w-4 mr-2 animate-spin" /> : <Wrench className="h-4 w-4 mr-2" />}
            Take {current.name} off (to maintenance)
          </Button>
        )}
      </div>
    </div>
  );
}
