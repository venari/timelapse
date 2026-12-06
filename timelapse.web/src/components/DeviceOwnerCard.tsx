import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Button } from '@/components/ui/button';
import { Loader2 } from 'lucide-react';
import { selectClass } from '@/lib/siteUi';
import type { Device } from '@/types';

// Staff only: which team owns this camera (sees its config, telemetry, logs and every image, and
// can put it on that team's sites). Separate from the form below - it saves on its own.
export function DeviceOwnerCard({ device }: { device: Device }) {
  const queryClient = useQueryClient();
  const { data: teams } = useQuery({ queryKey: ['teams'], queryFn: () => api.getTeams() });
  const [teamId, setTeamId] = useState<number | null>(device.ownerTeamId ?? null);

  const save = useMutation({
    mutationFn: () => api.setDeviceOwner(device.id, teamId),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['device'] });
      queryClient.invalidateQueries({ queryKey: ['devices'] });
      queryClient.invalidateQueries({ queryKey: ['teams'] });
    },
  });

  return (
    <Card className="mb-6 border-dashed">
      <CardHeader>
        <CardTitle>Owner team</CardTitle>
        <CardDescription>
          Venari staff only. The owner team manages the camera itself and can put it on its sites. To lend it to another
          team's site, keep the owner and assign it from that site's page.
        </CardDescription>
      </CardHeader>
      <CardContent className="flex flex-wrap items-center gap-2">
        <select
          className={`${selectClass} max-w-xs`}
          value={teamId ?? ''}
          onChange={(e) => setTeamId(e.target.value === '' ? null : Number(e.target.value))}
        >
          <option value="">No team (staff only)</option>
          {(teams ?? []).map((t) => (
            <option key={t.id} value={t.id}>
              {t.name}
            </option>
          ))}
        </select>
        <Button
          type="button"
          variant="outline"
          disabled={save.isPending || teamId === (device.ownerTeamId ?? null)}
          onClick={() => save.mutate()}
        >
          {save.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
          Change owner
        </Button>
        {save.isError && <p className="text-sm text-destructive w-full">{errorMessage(save.error)}</p>}
        {save.isSuccess && <p className="text-sm text-green-700 w-full">Saved.</p>}
      </CardContent>
    </Card>
  );
}
