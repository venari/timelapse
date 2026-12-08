import { useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';
import { SiteCard } from '@/components/SiteCard';
import { SiteForm } from '@/components/SiteForm';
import { PlacementLine } from '@/components/PlacementLine';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Button } from '@/components/ui/button';
import { Loader2, Plus, Wrench } from 'lucide-react';
import { manageableTeamIds } from '@/lib/access';
import type { Site } from '@/types';

// Sites first: what users care about is the place, not which camera happens to be there. Grouped
// by team (when the user sees more than one) and project. Below, cameras that aren't on any site.
export function Dashboard() {
  const navigate = useNavigate();
  const [creating, setCreating] = useState(false);
  const [showArchived, setShowArchived] = useState(false);

  const { data: user } = useQuery({ queryKey: ['auth', 'me'], queryFn: api.getCurrentUser });
  const { data: sites, isLoading, error } = useQuery({
    queryKey: ['sites', showArchived],
    queryFn: () => api.getSites(showArchived),
    refetchInterval: 60000,
  });
  // Cameras the user's teams own - only used for the "not on a site" list.
  const { data: devices } = useQuery({ queryKey: ['devices'], queryFn: () => api.getDevices(), refetchInterval: 60000 });

  const canCreate = !!user && (user.isStaff || manageableTeamIds(user).length > 0);
  const inMaintenance = (devices ?? []).filter((d) => !d.currentAssignment);

  if (isLoading) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <Loader2 className="h-8 w-8 animate-spin text-primary" />
      </div>
    );
  }

  if (error) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <div className="text-center">
          <h2 className="text-2xl font-bold text-destructive mb-2">Error Loading Sites</h2>
          <p className="text-muted-foreground">{errorMessage(error)}</p>
        </div>
      </div>
    );
  }

  const all = sites ?? [];
  const multiTeam = new Set(all.map((s) => s.teamId)).size > 1;

  // team -> project -> sites, keeping the API's name ordering.
  const groups: { key: string; team: string; project: string | null; sites: Site[] }[] = [];
  for (const site of all) {
    const key = `${site.teamId}:${site.projectId ?? ''}`;
    let group = groups.find((g) => g.key === key);
    if (!group) {
      group = { key, team: site.teamName, project: site.projectName, sites: [] };
      groups.push(group);
    }
    group.sites.push(site);
  }
  groups.sort(
    (a, b) =>
      a.team.localeCompare(b.team) ||
      // Projects first, then the team's ungrouped sites.
      (a.project == null ? 1 : 0) - (b.project == null ? 1 : 0) ||
      (a.project ?? '').localeCompare(b.project ?? '')
  );

  return (
    <div className="container mx-auto py-8 px-4">
      <div className="mb-8 flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="text-4xl font-bold mb-2">Sites</h1>
          <p className="text-muted-foreground">The latest from each monitored site</p>
        </div>
        <div className="flex items-center gap-3">
          <label className="flex items-center gap-2 text-sm text-muted-foreground">
            <input type="checkbox" checked={showArchived} onChange={(e) => setShowArchived(e.target.checked)} />
            Show archived
          </label>
          {canCreate && !creating && (
            <Button onClick={() => setCreating(true)}>
              <Plus className="h-4 w-4 mr-2" />
              New site
            </Button>
          )}
        </div>
      </div>

      {creating && (
        <Card className="mb-8">
          <CardHeader>
            <CardTitle>New site</CardTitle>
          </CardHeader>
          <CardContent>
            <SiteForm onDone={(site) => navigate(`/site/${site.id}`)} onCancel={() => setCreating(false)} />
          </CardContent>
        </Card>
      )}

      {groups.length === 0 ? (
        <div className="text-center py-12">
          <p className="text-muted-foreground">
            {user && !user.isStaff && user.teams.length === 0
              ? "You're not in a team yet - ask whoever set up your account to add you."
              : 'No sites yet.'}
          </p>
        </div>
      ) : (
        <div className="space-y-10">
          {groups.map((group) => (
            <section key={group.key}>
              <h2 className="text-2xl font-semibold mb-4">
                {group.project ?? (groups.length > 1 ? 'Other sites' : null)}
                {multiTeam && <span className="ml-2 text-base font-normal text-muted-foreground">{group.team}</span>}
              </h2>
              <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
                {group.sites.map((site) => (
                  <SiteCard key={site.id} site={site} />
                ))}
              </div>
            </section>
          ))}
        </div>
      )}

      {inMaintenance.length > 0 && (
        <section className="mt-12">
          <h2 className="text-2xl font-semibold mb-1 flex items-center gap-2">
            <Wrench className="h-5 w-5" />
            Not on a site
          </h2>
          <p className="text-sm text-muted-foreground mb-4">
            Cameras in maintenance. Their images only show on their own camera page.
          </p>
          <Card>
            <CardContent className="divide-y p-0">
              {inMaintenance.map((d) => (
                <div key={d.id} className="flex flex-wrap items-center justify-between gap-2 px-6 py-3">
                  <div>
                    <Link to={`/image-view/${d.id}`} className="font-medium hover:underline">
                      {d.name}
                    </Link>
                    <PlacementLine device={d} />
                  </div>
                  {d.ownerTeamName && <span className="text-xs text-muted-foreground">{d.ownerTeamName}</span>}
                </div>
              ))}
            </CardContent>
          </Card>
        </section>
      )}
    </div>
  );
}
