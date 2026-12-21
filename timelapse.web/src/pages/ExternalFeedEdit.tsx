import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { format, formatDistanceToNow } from 'date-fns';
import { AlertTriangle, CheckCircle2, Clock, Image as ImageIcon, Loader2, Play, RefreshCw, Trash2 } from 'lucide-react';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Textarea } from '@/components/ui/textarea';
import { selectClass } from '@/lib/siteUi';
import { getImageUrl } from '@/lib/imageUtils';
import { RegionPicker } from '@/components/RegionPicker';
import type { ExternalFeed, ExternalFeedRequest, ExternalFeedTestResult, SourceDescriptor, SourceField } from '@/types';

// One external imagery feed: /team/:teamId/feeds/new to add one, /team/:teamId/feeds/:feedId to
// see and change it. The settings form is built from the source type's own field list (from the
// API), so a new kind of source shows up here without changes to this page.
export function ExternalFeedEdit() {
  const { teamId, feedId } = useParams<{ teamId: string; feedId: string }>();
  const isNew = feedId === 'new' || feedId == null;
  const id = isNew ? undefined : Number(feedId);

  // Not cached for long: the fields come from the API, so an API update (a new field) should show
  // without a full page reload.
  const sources = useQuery({ queryKey: ['feedSources'], queryFn: api.getFeedSources, staleTime: 60_000 });
  const feed = useQuery({
    queryKey: ['externalFeed', id],
    queryFn: () => api.getExternalFeed(id!),
    enabled: id != null,
    // The status panel follows the worker as it polls.
    refetchInterval: 15000,
  });

  if (sources.isLoading || (id != null && feed.isLoading)) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <Loader2 className="h-8 w-8 animate-spin text-primary" />
      </div>
    );
  }
  const error = sources.error ?? feed.error;
  if (error || !sources.data || (id != null && !feed.data)) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <div className="text-center">
          <h2 className="text-2xl font-bold text-destructive mb-2">Error Loading Feed</h2>
          <p className="text-muted-foreground">{errorMessage(error)}</p>
        </div>
      </div>
    );
  }

  return (
    <div className="container mx-auto py-8 px-4 max-w-3xl space-y-6">
      <div>
        <h1 className="text-4xl font-bold mb-2">{feed.data ? feed.data.name : 'Add an external feed'}</h1>
        <p className="text-muted-foreground">
          {feed.data ? (
            <>
              {feed.data.sourceName}
              {feed.data.teamName && <> · <Link to={`/team/${feed.data.teamId}`} className="hover:underline">{feed.data.teamName}</Link></>}
              {' · '}
              <Link to={`/device/${feed.data.deviceId}`} className="text-primary hover:underline">
                Photos
              </Link>
            </>
          ) : (
            'Photos from a source outside your own cameras, fetched on a schedule. The feed appears as a camera: place it on a site, mask it and browse it like any other.'
          )}
        </p>
      </div>
      {feed.data && <FeedStatus feed={feed.data} />}
      {(isNew || feed.data?.canManage) && (
        <FeedForm key={feed.data?.id ?? 'new'} teamId={Number(teamId)} feed={feed.data} sources={sources.data} />
      )}
    </div>
  );
}

function FeedStatus({ feed }: { feed: ExternalFeed }) {
  const queryClient = useQueryClient();
  const pollNow = useMutation({
    mutationFn: () => api.pollExternalFeedNow(feed.id),
    onSuccess: (updated) => queryClient.setQueryData(['externalFeed', feed.id], updated),
  });
  const when = (iso: string | null) =>
    iso ? (
      <span title={format(new Date(iso), 'PPpp')}>{formatDistanceToNow(new Date(iso), { addSuffix: true })}</span>
    ) : (
      <span className="text-muted-foreground">never</span>
    );
  const failing = feed.lastError != null;
  const nextPoll = new Date(feed.nextPollAt);

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          Status
          {feed.retired ? (
            <Badge variant="outline">Camera retired</Badge>
          ) : !feed.enabled ? (
            <Badge variant="outline">Paused</Badge>
          ) : failing ? (
            <Badge variant="destructive">Failing</Badge>
          ) : feed.lastSuccessAt ? (
            <Badge className="bg-green-600 hover:bg-green-600">Working</Badge>
          ) : (
            <Badge variant="secondary">Waiting for first poll</Badge>
          )}
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-4">
        <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-1 text-sm">
          <dt className="text-muted-foreground">Polls every</dt>
          <dd>{describeInterval(feed.pollIntervalS)}</dd>
          <dt className="text-muted-foreground">Last poll</dt>
          <dd>{when(feed.lastPollAt)}</dd>
          <dt className="text-muted-foreground">Last success</dt>
          <dd>{when(feed.lastSuccessAt)}</dd>
          <dt className="text-muted-foreground">Last new photo</dt>
          <dd>{when(feed.lastImageAt)}</dd>
          {feed.lastImageTimeNote && (
            <>
              <dt className="text-muted-foreground">Its time</dt>
              <dd>{feed.lastImageTimeNote}</dd>
            </>
          )}
          {feed.enabled && !feed.retired && (
            <>
              <dt className="text-muted-foreground">Next poll</dt>
              <dd>{nextPoll.getTime() <= Date.now() ? 'any moment' : when(feed.nextPollAt)}</dd>
            </>
          )}
        </dl>
        {feed.clockSuggestion && <ClockHint text={feed.clockSuggestion} />}
        {failing && (
          <div className="flex gap-2 rounded-md border border-destructive/40 bg-destructive/5 p-3 text-sm">
            <AlertTriangle className="h-4 w-4 mt-0.5 text-destructive shrink-0" />
            <div>
              <p>{feed.lastError}</p>
              {feed.consecutiveFailures > 1 && (
                <p className="text-muted-foreground mt-1">
                  {feed.consecutiveFailures} failures in a row - retrying less often until it works again.
                </p>
              )}
            </div>
          </div>
        )}
        {feed.canManage && feed.enabled && !feed.retired && (
          <div className="flex items-center gap-3">
            <Button variant="outline" size="sm" disabled={pollNow.isPending} onClick={() => pollNow.mutate()}>
              {pollNow.isPending ? <Loader2 className="h-4 w-4 mr-2 animate-spin" /> : <RefreshCw className="h-4 w-4 mr-2" />}
              Poll now
            </Button>
            {pollNow.isSuccess && <span className="text-sm text-muted-foreground">Queued - it'll run within about 15 seconds.</span>}
            {pollNow.isError && <span className="text-sm text-destructive">{errorMessage(pollNow.error)}</span>}
          </div>
        )}
      </CardContent>
    </Card>
  );
}

const SECTION_DESCRIPTIONS: Record<string, string> = {
  'Photo time': 'When each photo was taken. By default, when it was fetched - choose another source of time if the photos can be older than that.',
};

const UNITS = [
  { label: 'minutes', seconds: 60 },
  { label: 'hours', seconds: 3600 },
  { label: 'days', seconds: 86400 },
];

function splitInterval(seconds: number): { amount: number; unit: number } {
  for (const u of [...UNITS].reverse()) {
    if (seconds >= u.seconds && seconds % u.seconds === 0) return { amount: seconds / u.seconds, unit: u.seconds };
  }
  return { amount: Math.max(1, Math.round(seconds / 60)), unit: 60 };
}

function describeInterval(seconds: number): string {
  const { amount, unit } = splitInterval(seconds);
  const label = UNITS.find((u) => u.seconds === unit)!.label;
  return `${amount} ${amount === 1 ? label.slice(0, -1) : label}`;
}

function defaultsFor(source: SourceDescriptor | undefined): Record<string, string> {
  const values: Record<string, string> = {};
  for (const f of source?.fields ?? []) if (!f.secret && f.default != null) values[f.key] = f.default;
  return values;
}

function FeedForm({ teamId, feed, sources }: { teamId: number; feed?: ExternalFeed; sources: SourceDescriptor[] }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [name, setName] = useState(feed?.name ?? '');
  const [sourceType, setSourceType] = useState(feed?.sourceType ?? sources[0]?.type ?? '');
  const source = sources.find((s) => s.type === sourceType);
  const [settings, setSettings] = useState<Record<string, string>>(() =>
    feed ? { ...defaultsFor(source), ...feed.settings } : defaultsFor(source)
  );
  const [secrets, setSecrets] = useState<Record<string, string>>({});
  const [clearSecrets, setClearSecrets] = useState<string[]>([]);
  const initial = splitInterval(feed?.pollIntervalS ?? 900);
  const [amount, setAmount] = useState(String(initial.amount));
  const [unit, setUnit] = useState(initial.unit);
  const [enabled, setEnabled] = useState(feed?.enabled ?? true);
  const [test, setTest] = useState<ExternalFeedTestResult | null>(null);
  // A photo to draw areas on: the last Test's, else the feed's latest. Kept when the settings
  // change (unlike the test result), so drawing a box doesn't make the photo vanish.
  const [testSample, setTestSample] = useState<string | null>(null);
  const sampleImage = testSample ?? (feed?.latestImageId ? getImageUrl(feed.latestImageId) : null);

  // Switching source type starts the fields over (with the new type's defaults).
  const switchSource = (type: string) => {
    setSourceType(type);
    setSettings(type === feed?.sourceType ? { ...defaultsFor(sources.find((s) => s.type === type)), ...feed.settings } : defaultsFor(sources.find((s) => s.type === type)));
    setSecrets({});
    setClearSecrets([]);
    setTest(null);
  };
  // A change to the settings makes an earlier test result stale.
  useEffect(() => setTest(null), [settings, secrets, sourceType]);

  const value = (key: string) => settings[key] ?? secrets[key] ?? '';
  const visibleFields = useMemo(
    () =>
      (source?.fields ?? []).filter(
        (f) => !f.showWhen || f.showWhen.values.some((v) => v.toLowerCase() === (settings[f.showWhen!.field] ?? '').toLowerCase())
      ),
    [source, settings]
  );

  const sections = [...new Set(visibleFields.map((f) => f.section).filter((x): x is string => !!x))];
  const renderField = (field: SourceField) => (
    <FieldInput
      key={field.key}
      field={field}
      sampleImage={sampleImage}
      value={value(field.key)}
      isSet={!!feed?.secretsSet.includes(field.key) && !clearSecrets.includes(field.key) && sourceType === feed?.sourceType}
      onChange={(v) => (field.secret ? setSecrets((s) => ({ ...s, [field.key]: v })) : setSettings((s) => ({ ...s, [field.key]: v })))}
      onClear={() => {
        setClearSecrets((c) => [...c, field.key]);
        setSecrets((s) => ({ ...s, [field.key]: '' }));
      }}
    />
  );

  const intervalS = Math.round(Number(amount) * unit);
  const minInterval = source?.minPollIntervalS ?? 60;
  const intervalError =
    !Number.isFinite(intervalS) || intervalS <= 0
      ? 'Enter how often to poll.'
      : intervalS < minInterval
        ? `At least ${describeInterval(minInterval)}.`
        : intervalS > 7 * 86400
          ? 'At most 7 days.'
          : null;

  const request = (): ExternalFeedRequest => ({
    teamId,
    name: name.trim(),
    sourceType,
    // Only the fields that apply - a password left over from another auth type isn't sent.
    settings: Object.fromEntries(visibleFields.filter((f) => !f.secret).map((f) => [f.key, settings[f.key] ?? ''])),
    secrets: Object.fromEntries(visibleFields.filter((f) => f.secret && secrets[f.key]).map((f) => [f.key, secrets[f.key]])),
    clearSecrets,
    pollIntervalS: intervalS,
    enabled,
  });

  const save = useMutation({
    mutationFn: () => (feed ? api.updateExternalFeed(feed.id, request()) : api.createExternalFeed(request())),
    onSuccess: (saved) => {
      queryClient.setQueryData(['externalFeed', saved.id], saved);
      queryClient.invalidateQueries({ queryKey: ['externalFeeds'] });
      queryClient.invalidateQueries({ queryKey: ['devices'] });
      queryClient.invalidateQueries({ queryKey: ['team', teamId] });
      setSecrets({});
      setClearSecrets([]);
      if (!feed) navigate(`/team/${teamId}/feeds/${saved.id}`, { replace: true });
    },
  });
  const runTest = useMutation({
    mutationFn: () => api.testExternalFeed({ ...request(), feedId: feed?.id }),
    onSuccess: (result) => {
      setTest(result);
      if (result.preview) setTestSample(result.preview);
    },
    onError: (e) => setTest({ ok: false, error: errorMessage(e) }),
  });
  const remove = useMutation({
    mutationFn: () => api.deleteExternalFeed(feed!.id),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['externalFeeds'] });
      queryClient.invalidateQueries({ queryKey: ['devices'] });
      navigate(`/team/${teamId}`);
    },
  });

  return (
    <form
      className="space-y-6"
      onSubmit={(e) => {
        e.preventDefault();
        if (!intervalError && name.trim()) save.mutate();
      }}
    >
      <Card>
        <CardHeader>
          <CardTitle>Feed</CardTitle>
        </CardHeader>
        <CardContent className="space-y-4">
          <div className="space-y-2">
            <Label htmlFor="feed-name">Name</Label>
            <Input id="feed-name" value={name} onChange={(e) => setName(e.target.value)} placeholder="e.g. Harbour webcam" />
            <p className="text-xs text-muted-foreground">Also the name of the feed's camera.</p>
          </div>
          <div className="space-y-2">
            <Label htmlFor="feed-source">Source type</Label>
            <select id="feed-source" className={selectClass} value={sourceType} onChange={(e) => switchSource(e.target.value)}>
              {sources.map((s) => (
                <option key={s.type} value={s.type}>
                  {s.name}
                </option>
              ))}
            </select>
            {source && <p className="text-xs text-muted-foreground">{source.description}</p>}
          </div>
          <div className="space-y-2">
            <Label htmlFor="feed-interval">Poll every</Label>
            <div className="flex gap-2 max-w-xs">
              <Input id="feed-interval" type="number" min={1} step="any" value={amount} onChange={(e) => setAmount(e.target.value)} />
              <select className={selectClass} value={unit} onChange={(e) => setUnit(Number(e.target.value))} aria-label="Interval unit">
                {UNITS.map((u) => (
                  <option key={u.seconds} value={u.seconds}>
                    {u.label}
                  </option>
                ))}
              </select>
            </div>
            {intervalError ? (
              <p className="text-sm text-destructive">{intervalError}</p>
            ) : (
              <p className="text-xs text-muted-foreground">A photo is only stored when it has changed since the last one.</p>
            )}
          </div>
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} />
            Polling on (untick to pause the feed without losing its settings)
          </label>
        </CardContent>
      </Card>

      {source && (
        <Card>
          <CardHeader>
            <CardTitle>Connection</CardTitle>
            <CardDescription>Passwords, tokens and keys are stored encrypted and never shown again.</CardDescription>
          </CardHeader>
          <CardContent className="space-y-4">
            {visibleFields.filter((f) => !f.section).map(renderField)}

            <div className="flex items-center gap-3 pt-2">
              <Button type="button" variant="outline" disabled={runTest.isPending} onClick={() => runTest.mutate()}>
                {runTest.isPending ? <Loader2 className="h-4 w-4 mr-2 animate-spin" /> : <Play className="h-4 w-4 mr-2" />}
                Test
              </Button>
              <span className="text-xs text-muted-foreground">Fetches once with these settings. Nothing is saved.</span>
            </div>
            {test && <TestResult result={test} />}
          </CardContent>
        </Card>
      )}

      {/* The source's other sections (e.g. "Photo time"), each its own card, in the order the
          source lists them. */}
      {sections.map((section) => (
        <Card key={section}>
          <CardHeader>
            <CardTitle>{section}</CardTitle>
            {SECTION_DESCRIPTIONS[section] && <CardDescription>{SECTION_DESCRIPTIONS[section]}</CardDescription>}
          </CardHeader>
          <CardContent className="space-y-4">{visibleFields.filter((f) => f.section === section).map(renderField)}</CardContent>
        </Card>
      ))}

      {save.isError && <p className="text-sm text-destructive">{errorMessage(save.error)}</p>}
      {save.isSuccess && feed && <p className="text-sm text-green-700">Saved.</p>}
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={!name.trim() || !!intervalError || !source || save.isPending}>
          {save.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
          {feed ? 'Save' : 'Add feed'}
        </Button>
        <Button type="button" variant="outline" onClick={() => navigate(feed ? `/device/${feed.deviceId}` : `/team/${teamId}`)}>
          {feed ? 'Back to photos' : 'Cancel'}
        </Button>
        {feed && (
          <Button
            type="button"
            variant="ghost"
            className="ml-auto text-destructive hover:text-destructive"
            disabled={remove.isPending}
            onClick={() =>
              window.confirm(`Remove the feed "${feed.name}"? Polling stops. Its camera and photos are kept, retired.`) && remove.mutate()
            }
          >
            <Trash2 className="h-4 w-4 mr-2" />
            Remove feed
          </Button>
        )}
      </div>
      {remove.isError && <p className="text-sm text-destructive">{errorMessage(remove.error)}</p>}
    </form>
  );
}

function FieldInput({
  field,
  sampleImage,
  value,
  isSet,
  onChange,
  onClear,
}: {
  field: SourceField;
  sampleImage: string | null;
  value: string;
  isSet: boolean;
  onChange: (value: string) => void;
  onClear: () => void;
}) {
  const id = `feed-field-${field.key}`;
  let input;
  if (field.type === 'Select') {
    input = (
      <select id={id} className={selectClass} value={value} onChange={(e) => onChange(e.target.value)}>
        {!field.required && !field.default && <option value="">-</option>}
        {(field.options ?? []).map((o) => (
          <option key={o.value} value={o.value}>
            {o.label}
          </option>
        ))}
      </select>
    );
  } else if (field.type === 'Region') {
    input = sampleImage ? (
      <RegionPicker imageUrl={sampleImage} value={value} onChange={onChange} />
    ) : (
      <p className="text-sm text-muted-foreground rounded-md border border-dashed p-3">
        Press <strong>Test</strong> (under Connection) to fetch a sample photo, then draw the box on it.
      </p>
    );
  } else if (field.type === 'TextArea') {
    input = <Textarea id={id} rows={3} value={value} placeholder={field.placeholder ?? undefined} onChange={(e) => onChange(e.target.value)} />;
  } else {
    const type = field.type === 'Password' ? 'password' : field.type === 'Number' ? 'number' : field.type === 'Url' ? 'url' : 'text';
    input = (
      <Input
        id={id}
        type={type}
        value={value}
        autoComplete={field.secret ? 'new-password' : 'off'}
        placeholder={isSet ? '•••••••• saved - leave blank to keep' : (field.placeholder ?? undefined)}
        onChange={(e) => onChange(e.target.value)}
      />
    );
  }
  return (
    <div className="space-y-2">
      <Label htmlFor={id}>
        {field.label}
        {/* A select with a default always has a value - not "optional" in any useful sense. */}
        {!field.required && !(field.type === 'Select' && field.default) && <span className="text-muted-foreground font-normal"> (optional)</span>}
      </Label>
      {input}
      {field.help && <p className="text-xs text-muted-foreground">{field.help}</p>}
      {field.secret && isSet && !field.required && (
        <button type="button" className="text-xs text-muted-foreground underline" onClick={onClear}>
          Remove the saved value
        </button>
      )}
    </div>
  );
}

function TestResult({ result }: { result: ExternalFeedTestResult }) {
  if (!result.ok) {
    return (
      <div className="flex gap-2 rounded-md border border-destructive/40 bg-destructive/5 p-3 text-sm">
        <AlertTriangle className="h-4 w-4 mt-0.5 text-destructive shrink-0" />
        <p>{result.error}</p>
      </div>
    );
  }
  return (
    <div className="rounded-md border p-3 text-sm space-y-3">
      <p className="flex items-center gap-2">
        <CheckCircle2 className="h-4 w-4 text-green-600" />
        {result.imageCount ? (
          <>
            Got a {result.width}×{result.height} image ({Math.round((result.bytes ?? 0) / 1024)} KB) in {result.elapsedMs} ms
            {result.capturedAt && <>, taken {format(new Date(result.capturedAt), 'PPpp')}</>}.
          </>
        ) : (
          <>Connected, but there was nothing to fetch{result.note ? ` (${result.note})` : ''}.</>
        )}
      </p>
      {result.time && result.imageCount ? <TestTime time={result.time} /> : null}
      {result.preview ? (
        <img src={result.preview} alt="What the feed returned" className="max-w-full rounded border" />
      ) : (
        result.imageCount ? (
          <p className="flex items-center gap-2 text-muted-foreground">
            <ImageIcon className="h-4 w-4" /> No preview available.
          </p>
        ) : null
      )}
    </div>
  );
}

function TestTime({ time }: { time: NonNullable<ExternalFeedTestResult['time']> }) {
  const stamped = format(new Date(time.utc), 'PPpp');
  if (time.source === 'overlay' && time.clockSuggestion) {
    return (
      <div className="space-y-2">
        <p>
          {time.fromImage ? (
            <>
              Time read from the photo: <code className="rounded bg-muted px-1">{time.textRead}</code> - stored as {stamped} (your time).
            </>
          ) : (
            time.note
          )}
        </p>
        <ClockHint text={time.clockSuggestion} />
      </div>
    );
  }
  if (time.source === 'overlay') {
    return time.fromImage ? (
      <p className="flex items-start gap-2">
        <CheckCircle2 className="h-4 w-4 mt-0.5 text-green-600 shrink-0" />
        <span>
          Time read from the photo: <code className="rounded bg-muted px-1">{time.textRead}</code> - stored as {stamped} (your time).
        </span>
      </p>
    ) : (
      <p className="flex items-start gap-2">
        <AlertTriangle className="h-4 w-4 mt-0.5 text-amber-600 shrink-0" />
        <span>{time.note}</span>
      </p>
    );
  }
  return (
    <p className="text-muted-foreground">
      Would be stored as {stamped} ({time.source === 'source' ? "the server's own time for it" : 'when it was fetched'}).
    </p>
  );
}

// A suggested clock correction (see ClockSuggestion in the API) - advice, never applied for you.
function ClockHint({ text }: { text: string }) {
  return (
    <div className="flex gap-2 rounded-md border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900">
      <Clock className="h-4 w-4 mt-0.5 shrink-0" />
      <p>{text}</p>
    </div>
  );
}
