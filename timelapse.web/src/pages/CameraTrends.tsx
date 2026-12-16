import { useEffect, useMemo, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { format, formatDistanceToNow } from 'date-fns';
import { AlertOctagon, AlertTriangle, ArrowLeft, CheckCircle2, Loader2, Moon, OctagonX } from 'lucide-react';
import { Area, ComposedChart, Line, ResponsiveContainer, Tooltip, XAxis, YAxis, CartesianGrid } from 'recharts';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Tabs, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Switch } from '@/components/ui/switch';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import type { TrendsDevice } from '@/types';
import {
  DAY, HOUR, MINUTE, backlogStatus, buildModel, dayKey, delayStatus, expectedImages, fmtDuration, imageStatus,
  nextBucket, offMode, settledEnd, type DeviceSummary, type Gap, type Status, type TrendsModel,
} from '@/lib/trends';

// Camera trends: how the cameras the user's teams own (Venari staff: all of them) have been doing
// over a range - photos per hour and per day against what their settings should produce, battery,
// how long uploads took to arrive, and gaps where nothing arrived or nothing was recorded. The
// successor to the old DeviceTrends page; the API does the bucketing (TrendsController).

const PRESETS = [
  { key: '24h', label: '24 hours', ms: DAY },
  { key: '7d', label: '7 days', ms: 7 * DAY },
  { key: '30d', label: '30 days', ms: 30 * DAY },
  { key: '90d', label: '90 days', ms: 90 * DAY },
] as const;
const DEFAULT_PRESET = '7d';
const MAX_HOURLY = 31 * DAY;
const MAX_RANGE_DAYS = 366;
const GAP_OPTIONS = [30, 60, 180, 720];

// Status colours (fixed; never reused for anything else on the page). "ok" is a quiet blue so the
// problems stand out in a grid that's mostly fine.
const FILL: Record<Status, string> = {
  ok: '#9dc8f7',
  warning: '#fbb315',
  serious: '#f18a59',
  critical: '#dc3c3d',
  idle: '#e7e7e7',
  untracked: 'repeating-linear-gradient(45deg, #e7e7e7 0 1px, #ffffff 1px 4px)',
};
const TINT: Record<Status, string> = {
  ok: 'transparent',
  warning: 'rgba(251,179,21,0.30)',
  serious: 'rgba(241,138,89,0.35)',
  critical: 'rgba(220,60,61,0.30)',
  idle: '#efefef',
  untracked: 'transparent',
};
const SERIES = '#257de0';
const SERIES_BAND = '#cce3fd';

type Metric = 'images' | 'imageDelay' | 'telemetryDelay' | 'backlog';
const METRICS: { key: Metric; label: string; legend: Partial<Record<Status, string>> }[] = [
  {
    key: 'images', label: 'Photos',
    legend: { ok: 'On target (90%+)', warning: '50-90%', serious: 'Under 50%', critical: 'None', idle: 'None expected', untracked: 'No data yet' },
  },
  {
    key: 'imageDelay', label: 'Photo upload delay',
    legend: { ok: 'Within sync period', warning: 'Up to 1 h', serious: '1-6 h', critical: 'Over 6 h', untracked: 'Not recorded' },
  },
  {
    key: 'telemetryDelay', label: 'Telemetry upload delay',
    legend: { ok: 'Within sync period', warning: 'Up to 1 h', serious: '1-6 h', critical: 'Over 6 h', untracked: 'Not recorded' },
  },
  {
    key: 'backlog', label: 'Photos waiting on camera',
    legend: { ok: '0-2', warning: '3-10', serious: '11-50', critical: 'Over 50', untracked: 'No telemetry' },
  },
];

function StatusIcon({ status, className = 'h-4 w-4' }: { status: Status; className?: string }) {
  switch (status) {
    case 'critical':
      return <OctagonX className={className} style={{ color: FILL.critical }} aria-hidden />;
    case 'serious':
      return <AlertOctagon className={className} style={{ color: FILL.serious }} aria-hidden />;
    case 'warning':
      return <AlertTriangle className={className} style={{ color: '#b07d00' }} aria-hidden />;
    case 'idle':
      return <Moon className={className} style={{ color: '#666' }} aria-hidden />;
    default:
      return <CheckCircle2 className={className} style={{ color: '#0aac23' }} aria-hidden />;
  }
}

// --- Range, from the URL so a view can be shared or bookmarked ---

interface Range {
  preset: string | null;
  fromMs: number;
  toMs: number;
  // Custom: local dates, inclusive.
  fromDate: string;
  toDate: string;
}

function readRange(params: URLSearchParams): Range {
  const fromDate = params.get('from');
  const toDate = params.get('to');
  if (fromDate && toDate && /^\d{4}-\d{2}-\d{2}$/.test(fromDate) && /^\d{4}-\d{2}-\d{2}$/.test(toDate)) {
    const f = new Date(`${fromDate}T00:00:00`);
    const t = new Date(`${toDate}T00:00:00`);
    t.setDate(t.getDate() + 1);
    const toMs = Math.min(t.getTime(), Date.now());
    if (!isNaN(f.getTime()) && toMs > f.getTime()) {
      return { preset: null, fromMs: f.getTime(), toMs, fromDate, toDate };
    }
  }
  const preset = PRESETS.find((p) => p.key === params.get('range')) ?? PRESETS.find((p) => p.key === DEFAULT_PRESET)!;
  // Rounded so the query key (and cache) holds still between renders; refetched every 5 minutes.
  const toMs = Math.ceil(Date.now() / (5 * MINUTE)) * 5 * MINUTE;
  const fromMs = Math.floor((toMs - preset.ms) / HOUR) * HOUR;
  return { preset: preset.key, fromMs, toMs, fromDate: dayKey(fromMs), toDate: dayKey(toMs - 1) };
}

export function CameraTrends() {
  const [params, setParams] = useSearchParams();
  const range = readRange(params);
  const includeRetired = params.get('retired') === '1';
  const minGap = Number(params.get('gap')) || GAP_OPTIONS[0];
  const team = params.get('team') ?? 'all';
  const bucket: 'hour' | 'day' = range.toMs - range.fromMs <= MAX_HOURLY ? 'hour' : 'day';
  const tz = Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC';

  const update = (changes: Record<string, string | null>) => {
    const next = new URLSearchParams(params);
    for (const [k, v] of Object.entries(changes)) {
      if (v === null) next.delete(k);
      else next.set(k, v);
    }
    setParams(next, { replace: true });
  };

  const { data: user } = useQuery({ queryKey: ['auth', 'me'], queryFn: api.getCurrentUser });

  const { data, isLoading, isFetching, error } = useQuery({
    queryKey: ['trends', range.fromMs, range.toMs, bucket, tz, includeRetired, minGap],
    queryFn: () =>
      api.getTrends({
        from: new Date(range.fromMs).toISOString(),
        to: new Date(range.toMs).toISOString(),
        bucket, tz, includeRetired, minGapMinutes: minGap,
      }),
    refetchInterval: range.preset ? 5 * MINUTE : false,
    placeholderData: keepPreviousData,
  });

  const model = useMemo(() => (data ? buildModel(data) : null), [data]);

  const teams = useMemo(() => {
    const m = new Map<number, string>();
    for (const d of data?.devices ?? []) if (d.ownerTeamId != null) m.set(d.ownerTeamId, d.ownerTeamName ?? `Team ${d.ownerTeamId}`);
    return [...m.entries()].sort((a, b) => a[1].localeCompare(b[1]));
  }, [data]);

  const summaries = (model?.summaries ?? []).filter((s) => team === 'all' || String(s.device.ownerTeamId) === team);
  const shownIds = new Set(summaries.map((s) => s.device.id));

  return (
    <div className="container mx-auto py-8 px-4">
      <div className="mb-6">
        <Link to="/cameras" className="mb-2 inline-flex items-center gap-1 text-sm text-muted-foreground hover:underline">
          <ArrowLeft className="h-4 w-4" /> Cameras
        </Link>
        <h1 className="text-4xl font-bold mb-2">Camera trends</h1>
        <p className="text-muted-foreground">
          Photos, battery, upload delays and gaps for {user?.isStaff ? 'every camera' : 'the cameras your teams own'}
        </p>
      </div>

      {/* Filters: one row, above everything they affect. */}
      <div className="mb-6 flex flex-wrap items-end gap-4">
        <Tabs
          value={range.preset ?? 'custom'}
          onValueChange={(v) => {
            if (v === 'custom') update({ range: null, from: range.fromDate, to: range.toDate });
            else update({ range: v === DEFAULT_PRESET ? null : v, from: null, to: null });
          }}
        >
          <TabsList className="h-auto flex-wrap">
            {PRESETS.map((p) => (
              <TabsTrigger key={p.key} value={p.key}>{p.label}</TabsTrigger>
            ))}
            <TabsTrigger value="custom">Dates…</TabsTrigger>
          </TabsList>
        </Tabs>
        {!range.preset && (
          <CustomDates range={range} onChange={(from, to) => update({ range: null, from, to })} />
        )}
        {teams.length > 1 && (
          <div className="space-y-1">
            <Label className="text-xs text-muted-foreground">Team</Label>
            <Select value={team} onValueChange={(v) => update({ team: v === 'all' ? null : v })}>
              <SelectTrigger className="w-48"><SelectValue /></SelectTrigger>
              <SelectContent>
                <SelectItem value="all">All teams</SelectItem>
                {teams.map(([id, name]) => <SelectItem key={id} value={String(id)}>{name}</SelectItem>)}
              </SelectContent>
            </Select>
          </div>
        )}
        <div className="space-y-1">
          <Label className="text-xs text-muted-foreground">Report gaps over</Label>
          <Select value={String(minGap)} onValueChange={(v) => update({ gap: v === String(GAP_OPTIONS[0]) ? null : v })}>
            <SelectTrigger className="w-32"><SelectValue /></SelectTrigger>
            <SelectContent>
              {GAP_OPTIONS.map((m) => <SelectItem key={m} value={String(m)}>{fmtDuration(m * 60)}</SelectItem>)}
            </SelectContent>
          </Select>
        </div>
        <div className="flex items-center gap-2 pb-2">
          <Switch id="trends-retired" checked={includeRetired} onCheckedChange={(v) => update({ retired: v ? '1' : null })} />
          <Label htmlFor="trends-retired">Include retired</Label>
        </div>
        {isFetching && <Loader2 className="mb-2 h-5 w-5 animate-spin text-muted-foreground" aria-label="Updating" />}
      </div>

      <p className="mb-6 text-sm text-muted-foreground">
        {format(range.fromMs, 'EEE d MMM yyyy HH:mm')} to {format(range.toMs, 'EEE d MMM yyyy HH:mm')} ({tz})
        {bucket === 'day' && ' · per day (hourly detail covers up to 31 days)'}
      </p>

      {isLoading ? (
        <div className="flex items-center justify-center min-h-[300px]">
          <Loader2 className="h-8 w-8 animate-spin text-primary" />
        </div>
      ) : error ? (
        <div className="text-center py-12">
          <h2 className="text-2xl font-bold text-destructive mb-2">Couldn't load trends</h2>
          <p className="text-muted-foreground">{errorMessage(error)}</p>
        </div>
      ) : model && summaries.length === 0 ? (
        <p className="text-center py-12 text-muted-foreground">No cameras to show</p>
      ) : model ? (
        <div className="space-y-8">
          <ArrivalNote model={model} shownIds={shownIds} />
          <SummaryTable summaries={summaries} />
          <HeatmapCard model={model} summaries={summaries} />
          <DailyTable model={model} summaries={summaries} />
          <BatteryMultiples model={model} summaries={summaries} />
          <GapsCard model={model} shownIds={shownIds} minGap={minGap} />
          <p className="text-xs text-muted-foreground">
            "Expected" photos use each camera's current settings (photo interval, night sleep, service/hibernate/power-off
            modes); a camera whose settings changed during the range will look short or over on one side of the change.
          </p>
        </div>
      ) : null}
    </div>
  );
}

// Upload delays and upload gaps need arrival times, which older rows (before 2026-12) lack.
function ArrivalNote({ model, shownIds }: { model: TrendsModel; shownIds: Set<number> }) {
  const names = new Map(model.summaries.map((s) => [s.device.id, s.device.name]));
  const rows = model.arrivalTracking.filter((a) => shownIds.has(a.deviceId));
  if (rows.length === 0) return null;
  return (
    <div className="rounded border bg-muted/40 px-4 py-3 text-sm text-muted-foreground">
      Upload delays and upload gaps need arrival times, which aren't recorded for older uploads:
      <ul className="mt-1 list-disc pl-5">
        {rows.map((a) => (
          <li key={a.deviceId}>
            {names.get(a.deviceId)}:{' '}
            {a.from === null ? 'none in this range' : `from ${format(a.from, 'EEE d MMM HH:mm')} on`}
          </li>
        ))}
      </ul>
    </div>
  );
}

function CustomDates({ range, onChange }: { range: Range; onChange: (from: string, to: string) => void }) {
  const [from, setFrom] = useState(range.fromDate);
  const [to, setTo] = useState(range.toDate);
  const today = dayKey(Date.now());
  const days = (Date.parse(to) - Date.parse(from)) / DAY + 1;
  const invalid = !from || !to || days < 1 || days > MAX_RANGE_DAYS;
  return (
    <form
      className="flex flex-wrap items-end gap-2"
      onSubmit={(e) => {
        e.preventDefault();
        if (!invalid) onChange(from, to);
      }}
    >
      <div className="space-y-1">
        <Label htmlFor="trends-from" className="text-xs text-muted-foreground">From</Label>
        <Input id="trends-from" type="date" value={from} max={today} onChange={(e) => setFrom(e.target.value)} className="w-40" />
      </div>
      <div className="space-y-1">
        <Label htmlFor="trends-to" className="text-xs text-muted-foreground">To</Label>
        <Input id="trends-to" type="date" value={to} min={from} max={today} onChange={(e) => setTo(e.target.value)} className="w-40" />
      </div>
      <button
        type="submit"
        disabled={invalid}
        className="h-10 rounded-md border px-4 text-sm hover:bg-muted disabled:opacity-50"
        title={invalid ? `Pick up to ${MAX_RANGE_DAYS} days` : undefined}
      >
        Show
      </button>
    </form>
  );
}

// Wide grids open scrolled to the newest end, where attention usually is.
function useScrolledToEnd<T extends HTMLElement>(dep: unknown) {
  const ref = useRef<T>(null);
  useEffect(() => {
    if (ref.current) ref.current.scrollLeft = ref.current.scrollWidth;
  }, [dep]);
  return ref;
}

// --- Summary: one row per camera ---

function SummaryTable({ summaries }: { summaries: DeviceSummary[] }) {
  const sorted = [...summaries].sort(
    (a, b) => ['critical', 'serious', 'warning', 'ok', 'idle', 'untracked'].indexOf(a.status) - ['critical', 'serious', 'warning', 'ok', 'idle', 'untracked'].indexOf(b.status)
      || a.device.name.localeCompare(b.device.name),
  );
  return (
    <Card>
      <CardHeader>
        <CardTitle>Summary</CardTitle>
      </CardHeader>
      <CardContent className="overflow-x-auto">
        <table className="w-full text-sm tabular-nums">
          <thead>
            <tr className="border-b text-left text-xs text-muted-foreground">
              <th className="py-2 pr-4 font-medium min-w-[9rem]">Camera</th>
              <th className="py-2 pr-4 font-medium min-w-[16rem]">Needs attention</th>
              <th className="py-2 pr-4 font-medium text-right">Photos</th>
              <th className="py-2 pr-4 font-medium text-right">Per day</th>
              <th className="py-2 pr-4 font-medium text-right">Battery now / low</th>
              <th className="py-2 pr-4 font-medium text-right" title="Change in the daily lowest battery level, per day">Daily low trend</th>
              <th className="py-2 pr-4 font-medium text-right" title="Time from taking a photo to it reaching the server: median / 95% / worst">Photo upload delay</th>
              <th className="py-2 pr-4 font-medium text-right" title="Time from recording a reading to it reaching the server: median / worst">Telemetry delay</th>
              <th className="py-2 font-medium text-right">Last seen</th>
            </tr>
          </thead>
          <tbody>
            {sorted.map((s) => (
              <SummaryRow key={s.device.id} s={s} />
            ))}
          </tbody>
        </table>
      </CardContent>
    </Card>
  );
}

function SummaryRow({ s }: { s: DeviceSummary }) {
  const d = s.device;
  const mode = offMode(d);
  const pct = s.expectedImages && s.expectedImages >= 1 ? Math.round((s.images / s.expectedImages) * 100) : null;
  return (
    <tr className="border-b align-top last:border-0">
      <td className="py-2 pr-4">
        <Link to={`/telemetry/${d.id}`} className="font-medium hover:underline">{d.name}</Link>
        <div className="text-xs text-muted-foreground">
          {[d.shortDescription, d.ownerTeamName, d.retired ? 'Retired' : null, mode].filter(Boolean).join(' · ')}
        </div>
        {s.dataFromMs && (
          <div className="text-xs text-muted-foreground">Data from {format(s.dataFromMs, 'd MMM HH:mm')}</div>
        )}
      </td>
      <td className="py-2 pr-4">
        {s.issues.length === 0 ? (
          <span className="inline-flex items-center gap-1.5">
            <StatusIcon status={s.status} /> {mode ? `${mode} mode` : 'Nothing'}
          </span>
        ) : (
          <ul className="space-y-0.5">
            {s.issues.map((i) => (
              <li key={i.text} className="flex items-center gap-1.5">
                <StatusIcon status={i.status} /> {i.text}
              </li>
            ))}
          </ul>
        )}
      </td>
      <td className="py-2 pr-4 text-right whitespace-nowrap">
        {s.images.toLocaleString()}
        {pct !== null && <span className="text-muted-foreground"> / {Math.round(s.expectedImages!).toLocaleString()} ({pct}%)</span>}
      </td>
      <td className="py-2 pr-4 text-right">{s.imagesPerDay.toFixed(s.imagesPerDay < 10 ? 1 : 0)}</td>
      <td className="py-2 pr-4 text-right whitespace-nowrap" title={s.batteryFromVoltage ? 'Worked out from battery voltage' : undefined}>
        {s.batteryNow != null ? `${Math.round(s.batteryNow)}%` : '-'} / {s.batteryLow != null ? `${Math.round(s.batteryLow)}%` : '-'}
      </td>
      <td className="py-2 pr-4 text-right whitespace-nowrap">
        {s.dailyLowTrend == null ? '-' : `${s.dailyLowTrend > 0 ? '+' : s.dailyLowTrend < 0 ? '−' : ''}${Math.abs(s.dailyLowTrend).toFixed(1)}%/day`}
      </td>
      <td className="py-2 pr-4 text-right whitespace-nowrap">
        {s.imageDelay
          ? `${fmtDuration(s.imageDelay.medianS)} / ${fmtDuration(s.imageDelay.p95S)} / ${fmtDuration(s.imageDelay.maxS)}`
          : '-'}
      </td>
      <td className="py-2 pr-4 text-right whitespace-nowrap">
        {s.telemetryDelay ? `${fmtDuration(s.telemetryDelay.medianS)} / ${fmtDuration(s.telemetryDelay.maxS)}` : '-'}
      </td>
      <td className="py-2 text-right whitespace-nowrap" title={d.lastSeenAt ? format(new Date(d.lastSeenAt), 'd MMM yyyy HH:mm') : undefined}>
        {d.lastSeenAt ? formatDistanceToNow(new Date(d.lastSeenAt), { addSuffix: true }) : 'Never'}
      </td>
    </tr>
  );
}

// --- Heatmap: cameras x hours (or days), one metric at a time ---

interface Cell {
  status: Status;
  lines: string[];
}

function cellFor(model: TrendsModel, d: TrendsDevice, start: number, metric: Metric): Cell {
  const end = Math.min(nextBucket(start, model.bucket), model.toMs);
  const from = Math.max(start, model.fromMs);
  const img = model.images.get(d.id)?.get(start);
  const tel = model.telemetry.get(d.id)?.get(start);
  const count = img?.count ?? 0;
  const first = model.firstData.get(d.id);
  if (first === undefined || start < first) return { status: 'untracked', lines: ['No data yet in this range'] };
  const expected = expectedImages(d, from, settledEnd(d, end));
  const lines = [
    `${count} photo${count === 1 ? '' : 's'}${expected != null && expected >= 0.5 ? ` of ${Math.round(expected)} expected` : ''}`,
  ];
  if (img?.receivedCount) lines.push(`Photo upload delay: median ${fmtDuration(img.medianDelayS)}, worst ${fmtDuration(img.maxDelayS)}`);
  if (tel?.receivedCount) lines.push(`Telemetry delay: median ${fmtDuration(tel.medianDelayS)}, worst ${fmtDuration(tel.maxDelayS)}`);
  if (tel?.maxPendingImages != null) lines.push(`Up to ${tel.maxPendingImages} photos waiting on the camera`);
  if (tel?.batteryPercentAvg != null) lines.push(`Battery ${Math.round(tel.batteryPercentMin ?? tel.batteryPercentAvg)}-${Math.round(tel.batteryPercentMax ?? tel.batteryPercentAvg)}%`);
  if (!tel) lines.push('No telemetry');

  let status: Status;
  switch (metric) {
    case 'images':
      status = imageStatus(count, expected);
      break;
    case 'imageDelay':
      status = img?.receivedCount ? delayStatus(d, img.maxDelayS) : 'untracked';
      break;
    case 'telemetryDelay':
      status = tel?.receivedCount ? delayStatus(d, tel.maxDelayS) : 'untracked';
      break;
    case 'backlog':
      status = backlogStatus(tel?.maxPendingImages);
      break;
  }
  return { status, lines };
}

function HeatmapCard({ model, summaries }: { model: TrendsModel; summaries: DeviceSummary[] }) {
  const [metric, setMetric] = useState<Metric>('images');
  const [hover, setHover] = useState<{ name: string; start: number; cell: Cell } | null>(null);
  const meta = METRICS.find((m) => m.key === metric)!;
  const cols = model.starts.length;
  const cellMin = model.bucket === 'hour' ? 5 : 10;
  const hourly = model.bucket === 'hour';

  // Day headers: label spans for each local day (hourly) or every Nth day (daily).
  const groups = useMemo(() => {
    const out: { label: string; col: number; span: number }[] = [];
    model.starts.forEach((s, i) => {
      const label = hourly ? format(s, 'EEE d MMM') : format(s, 'MMM yyyy');
      const last = out[out.length - 1];
      if (last && last.label === label) last.span++;
      else out.push({ label, col: i + 1, span: 1 });
    });
    return out;
  }, [model.starts, hourly]);

  // Every cell for this metric, worked out once rather than on each hover.
  const cells = useMemo(
    () => new Map(summaries.map((s) => [s.device.id, model.starts.map((start) => cellFor(model, s.device, start, metric))])),
    [model, summaries, metric],
  );

  const scroller = useScrolledToEnd<HTMLDivElement>(model);
  const grid = { display: 'grid', gridTemplateColumns: `repeat(${cols}, minmax(${cellMin}px, 1fr))`, columnGap: hourly ? 0 : 2 };

  return (
    <Card>
      <CardHeader className="flex flex-row flex-wrap items-center justify-between gap-4 space-y-0">
        <CardTitle>{hourly ? 'Hour by hour' : 'Day by day'}</CardTitle>
        <Tabs value={metric} onValueChange={(v) => setMetric(v as Metric)}>
          <TabsList className="flex-wrap h-auto">
            {METRICS.map((m) => <TabsTrigger key={m.key} value={m.key}>{m.label}</TabsTrigger>)}
          </TabsList>
        </Tabs>
      </CardHeader>
      <CardContent>
        <div className="flex">
          {/* Camera names, fixed while the cells scroll */}
          <div className="shrink-0 pr-2 text-sm">
            <div className="h-6" />
            {summaries.map((s) => (
              <div key={s.device.id} className="flex h-7 items-center truncate max-w-[10rem]" title={s.device.name}>
                {s.device.name}
              </div>
            ))}
          </div>
          <div ref={scroller} className="min-w-0 flex-1 overflow-x-auto" onMouseLeave={() => setHover(null)}>
            <div style={{ minWidth: cols * cellMin }}>
              <div style={grid} className="h-6 text-xs text-muted-foreground">
                {groups.map((g) => (
                  <div key={g.col} style={{ gridColumn: `${g.col} / span ${g.span}` }} className="truncate border-l border-[#c2c2c2] pl-1">
                    {g.span * cellMin >= 40 ? g.label : ''}
                  </div>
                ))}
              </div>
              {summaries.map((s) => (
                <div key={s.device.id} style={grid} className="h-7 py-0.5" role="row" aria-label={s.device.name}>
                  {model.starts.map((start, i) => {
                    const cell = cells.get(s.device.id)![i];
                    const midnight = hourly && new Date(start).getHours() === 0;
                    const label = format(start, hourly ? 'EEE d MMM HH:mm' : 'EEE d MMM');
                    return (
                      <div
                        key={start}
                        role="gridcell"
                        aria-label={`${s.device.name}, ${label}: ${cell.lines.join('; ')}`}
                        title={`${s.device.name}, ${label}\n${cell.lines.join('\n')}`}
                        onMouseEnter={() => setHover({ name: s.device.name, start, cell })}
                        style={{
                          background: FILL[cell.status],
                          borderLeft: midnight ? '2px solid #fff' : undefined,
                          outline: hover && hover.start === start && hover.name === s.device.name ? '2px solid #191919' : undefined,
                          outlineOffset: -1,
                        }}
                        className={hourly ? '' : 'rounded-sm'}
                      />
                    );
                  })}
                </div>
              ))}
            </div>
          </div>
        </div>
        {/* Hover readout (cells are too small for their own labels) */}
        <div className="mt-3 min-h-[2.5rem] text-sm" aria-live="polite">
          {hover ? (
            <>
              <span className="font-medium">{hover.name}</span>
              <span className="text-muted-foreground"> · {format(hover.start, hourly ? 'EEE d MMM, HH:mm' : 'EEE d MMM')}</span>
              <div className="text-muted-foreground">{hover.cell.lines.join(' · ')}</div>
            </>
          ) : (
            <span className="text-muted-foreground">Point at a cell for its figures</span>
          )}
        </div>
        <Legend items={meta.legend} />
      </CardContent>
    </Card>
  );
}

function Legend({ items }: { items: Partial<Record<Status, string>> }) {
  return (
    <div className="mt-2 flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted-foreground">
      {(Object.entries(items) as [Status, string][]).map(([status, label]) => (
        <span key={status} className="inline-flex items-center gap-1.5">
          <span className="inline-block h-3 w-3 rounded-sm border border-black/10" style={{ background: FILL[status] }} />
          {label}
        </span>
      ))}
    </div>
  );
}

// --- Photos per day: the numbers behind the grid ---

function DailyTable({ model, summaries }: { model: TrendsModel; summaries: DeviceSummary[] }) {
  const days = useMemo(() => {
    const out: number[] = [];
    const d = new Date(model.fromMs);
    d.setHours(0, 0, 0, 0);
    while (d.getTime() < model.toMs) {
      out.push(d.getTime());
      d.setDate(d.getDate() + 1);
    }
    return out;
  }, [model.fromMs, model.toMs]);

  const counts = useMemo(() => {
    const m = new Map<number, Map<string, number>>();
    for (const [deviceId, buckets] of model.images) {
      const perDay = new Map<string, number>();
      for (const [start, b] of buckets) perDay.set(dayKey(start), (perDay.get(dayKey(start)) ?? 0) + b.count);
      m.set(deviceId, perDay);
    }
    return m;
  }, [model.images]);
  const scroller = useScrolledToEnd<HTMLDivElement>(model);

  return (
    <Card>
      <CardHeader>
        <CardTitle>Photos per day</CardTitle>
      </CardHeader>
      <CardContent>
        <div ref={scroller} className="overflow-x-auto">
        <table className="text-sm tabular-nums">
          <thead>
            <tr className="border-b text-xs text-muted-foreground">
              <th className="sticky left-0 bg-card py-2 pr-4 text-left font-medium">Camera</th>
              {days.map((d) => (
                <th key={d} className="px-2 py-2 text-right font-medium whitespace-nowrap">
                  {format(d, days.length > 14 ? 'd/M' : 'EEE d')}
                </th>
              ))}
              <th className="px-2 py-2 text-right font-medium">Total</th>
            </tr>
          </thead>
          <tbody>
            {summaries.map((s) => {
              const perDay = counts.get(s.device.id);
              return (
                <tr key={s.device.id} className="border-b last:border-0">
                  <td className="sticky left-0 bg-card py-1.5 pr-4 whitespace-nowrap">{s.device.name}</td>
                  {days.map((d) => {
                    const first = model.firstData.get(s.device.id);
                    if (first === undefined || nextBucket(d, 'day') <= first) {
                      return <td key={d} className="px-2 py-1.5 text-right text-muted-foreground" title="No data yet in this range">-</td>;
                    }
                    const n = perDay?.get(dayKey(d)) ?? 0;
                    const expected = expectedImages(s.device, Math.max(d, model.fromMs, first), settledEnd(s.device, Math.min(nextBucket(d, 'day'), model.toMs)));
                    const status = imageStatus(n, expected);
                    return (
                      <td
                        key={d}
                        className="px-2 py-1.5 text-right"
                        style={{ background: TINT[status] }}
                        title={expected != null && expected >= 0.5 ? `${n} of ${Math.round(expected)} expected` : `${n}`}
                      >
                        {n}
                      </td>
                    );
                  })}
                  <td className="px-2 py-1.5 text-right font-medium">{s.images.toLocaleString()}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
        </div>
        <p className="mt-2 text-xs text-muted-foreground">Shaded days are short of what the camera's settings should produce (same bands as the grid above).</p>
      </CardContent>
    </Card>
  );
}

// --- Battery: one small chart per camera, same scale ---

function BatteryMultiples({ model, summaries }: { model: TrendsModel; summaries: DeviceSummary[] }) {
  const [unit, setUnit] = useState<'percent' | 'volts'>('percent');
  const ticks = useMemo(() => {
    const span = model.toMs - model.fromMs;
    const step = span <= 2 * DAY ? 6 * HOUR : span <= 16 * DAY ? DAY : span <= 100 * DAY ? 7 * DAY : 30 * DAY;
    const out: number[] = [];
    const d = new Date(model.fromMs);
    d.setHours(step < DAY ? Math.ceil(d.getHours() / 6) * 6 : 24, 0, 0, 0);
    for (let t = d.getTime(); t <= model.toMs; t += step) out.push(t);
    return out;
  }, [model.fromMs, model.toMs]);
  const tickFormat = model.toMs - model.fromMs <= 2 * DAY ? 'HH:mm' : 'd MMM';

  return (
    <Card>
      <CardHeader className="flex flex-row flex-wrap items-center justify-between gap-4 space-y-0">
        <CardTitle>Battery</CardTitle>
        <Tabs value={unit} onValueChange={(v) => setUnit(v as 'percent' | 'volts')}>
          <TabsList>
            <TabsTrigger value="percent">Percent</TabsTrigger>
            <TabsTrigger value="volts">Volts</TabsTrigger>
          </TabsList>
        </Tabs>
      </CardHeader>
      <CardContent>
        <p className="mb-4 text-xs text-muted-foreground">
          Line: {model.bucket === 'hour' ? 'hourly' : 'daily'} average. Band: lowest to highest in each {model.bucket}.
          ESP32 percentages are worked out from voltage.
        </p>
        <div className="grid grid-cols-1 gap-6 md:grid-cols-2 xl:grid-cols-3">
          {summaries.map((s) => {
            const raw = [...(model.telemetry.get(s.device.id)?.entries() ?? [])]
              .sort((a, b) => a[0] - b[0])
              .map(([t, b]) =>
                unit === 'percent'
                  ? { t, avg: b.batteryPercentAvg, band: b.batteryPercentAvg != null ? [b.batteryPercentMin ?? b.batteryPercentAvg, b.batteryPercentMax ?? b.batteryPercentAvg] : null }
                  : { t, avg: b.voltageAvgMv != null ? b.voltageAvgMv / 1000 : null, band: b.voltageAvgMv != null ? [(b.voltageMinMv ?? b.voltageAvgMv) / 1000, (b.voltageMaxMv ?? b.voltageAvgMv) / 1000] : null },
              )
              .filter((r) => r.avg != null);
            // Break the line where readings stop for more than two buckets, rather than drawing
            // straight across a time the camera was off.
            const step = model.bucket === 'hour' ? HOUR : DAY;
            const rows = raw.flatMap((r, i) =>
              i > 0 && r.t - raw[i - 1].t > 2 * step ? [{ t: raw[i - 1].t + step, avg: null, band: null }, r] : [r],
            );
            return (
              <div key={s.device.id}>
                <div className="mb-1 flex items-baseline justify-between gap-2 text-sm">
                  <span className="font-medium truncate">{s.device.name}</span>
                  <span className="text-xs text-muted-foreground tabular-nums whitespace-nowrap">
                    {s.batteryNow != null ? `now ${Math.round(s.batteryNow)}%` : ''}
                    {s.batteryLow != null ? ` · low ${Math.round(s.batteryLow)}%` : ''}
                    {s.dailyLowTrend != null ? ` · ${s.dailyLowTrend >= 0 ? '+' : '−'}${Math.abs(s.dailyLowTrend).toFixed(1)}%/day` : ''}
                  </span>
                </div>
                {rows.length === 0 ? (
                  <div className="flex h-36 items-center justify-center rounded border border-dashed text-xs text-muted-foreground">
                    No battery readings
                  </div>
                ) : (
                  <ResponsiveContainer width="100%" height={144}>
                    <ComposedChart data={rows} margin={{ top: 4, right: 8, bottom: 0, left: 0 }}>
                      <CartesianGrid stroke="#e7e7e7" vertical={false} />
                      <XAxis
                        dataKey="t" type="number" scale="time" domain={[model.fromMs, model.toMs]} ticks={ticks}
                        tickFormatter={(v) => format(v, tickFormat)} tick={{ fontSize: 11, fill: '#666' }}
                        stroke="#c2c2c2" tickLine={false}
                      />
                      <YAxis
                        domain={unit === 'percent' ? [0, 100] : ['auto', 'auto']} tick={{ fontSize: 11, fill: '#666' }}
                        tickFormatter={(v) => (unit === 'percent' ? `${v}%` : `${Number(v).toFixed(2)}`)}
                        stroke="#c2c2c2" tickLine={false} axisLine={false} width={44}
                      />
                      <Tooltip
                        labelFormatter={(v) => format(Number(v), 'EEE d MMM HH:mm')}
                        formatter={(value, name) => {
                          const fmt = (n: number) => (unit === 'percent' ? `${Math.round(n)}%` : `${n.toFixed(2)} V`);
                          if (Array.isArray(value)) return [`${fmt(Number(value[0]))} to ${fmt(Number(value[1]))}`, 'Range'];
                          return [fmt(Number(value)), name === 'avg' ? 'Average' : String(name)];
                        }}
                      />
                      <Area dataKey="band" stroke="none" fill={SERIES_BAND} fillOpacity={0.8} isAnimationActive={false} connectNulls={false} />
                      <Line dataKey="avg" stroke={SERIES} strokeWidth={2} dot={false} isAnimationActive={false} connectNulls={false} />
                    </ComposedChart>
                  </ResponsiveContainer>
                )}
              </div>
            );
          })}
        </div>
      </CardContent>
    </Card>
  );
}

// --- Gaps: stretches with no uploads, or no readings at all ---

function GapsCard({ model, shownIds, minGap }: { model: TrendsModel; shownIds: Set<number>; minGap: number }) {
  const [showExpected, setShowExpected] = useState(false);
  const [showAll, setShowAll] = useState(false);
  const names = new Map(model.summaries.map((s) => [s.device.id, s.device.name]));
  const mine = model.gaps.filter((g) => shownIds.has(g.deviceId));
  const expectedCount = mine.filter((g) => g.expected).length;
  const gaps = mine.filter((g) => showExpected || !g.expected);
  const LIMIT = 100;
  const shown = showAll ? gaps : gaps.slice(0, LIMIT);

  return (
    <Card>
      <CardHeader className="flex flex-row flex-wrap items-center justify-between gap-4 space-y-0">
        <div>
          <CardTitle>Gaps over {fmtDuration(minGap * 60)}</CardTitle>
          <p className="mt-1 text-sm text-muted-foreground">
            <b>No uploads</b>: nothing reached the server from the camera. <b>Not recording</b>: the camera recorded no
            telemetry at all (off, flat or crashed) - its readings would have been uploaded later otherwise.
          </p>
        </div>
        {expectedCount > 0 && (
          <div className="flex items-center gap-2">
            <Switch id="trends-expected-gaps" checked={showExpected} onCheckedChange={setShowExpected} />
            <Label htmlFor="trends-expected-gaps">Show {expectedCount} expected (night sleep, off modes)</Label>
          </div>
        )}
      </CardHeader>
      <CardContent className="overflow-x-auto">
        {gaps.length === 0 ? (
          <p className="py-4 text-sm text-muted-foreground">No gaps{expectedCount > 0 ? ' apart from expected ones' : ''}</p>
        ) : (
          <table className="w-full text-sm tabular-nums">
            <thead>
              <tr className="border-b text-left text-xs text-muted-foreground">
                <th className="py-2 pr-4 font-medium">Camera</th>
                <th className="py-2 pr-4 font-medium">What</th>
                <th className="py-2 pr-4 font-medium">From</th>
                <th className="py-2 pr-4 font-medium">To</th>
                <th className="py-2 pr-4 font-medium text-right">Length</th>
                <th className="py-2 font-medium">Note</th>
              </tr>
            </thead>
            <tbody>
              {shown.map((g: Gap) => (
                <tr key={`${g.kind}-${g.deviceId}-${g.startMs}`} className="border-b last:border-0" style={{ color: g.expected ? '#666' : undefined }}>
                  <td className="py-1.5 pr-4 whitespace-nowrap">
                    <Link to={`/telemetry/${g.deviceId}`} className="hover:underline">{names.get(g.deviceId)}</Link>
                  </td>
                  <td className="py-1.5 pr-4 whitespace-nowrap">
                    <span className="inline-flex items-center gap-1.5">
                      <StatusIcon status={g.expected ? 'idle' : g.kind === 'recording' || g.ongoing ? 'serious' : 'warning'} />
                      {g.kind === 'upload' ? 'No uploads' : 'Not recording'}
                    </span>
                  </td>
                  <td className="py-1.5 pr-4 whitespace-nowrap">
                    {g.startsBeforeRange ? 'Before ' : ''}
                    {format(g.startMs, 'EEE d MMM HH:mm')}
                  </td>
                  <td className="py-1.5 pr-4 whitespace-nowrap">{g.ongoing ? 'Still nothing' : g.open ? 'End of range' : format(g.endMs, 'EEE d MMM HH:mm')}</td>
                  <td className="py-1.5 pr-4 text-right whitespace-nowrap">
                    {g.startsBeforeRange || g.open ? 'at least ' : ''}
                    {fmtDuration((g.endMs - g.startMs) / 1000)}
                  </td>
                  <td className="py-1.5 whitespace-nowrap">{g.expectedWhy ?? ''}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        {gaps.length > LIMIT && !showAll && (
          <button className="mt-3 text-sm underline" onClick={() => setShowAll(true)}>
            Show all {gaps.length}
          </button>
        )}
      </CardContent>
    </Card>
  );
}
