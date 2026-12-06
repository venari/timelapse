import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Textarea } from '@/components/ui/textarea';
import { Loader2 } from 'lucide-react';
import { manageableTeamIds } from '@/lib/access';
import type { Site, SiteRequest } from '@/types';
import { selectClass } from '@/lib/siteUi';

const NEW_PROJECT = -1;


interface SiteFormProps {
  /** Editing an existing site; omit to create one. */
  site?: Site;
  onDone: (site: Site) => void;
  onCancel: () => void;
}

// Create or edit a site. A new site gets one viewpoint ("Main") ready for a camera.
export function SiteForm({ site, onDone, onCancel }: SiteFormProps) {
  const queryClient = useQueryClient();
  const { data: user } = useQuery({ queryKey: ['auth', 'me'], queryFn: api.getCurrentUser });
  // Staff can create sites in any team, so they need the full list; others pick from their own.
  const { data: allTeams } = useQuery({ queryKey: ['teams'], queryFn: () => api.getTeams(), enabled: !!user?.isStaff });

  const teamChoices = user?.isStaff
    ? (allTeams ?? []).map((t) => ({ id: t.id, name: t.name }))
    : (user?.teams ?? []).filter((t) => manageableTeamIds(user).includes(t.id));

  const [teamId, setTeamId] = useState<number | null>(site?.teamId ?? null);
  const effectiveTeamId = teamId ?? teamChoices[0]?.id ?? null;
  const [projectId, setProjectId] = useState<number | null>(site?.projectId ?? null);
  const [newProjectName, setNewProjectName] = useState('');
  const [name, setName] = useState(site?.name ?? '');
  const [description, setDescription] = useState(site?.description ?? '');
  const [latitude, setLatitude] = useState(site?.latitude?.toString() ?? '');
  const [longitude, setLongitude] = useState(site?.longitude?.toString() ?? '');
  const [archived, setArchived] = useState(site?.archived ?? false);

  const { data: projects } = useQuery({
    queryKey: ['projects', effectiveTeamId],
    queryFn: () => api.getProjects(effectiveTeamId!),
    enabled: effectiveTeamId != null,
  });

  const mutation = useMutation({
    mutationFn: async () => {
      let pid = projectId;
      if (pid === NEW_PROJECT) {
        const project = await api.createProject({ teamId: effectiveTeamId!, name: newProjectName.trim(), description: '' });
        pid = project.id;
      }
      const payload: SiteRequest = {
        teamId: effectiveTeamId!,
        projectId: pid,
        name: name.trim(),
        description,
        latitude: latitude.trim() === '' ? null : Number(latitude),
        longitude: longitude.trim() === '' ? null : Number(longitude),
        archived,
      };
      return site ? api.updateSite(site.id, payload) : api.createSite(payload);
    },
    onSuccess: (saved) => {
      queryClient.invalidateQueries({ queryKey: ['sites'] });
      queryClient.invalidateQueries({ queryKey: ['site', saved.id] });
      queryClient.invalidateQueries({ queryKey: ['projects'] });
      onDone(saved);
    },
  });

  const invalid =
    !name.trim() ||
    effectiveTeamId == null ||
    (projectId === NEW_PROJECT && !newProjectName.trim()) ||
    (latitude.trim() !== '' && isNaN(Number(latitude))) ||
    (longitude.trim() !== '' && isNaN(Number(longitude)));

  return (
    <form
      className="space-y-4"
      onSubmit={(e) => {
        e.preventDefault();
        if (!invalid) mutation.mutate();
      }}
    >
      <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
        {!site && teamChoices.length > 1 && (
          <div className="space-y-2">
            <Label htmlFor="site-team">Team</Label>
            <select
              id="site-team"
              className={selectClass}
              value={effectiveTeamId ?? ''}
              onChange={(e) => {
                setTeamId(Number(e.target.value));
                setProjectId(null);
              }}
            >
              {teamChoices.map((t) => (
                <option key={t.id} value={t.id}>
                  {t.name}
                </option>
              ))}
            </select>
          </div>
        )}
        <div className="space-y-2">
          <Label htmlFor="site-name">Name</Label>
          <Input id="site-name" value={name} onChange={(e) => setName(e.target.value)} placeholder="e.g. Sanderson Pond 1" />
        </div>
        <div className="space-y-2">
          <Label htmlFor="site-project">Project</Label>
          <select
            id="site-project"
            className={selectClass}
            value={projectId ?? ''}
            onChange={(e) => setProjectId(e.target.value === '' ? null : Number(e.target.value))}
          >
            <option value="">No project</option>
            {(projects ?? []).map((p) => (
              <option key={p.id} value={p.id}>
                {p.name}
              </option>
            ))}
            <option value={NEW_PROJECT}>New project…</option>
          </select>
          {projectId === NEW_PROJECT && (
            <Input
              value={newProjectName}
              onChange={(e) => setNewProjectName(e.target.value)}
              placeholder="Project name, e.g. Penlink Flyover"
            />
          )}
        </div>
        <div className="space-y-2">
          <Label htmlFor="site-lat">Latitude</Label>
          <Input id="site-lat" value={latitude} onChange={(e) => setLatitude(e.target.value)} placeholder="-36.85" />
        </div>
        <div className="space-y-2">
          <Label htmlFor="site-lon">Longitude</Label>
          <Input id="site-lon" value={longitude} onChange={(e) => setLongitude(e.target.value)} placeholder="174.76" />
        </div>
      </div>
      <div className="space-y-2">
        <Label htmlFor="site-description">Description</Label>
        <Textarea id="site-description" rows={2} value={description} onChange={(e) => setDescription(e.target.value)} />
      </div>
      {site && (
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={archived} onChange={(e) => setArchived(e.target.checked)} />
          Archived (hidden from the dashboard; history kept)
        </label>
      )}
      {mutation.isError && <p className="text-sm text-destructive">{errorMessage(mutation.error)}</p>}
      <div className="flex gap-2">
        <Button type="submit" disabled={invalid || mutation.isPending}>
          {mutation.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
          {site ? 'Save site' : 'Create site'}
        </Button>
        <Button type="button" variant="outline" onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </form>
  );
}
