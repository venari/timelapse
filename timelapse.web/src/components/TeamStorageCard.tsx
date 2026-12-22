import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { formatDistanceToNow } from 'date-fns';
import { AlertTriangle, CheckCircle2, HardDrive, Loader2, Pencil, Plus, ShieldCheck, Trash2 } from 'lucide-react';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { selectClass } from '@/lib/siteUi';
import { DescriptorFieldInput } from '@/components/DescriptorFieldInput';
import type { SourceDescriptor, StorageLocation, StorageVerifyResult, TeamStorage } from '@/types';

const PLATFORM = 'Envirocam storage';

// Where a team's photos are stored: its own storage locations (an S3 bucket, an Azure container,
// ...) and which one the team, each project and each site uses. Team admins only - it holds
// credentials. See StorageLocation in the API.
export function TeamStorageCard({ teamId }: { teamId: number }) {
  const queryClient = useQueryClient();
  const storage = useQuery({ queryKey: ['teamStorage', teamId], queryFn: () => api.getTeamStorage(teamId) });
  const providers = useQuery({ queryKey: ['storageProviders'], queryFn: api.getStorageProviders, staleTime: 60_000 });
  // null: no form; 'new': adding; a location: editing it.
  const [editing, setEditing] = useState<StorageLocation | 'new' | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const refresh = () => queryClient.invalidateQueries({ queryKey: ['teamStorage', teamId] });

  const remove = useMutation({
    mutationFn: (id: number) => api.deleteStorageLocation(id),
    onSuccess: () => {
      setNotice(null);
      refresh();
    },
    onError: (e) => setNotice(errorMessage(e)),
  });

  return (
    <Card>
      <CardHeader className="flex flex-row items-start justify-between gap-4 space-y-0">
        <div className="space-y-1.5">
          <CardTitle className="flex items-center gap-2">
            <HardDrive className="h-5 w-5" />
            Photo storage
          </CardTitle>
          <CardDescription>
            Where new photos from this team's cameras are kept - {PLATFORM} unless you add your own (an S3 bucket, an Azure container) and choose it for
            the team, a project or a site. Photos already taken stay where they were stored and keep working.
          </CardDescription>
        </div>
        {editing == null && (
          <Button variant="outline" size="sm" onClick={() => setEditing('new')}>
            <Plus className="h-4 w-4 mr-1" />
            Add storage
          </Button>
        )}
      </CardHeader>
      <CardContent className="space-y-6">
        {storage.isLoading || providers.isLoading ? (
          <Loader2 className="h-5 w-5 animate-spin text-primary" />
        ) : storage.error || providers.error ? (
          <p className="text-sm text-destructive">{errorMessage(storage.error ?? providers.error)}</p>
        ) : (
          storage.data &&
          providers.data && (
            <>
              {editing != null && (
                <StorageForm
                  teamId={teamId}
                  providers={providers.data}
                  location={editing === 'new' ? undefined : editing}
                  onDone={(message) => {
                    setEditing(null);
                    setNotice(message);
                    refresh();
                  }}
                  onCancel={() => setEditing(null)}
                />
              )}
              {notice && <p className="text-sm rounded-md border p-3">{notice}</p>}
              <Locations
                locations={storage.data.locations}
                onEdit={(l) => setEditing(l)}
                onRemove={(l) => {
                  if (confirm(`Remove the storage "${l.name}"? Nothing stored in it is touched.`)) remove.mutate(l.id);
                }}
              />
              <Choices teamId={teamId} storage={storage.data} />
            </>
          )
        )}
      </CardContent>
    </Card>
  );
}

function Locations({
  locations,
  onEdit,
  onRemove,
}: {
  locations: StorageLocation[];
  onEdit: (l: StorageLocation) => void;
  onRemove: (l: StorageLocation) => void;
}) {
  if (locations.length === 0) {
    return <p className="text-sm text-muted-foreground">No storage of your own yet - every photo goes to {PLATFORM}.</p>;
  }
  return (
    <table className="w-full text-sm">
      <tbody>
        {locations.map((l) => (
          <tr key={l.id} className="border-b last:border-0 align-top">
            <td className="py-2 pr-4">
              <div className="font-medium">{l.name}</div>
              <div className="text-xs text-muted-foreground">
                {l.providerName}
                {l.settings.bucket || l.settings.container ? ` · ${l.settings.bucket || l.settings.container}` : ''}
                {l.settings.prefix ? `/${l.settings.prefix.replace(/^\/+|\/+$/g, '')}` : ''}
              </div>
              {l.lastError && (
                <div className="mt-1 flex gap-1.5 text-xs text-destructive">
                  <AlertTriangle className="h-3.5 w-3.5 mt-0.5 shrink-0" />
                  <span>
                    Couldn't store a photo {l.lastErrorAt ? formatDistanceToNow(new Date(l.lastErrorAt), { addSuffix: true }) : ''}: {l.lastError} Cameras
                    keep those photos and send them again - fix the credentials and they'll arrive.
                  </span>
                </div>
              )}
            </td>
            <td className="py-2 pr-4 text-xs text-muted-foreground whitespace-nowrap">
              {l.imageCount.toLocaleString()} photo{l.imageCount === 1 ? '' : 's'}
              {l.verifiedAt && <div>checked {formatDistanceToNow(new Date(l.verifiedAt), { addSuffix: true })}</div>}
            </td>
            <td className="py-2 text-right whitespace-nowrap">
              <Button variant="ghost" size="sm" onClick={() => onEdit(l)}>
                <Pencil className="h-4 w-4" />
                <span className="sr-only">Edit {l.name}</span>
              </Button>
              {l.imageCount === 0 && (
                <Button variant="ghost" size="sm" onClick={() => onRemove(l)}>
                  <Trash2 className="h-4 w-4" />
                  <span className="sr-only">Remove {l.name}</span>
                </Button>
              )}
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

// Which storage the team, its projects and its sites use. A project or site left on "same as"
// follows the level above it.
function Choices({ teamId, storage }: { teamId: number; storage: TeamStorage }) {
  const queryClient = useQueryClient();
  const [error, setError] = useState<string | null>(null);
  const assign = useMutation({
    mutationFn: api.assignStorage,
    onSuccess: () => {
      setError(null);
      queryClient.invalidateQueries({ queryKey: ['teamStorage', teamId] });
    },
    onError: (e) => setError(errorMessage(e)),
  });

  const nameOf = (id: number | null) => (id == null ? PLATFORM : (storage.locations.find((l) => l.id === id)?.name ?? `storage ${id}`));
  const projectEffective = (projectId: number | null) => {
    const project = storage.projects.find((p) => p.id === projectId);
    return project?.storageLocationId ?? storage.teamStorageLocationId;
  };
  const projectName = (projectId: number | null) => storage.projects.find((p) => p.id === projectId)?.name;

  // Overrides only matter once there's something to choose between.
  const anyChosen =
    storage.teamStorageLocationId != null || storage.projects.some((p) => p.storageLocationId != null) || storage.sites.some((s) => s.storageLocationId != null);
  if (storage.locations.length === 0 && !anyChosen) return null;

  const options = storage.locations.map((l) => (
    <option key={l.id} value={l.id}>
      {l.name}
    </option>
  ));
  const parse = (v: string) => (v === '' ? null : Number(v));

  return (
    <div className="space-y-3">
      <h3 className="text-sm font-semibold">Where new photos go</h3>
      {error && <p className="text-sm text-destructive">{error}</p>}
      <div className="grid gap-x-4 gap-y-2 sm:grid-cols-[minmax(0,1fr)_minmax(0,1.2fr)] items-center text-sm">
        <Label htmlFor="storage-team">Whole team</Label>
        <select
          id="storage-team"
          className={selectClass}
          value={storage.teamStorageLocationId ?? ''}
          disabled={assign.isPending}
          onChange={(e) => assign.mutate({ teamId, level: 'team', storageLocationId: parse(e.target.value) })}
        >
          <option value="">{PLATFORM}</option>
          {options}
        </select>

        {storage.projects.map((p) => (
          <ChoiceRow
            key={`p${p.id}`}
            id={`storage-project-${p.id}`}
            label={`Project: ${p.name}`}
            value={p.storageLocationId}
            inherited={`Same as the team (${nameOf(storage.teamStorageLocationId)})`}
            options={options}
            disabled={assign.isPending}
            onChange={(v) => assign.mutate({ teamId, level: 'project', id: p.id, storageLocationId: v })}
          />
        ))}

        {storage.sites.map((s) => {
          const above = s.projectId != null ? `the project` : 'the team';
          return (
            <ChoiceRow
              key={`s${s.id}`}
              id={`storage-site-${s.id}`}
              label={`Site: ${s.name}${projectName(s.projectId) ? ` (${projectName(s.projectId)})` : ''}`}
              value={s.storageLocationId}
              inherited={`Same as ${above} (${nameOf(projectEffective(s.projectId))})`}
              options={options}
              disabled={assign.isPending}
              onChange={(v) => assign.mutate({ teamId, level: 'site', id: s.id, storageLocationId: v })}
            />
          );
        })}
      </div>
      <p className="text-xs text-muted-foreground">
        A camera's photos go to the storage of the site it's at (else its owner team's). Changing this affects new photos only.
      </p>
    </div>
  );
}

function ChoiceRow({
  id,
  label,
  value,
  inherited,
  options,
  disabled,
  onChange,
}: {
  id: string;
  label: string;
  value: number | null;
  inherited: string;
  options: React.ReactNode;
  disabled: boolean;
  onChange: (value: number | null) => void;
}) {
  return (
    <>
      <Label htmlFor={id} className="font-normal">
        {label}
      </Label>
      <select id={id} className={selectClass} value={value ?? ''} disabled={disabled} onChange={(e) => onChange(e.target.value === '' ? null : Number(e.target.value))}>
        <option value="">{inherited}</option>
        {options}
      </select>
    </>
  );
}

function defaultsFor(provider: SourceDescriptor | undefined): Record<string, string> {
  const result: Record<string, string> = {};
  for (const f of provider?.fields ?? []) if (f.default && !f.secret) result[f.key] = f.default;
  return result;
}

// Adding or editing a storage location. Saving checks the credentials with a real write and
// read first (so does "Check connection", without saving).
function StorageForm({
  teamId,
  providers,
  location,
  onDone,
  onCancel,
}: {
  teamId: number;
  providers: SourceDescriptor[];
  location?: StorageLocation;
  onDone: (message: string) => void;
  onCancel: () => void;
}) {
  const [providerType, setProviderType] = useState(location?.provider ?? providers[0]?.type ?? '');
  const provider = providers.find((p) => p.type === providerType);
  const [name, setName] = useState(location?.name ?? '');
  const [settings, setSettings] = useState<Record<string, string>>(() => ({ ...defaultsFor(provider), ...(location?.settings ?? {}) }));
  const [secrets, setSecrets] = useState<Record<string, string>>({});
  const [check, setCheck] = useState<StorageVerifyResult | null>(null);

  const value = (key: string) => settings[key] ?? secrets[key] ?? '';
  const visible = useMemo(
    () =>
      (provider?.fields ?? []).filter((f) => {
        if (!f.showWhen) return true;
        const v = settings[f.showWhen.field] ?? provider?.fields.find((x) => x.key === f.showWhen!.field)?.default ?? '';
        return f.showWhen.values.includes(v);
      }),
    [provider, settings],
  );

  const request = () => ({ teamId, name: name.trim(), provider: providerType, settings, secrets });

  const verify = useMutation({
    mutationFn: () => api.verifyStorage({ ...request(), locationId: location?.id }),
    onSuccess: setCheck,
    onError: (e) => setCheck({ ok: false, message: errorMessage(e), warning: null }),
  });
  const save = useMutation({
    mutationFn: () => (location ? api.updateStorageLocation(location.id, request()) : api.createStorageLocation(request())),
    onSuccess: (result) =>
      onDone(`Saved "${result.location.name}" - the connection checked out.${result.warning ? ` ${result.warning}` : ''}${location ? '' : ' Choose it below to start using it.'}`),
    onError: (e) => setCheck({ ok: false, message: errorMessage(e), warning: null }),
  });
  const busy = verify.isPending || save.isPending;

  return (
    <form
      className="space-y-4 rounded-md border p-4"
      onSubmit={(e) => {
        e.preventDefault();
        save.mutate();
      }}
    >
      <h3 className="text-sm font-semibold">{location ? `Edit ${location.name}` : 'Add storage'}</h3>
      {location && location.imageCount > 0 && (
        <p className="text-xs text-muted-foreground">
          {location.imageCount.toLocaleString()} photos are stored here, so only its name and credentials can change. For somewhere else, add new storage.
        </p>
      )}
      <div className="space-y-2">
        <Label htmlFor="storage-name">Name</Label>
        <Input id="storage-name" value={name} placeholder="e.g. Council S3 bucket" onChange={(e) => setName(e.target.value)} />
      </div>
      <div className="space-y-2">
        <Label htmlFor="storage-provider">Kind of storage</Label>
        <select
          id="storage-provider"
          className={selectClass}
          value={providerType}
          disabled={!!location}
          onChange={(e) => {
            const next = providers.find((p) => p.type === e.target.value);
            setProviderType(e.target.value);
            setSettings(defaultsFor(next));
            setSecrets({});
            setCheck(null);
          }}
        >
          {providers.map((p) => (
            <option key={p.type} value={p.type}>
              {p.name}
            </option>
          ))}
        </select>
        {provider && <p className="text-xs text-muted-foreground">{provider.description}</p>}
      </div>
      {visible.map((field) => (
        <DescriptorFieldInput
          key={field.key}
          field={field}
          value={value(field.key)}
          isSet={!!location?.secretsSet.includes(field.key)}
          onChange={(v) => {
            setCheck(null);
            if (field.secret) setSecrets((s) => ({ ...s, [field.key]: v }));
            else setSettings((s) => ({ ...s, [field.key]: v }));
          }}
          onClear={() => setSecrets((s) => ({ ...s, [field.key]: '' }))}
        />
      ))}
      <p className="text-xs text-muted-foreground flex gap-1.5">
        <ShieldCheck className="h-3.5 w-3.5 mt-0.5 shrink-0" />
        Keys are stored encrypted and never shown again. They need permission to write and read objects; delete isn't needed.
      </p>
      {check && <CheckResult result={check} />}
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={busy || !name.trim()}>
          {save.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
          Check and save
        </Button>
        <Button type="button" variant="outline" disabled={busy} onClick={() => verify.mutate()}>
          {verify.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
          Check connection
        </Button>
        <Button type="button" variant="ghost" disabled={busy} onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </form>
  );
}

function CheckResult({ result }: { result: StorageVerifyResult }) {
  return (
    <div className={`space-y-1 rounded-md border p-3 text-sm ${result.ok ? '' : 'border-destructive/40 bg-destructive/5'}`}>
      <p className="flex gap-2">
        {result.ok ? <CheckCircle2 className="h-4 w-4 mt-0.5 text-green-600 shrink-0" /> : <AlertTriangle className="h-4 w-4 mt-0.5 text-destructive shrink-0" />}
        {result.message}
      </p>
      {result.warning && <p className="text-xs text-amber-800">{result.warning}</p>}
    </div>
  );
}
