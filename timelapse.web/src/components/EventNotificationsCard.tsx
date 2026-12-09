import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Loader2 } from 'lucide-react';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Button } from '@/components/ui/button';
import type { EventSubscriptionMode, TeamEventSubscription } from '@/types';

const MODES: { value: EventSubscriptionMode; label: string }[] = [
  { value: 'None', label: 'Off' },
  { value: 'All', label: 'All events' },
  { value: 'Sites', label: 'Only some sites' },
];

// Account page: which new events to be emailed about, per team. Anchored at #notifications - the
// emails' "change your notification settings" link lands on the account page.
export function EventNotificationsCard() {
  const { data: teams, isLoading, error } = useQuery({
    queryKey: ['eventSubscriptions'],
    queryFn: api.getEventSubscriptions,
  });

  // The emails link to /account#notifications - bring this card into view once it has loaded.
  useEffect(() => {
    if (teams && window.location.hash === '#notifications') {
      document.getElementById('notifications')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    }
  }, [teams]);

  return (
    <Card id="notifications">
      <CardHeader>
        <CardTitle className="text-lg">Event notifications</CardTitle>
        <CardDescription>
          Get an email, with pictures, when someone records a new event in your teams - for every site, or just the ones
          you choose. You won't be emailed about events you record yourself.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-6">
        {isLoading && <Loader2 className="h-5 w-5 animate-spin text-muted-foreground" />}
        {error && <p className="text-sm text-destructive">{errorMessage(error)}</p>}
        {teams && teams.length === 0 && (
          <p className="text-sm text-muted-foreground">You're not in any teams yet, so there's nothing to be notified about.</p>
        )}
        {teams?.map((team) => (
          <TeamSubscriptionForm key={team.teamId} team={team} />
        ))}
      </CardContent>
    </Card>
  );
}

function TeamSubscriptionForm({ team }: { team: TeamEventSubscription }) {
  const queryClient = useQueryClient();
  const [mode, setMode] = useState<EventSubscriptionMode>(team.mode);
  const [siteIds, setSiteIds] = useState<number[]>(team.siteIds);

  const save = useMutation({
    mutationFn: () => api.setEventSubscription(team.teamId, mode, mode === 'Sites' ? siteIds : []),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['eventSubscriptions'] }),
  });

  const sameSites = [...siteIds].sort().join(',') === [...team.siteIds].sort().join(',');
  const dirty = mode !== team.mode || (mode === 'Sites' && !sameSites);
  const noSitesChosen = mode === 'Sites' && siteIds.length === 0;
  const name = `event-notifications-${team.teamId}`;

  const toggleSite = (id: number) =>
    setSiteIds((ids) => (ids.includes(id) ? ids.filter((s) => s !== id) : [...ids, id]));

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault();
        if (!noSitesChosen) save.mutate();
      }}
      className="space-y-3"
    >
      <fieldset className="space-y-2">
        <legend className="text-sm font-medium mb-1">{team.teamName}</legend>
        <div className="flex flex-wrap gap-x-5 gap-y-2">
          {MODES.map((m) => (
            <label key={m.value} className="flex items-center gap-2 text-sm cursor-pointer">
              <input
                type="radio"
                name={name}
                value={m.value}
                checked={mode === m.value}
                onChange={() => setMode(m.value)}
                disabled={m.value === 'Sites' && team.sites.length === 0}
                className="h-4 w-4 accent-primary"
              />
              {m.label}
            </label>
          ))}
        </div>
      </fieldset>

      {mode === 'Sites' && (
        <div className="ml-6 space-y-1.5">
          {team.sites.map((site) => (
            <label key={site.id} className="flex items-center gap-2 text-sm cursor-pointer">
              <input
                type="checkbox"
                checked={siteIds.includes(site.id)}
                onChange={() => toggleSite(site.id)}
                className="h-4 w-4 accent-primary"
              />
              {site.name}
              {site.archived && <span className="text-muted-foreground">(archived)</span>}
            </label>
          ))}
          {noSitesChosen && <p className="text-sm text-muted-foreground">Choose at least one site.</p>}
        </div>
      )}

      {save.error && <p className="text-sm text-destructive">{errorMessage(save.error)}</p>}
      {save.isSuccess && !dirty && <p className="text-sm text-green-700">Saved.</p>}
      {dirty && (
        <Button type="submit" size="sm" disabled={save.isPending || noSitesChosen}>
          {save.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
          Save
        </Button>
      )}
    </form>
  );
}
