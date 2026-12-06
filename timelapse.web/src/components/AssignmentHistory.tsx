import { useState } from 'react';
import { Link } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { format } from 'date-fns';
import { api, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Loader2, Pencil, Trash2 } from 'lucide-react';
import { selectClass, toLocalInput, fromLocalInput } from '@/lib/siteUi';
import type { Assignment } from '@/types';

interface Props {
  assignments: Assignment[];
  canManage: boolean;
  onChanged: () => void;
}

// Every camera that has been at a viewpoint, newest first. Admins can correct the history: fix
// dates, or move an assignment to the viewpoint it really belonged to (e.g. merging the
// one-site-per-camera history the migration created into the right site), or delete one.
export function AssignmentHistory({ assignments, canManage, onChanged }: Props) {
  const [editing, setEditing] = useState<number | null>(null);
  // Only link cameras the user can open (a leased-in camera's own page belongs to its owner team).
  // Retired ones included - history is where you'd go looking for them.
  const { data: devices } = useQuery({ queryKey: ['devices', 'withRetired'], queryFn: () => api.getDevices(true) });
  const visibleDeviceIds = new Set((devices ?? []).map((d) => d.id));
  const rows = [...assignments].sort((a, b) => b.startTime.localeCompare(a.startTime));

  if (rows.length === 0) {
    return <p className="text-sm text-muted-foreground">No camera has been here yet.</p>;
  }

  return (
    <div className="overflow-x-auto">
      <table className="w-full text-sm">
        <thead>
          <tr className="text-left text-muted-foreground border-b">
            <th className="py-2 pr-4 font-medium">Camera</th>
            <th className="py-2 pr-4 font-medium">From</th>
            <th className="py-2 pr-4 font-medium">Until</th>
            <th className="py-2 pr-4 font-medium">Why it came off</th>
            {canManage && <th className="py-2" />}
          </tr>
        </thead>
        <tbody>
          {rows.map((a) =>
            editing === a.id ? (
              <EditRow
                key={a.id}
                assignment={a}
                onClose={() => setEditing(null)}
                onSaved={() => {
                  setEditing(null);
                  onChanged();
                }}
              />
            ) : (
              <tr key={a.id} className="border-b last:border-0">
                <td className="py-2 pr-4">
                  {visibleDeviceIds.has(a.deviceId) ? (
                    <Link to={`/image-view/${a.deviceId}`} className="hover:underline">
                      {a.deviceName}
                    </Link>
                  ) : (
                    a.deviceName
                  )}
                </td>
                <td className="py-2 pr-4 whitespace-nowrap">{format(new Date(a.startTime), 'PPp')}</td>
                <td className="py-2 pr-4 whitespace-nowrap">
                  {a.endTime ? format(new Date(a.endTime), 'PPp') : <span className="text-green-700 font-medium">Now</span>}
                </td>
                <td className="py-2 pr-4 text-muted-foreground">{a.endReason}</td>
                {canManage && (
                  <td className="py-2 text-right">
                    <Button variant="ghost" size="icon" onClick={() => setEditing(a.id)} aria-label="Correct this">
                      <Pencil className="h-4 w-4" />
                    </Button>
                  </td>
                )}
              </tr>
            )
          )}
        </tbody>
      </table>
    </div>
  );
}

function EditRow({ assignment, onClose, onSaved }: { assignment: Assignment; onClose: () => void; onSaved: () => void }) {
  const queryClient = useQueryClient();
  // Every viewpoint the user can see, for moving this assignment elsewhere.
  const { data: sites } = useQuery({ queryKey: ['sites', true], queryFn: () => api.getSites(true) });
  const [viewpointId, setViewpointId] = useState(assignment.viewpointId!);
  const [start, setStart] = useState(toLocalInput(assignment.startTime));
  const [end, setEnd] = useState(toLocalInput(assignment.endTime));
  const [reason, setReason] = useState(assignment.endReason);

  const invalidate = () => {
    queryClient.invalidateQueries({ queryKey: ['site'] });
    queryClient.invalidateQueries({ queryKey: ['sites'] });
    queryClient.invalidateQueries({ queryKey: ['images'] });
    queryClient.invalidateQueries({ queryKey: ['devices'] });
  };
  const save = useMutation({
    mutationFn: () =>
      api.updateAssignment(assignment.id, {
        viewpointId,
        startTime: fromLocalInput(start)!,
        endTime: end ? fromLocalInput(end)! : null,
        endReason: reason,
      }),
    onSuccess: () => {
      invalidate();
      onSaved();
    },
  });
  const remove = useMutation({
    mutationFn: () => api.deleteAssignment(assignment.id),
    onSuccess: () => {
      invalidate();
      onSaved();
    },
  });

  return (
    <tr className="border-b bg-muted/40">
      <td colSpan={5} className="py-3 px-2 space-y-3">
        <p className="text-sm font-medium">Correct {assignment.deviceName}'s time here</p>
        <div className="grid grid-cols-1 md:grid-cols-4 gap-3">
          <div className="space-y-1">
            <span className="text-xs text-muted-foreground">Viewpoint</span>
            <select className={selectClass} value={viewpointId} onChange={(e) => setViewpointId(Number(e.target.value))}>
              {(sites ?? []).flatMap((s) =>
                s.viewpoints.map((v) => (
                  <option key={v.id} value={v.id}>
                    {s.name}
                    {s.viewpoints.length > 1 || v.name !== 'Main' ? ` · ${v.name}` : ''}
                    {s.archived ? ' (archived)' : ''}
                  </option>
                ))
              )}
            </select>
          </div>
          <div className="space-y-1">
            <span className="text-xs text-muted-foreground">From</span>
            <Input type="datetime-local" value={start} onChange={(e) => setStart(e.target.value)} />
          </div>
          <div className="space-y-1">
            <span className="text-xs text-muted-foreground">Until (blank = still there)</span>
            <Input type="datetime-local" value={end} onChange={(e) => setEnd(e.target.value)} />
          </div>
          <div className="space-y-1">
            <span className="text-xs text-muted-foreground">Why it came off</span>
            <Input value={reason} onChange={(e) => setReason(e.target.value)} />
          </div>
        </div>
        {(save.error || remove.error) && (
          <p className="text-sm text-destructive">{errorMessage(save.error ?? remove.error)}</p>
        )}
        <div className="flex flex-wrap gap-2">
          <Button size="sm" disabled={!start || save.isPending} onClick={() => save.mutate()}>
            {save.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
            Save
          </Button>
          <Button size="sm" variant="outline" onClick={onClose}>
            Cancel
          </Button>
          <Button
            size="sm"
            variant="ghost"
            className="text-destructive ml-auto"
            disabled={remove.isPending}
            onClick={() => {
              if (window.confirm(`Delete this assignment? ${assignment.deviceName}'s images from this period will no longer show on this site.`)) {
                remove.mutate();
              }
            }}
          >
            <Trash2 className="h-4 w-4 mr-2" />
            Delete (made by mistake)
          </Button>
        </div>
      </td>
    </tr>
  );
}
