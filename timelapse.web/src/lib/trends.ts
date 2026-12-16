import { format } from 'date-fns';
import type { Trends, TrendsDevice, TrendsGap, TrendsImageBucket, TrendsTelemetryBucket } from '@/types';

// Calculations behind the camera trends page (pages/CameraTrends.tsx). "Expected" always uses
// the camera's *current* settings (photo interval, night sleep, modes) - the API doesn't keep a
// history of them - so a camera whose interval changed mid-range will look short or over on one
// side of the change.

export const MINUTE = 60 * 1000;
export const HOUR = 60 * MINUTE;
export const DAY = 24 * HOUR;

// Status bands, in order of severity. "idle" = nothing expected (night sleep, power-off mode);
// "untracked" = no data to judge by (e.g. arrival times from before they were recorded).
export type Status = 'ok' | 'warning' | 'serious' | 'critical' | 'idle' | 'untracked';

export const STATUS_ORDER: Status[] = ['critical', 'serious', 'warning', 'ok', 'idle', 'untracked'];

export function worst(...statuses: Status[]): Status {
  for (const s of STATUS_ORDER) if (statuses.includes(s)) return s;
  return 'untracked';
}

// A camera in one of these modes isn't expected to take photos, so shortfalls aren't flagged.
export function offMode(d: TrendsDevice): string | null {
  if (d.powerOff) return 'Power off';
  if (d.hibernateMode) return 'Hibernate';
  if (d.service) return 'Service';
  return null;
}

// Whether the camera is in its photo-taking hours at this instant (always, unless it sleeps at
// night). Daytime hours are the camera's local wall-clock hours, by its fixed UTC offset.
export function isAwake(d: TrendsDevice, ms: number): boolean {
  if (!d.sleepDuringNight) return true;
  const h = new Date(ms + d.utcOffsetMinutes * MINUTE).getUTCHours();
  const { daytimeStartsAtH: s, daytimeEndsAtH: e } = d;
  return s <= e ? h >= s && h < e : h >= s || h < e;
}

// Photos the camera should have taken in [startMs, endMs); null in an off mode.
export function expectedImages(d: TrendsDevice, startMs: number, endMs: number): number | null {
  if (offMode(d)) return null;
  const perMs = 1 / (Math.max(1, d.cameraIntervalS) * 1000);
  let total = 0;
  for (let t = Math.floor(startMs / HOUR) * HOUR; t < endMs; t += HOUR) {
    const overlap = Math.min(endMs, t + HOUR) - Math.max(startMs, t);
    if (overlap > 0 && isAwake(d, t)) total += overlap * perMs;
  }
  return total;
}

// Photos taken in the last sync period or so may not have been uploaded yet, so leave that
// stretch out of what's expected by now.
export function settledEnd(d: TrendsDevice, endMs: number): number {
  const lag = (Math.max(d.autoSyncPeriodS, d.cameraIntervalS) + 120) * 1000;
  return Math.min(endMs, Date.now() - lag);
}

export function imageStatus(count: number, expected: number | null): Status {
  if (expected === null || expected < 0.5) return count > 0 ? 'ok' : 'idle';
  const ratio = count / expected;
  if (ratio >= 0.9) return 'ok';
  if (ratio >= 0.5) return 'warning';
  if (ratio > 0) return 'serious';
  return 'critical';
}

// Upload delay: fine up to twice the camera's sync period (at least 10 minutes) - a photo can wait
// that long for the next upload by design.
export function delayStatus(d: TrendsDevice, seconds: number | null | undefined): Status {
  if (seconds == null) return 'untracked';
  const fine = Math.max(600, 2 * d.autoSyncPeriodS);
  if (seconds <= fine) return 'ok';
  if (seconds <= 3600) return 'warning';
  if (seconds <= 6 * 3600) return 'serious';
  return 'critical';
}

// Photos waiting on the camera (the most it reported in the bucket).
export function backlogStatus(pending: number | null | undefined): Status {
  if (pending == null) return 'untracked';
  if (pending <= 2) return 'ok';
  if (pending <= 10) return 'warning';
  if (pending <= 50) return 'serious';
  return 'critical';
}

export function batteryStatus(percent: number | null | undefined): Status {
  if (percent == null) return 'untracked';
  if (percent < 10) return 'critical';
  if (percent < 20) return 'serious';
  if (percent < 35) return 'warning';
  return 'ok';
}

// Bucket starts across the range: local hours, or local midnights for day buckets (matching the
// API's date_trunc in the viewer's time zone).
export function bucketStarts(fromMs: number, toMs: number, bucket: 'hour' | 'day'): number[] {
  const out: number[] = [];
  const d = new Date(fromMs);
  if (bucket === 'hour') d.setMinutes(0, 0, 0);
  else d.setHours(0, 0, 0, 0);
  while (d.getTime() < toMs) {
    out.push(d.getTime());
    if (bucket === 'hour') d.setHours(d.getHours() + 1);
    else d.setDate(d.getDate() + 1);
  }
  return out;
}

export function nextBucket(ms: number, bucket: 'hour' | 'day'): number {
  const d = new Date(ms);
  if (bucket === 'hour') d.setHours(d.getHours() + 1);
  else d.setDate(d.getDate() + 1);
  return d.getTime();
}

export const dayKey = (ms: number) => format(new Date(ms), 'yyyy-MM-dd');

export interface Gap {
  deviceId: number;
  kind: 'upload' | 'recording';
  // Clipped to the range.
  startMs: number;
  endMs: number;
  startsBeforeRange: boolean;
  // Nothing since, up to the end of the range.
  open: boolean;
  // Open, and the range runs to now: still going.
  ongoing: boolean;
  // The camera's night sleep covers it (or it's in an off mode) - not a fault.
  expected: boolean;
  expectedWhy: string | null;
}

function classifyGap(d: TrendsDevice, kind: Gap['kind'], g: TrendsGap, fromMs: number, toMs: number): Gap {
  const rawStart = Date.parse(g.start);
  const rawEnd = g.end ? Date.parse(g.end) : toMs;
  const startMs = Math.max(rawStart, fromMs);
  const endMs = Math.min(rawEnd, toMs);
  let expected = false;
  let expectedWhy: string | null = null;
  const mode = offMode(d);
  if (mode) {
    expected = true;
    expectedWhy = `${mode} mode`;
  } else if (d.sleepDuringNight) {
    // Allow a wake/sync period either side: the last upload before sleeping and the first after
    // waking needn't line up with the hour.
    const margin = (Math.max(d.autoSyncPeriodS, d.cameraIntervalS) + 600) * 1000;
    const s = rawStart + margin;
    const e = rawEnd - margin;
    let awake = false;
    if (e <= s) awake = isAwake(d, (rawStart + rawEnd) / 2);
    else for (let t = s; t <= e && !awake; t += 5 * MINUTE) awake = isAwake(d, t);
    if (!awake) {
      expected = true;
      expectedWhy = 'Night sleep';
    }
  }
  return {
    deviceId: g.deviceId, kind, startMs, endMs,
    startsBeforeRange: rawStart < fromMs, open: !g.end, ongoing: !g.end && toMs >= Date.now() - 15 * MINUTE,
    expected, expectedWhy,
  };
}

export interface DeviceSummary {
  device: TrendsDevice;
  // First photo or reading in the range, when that's well after its start (a camera new to
  // service): counts and expectations run from here.
  dataFromMs: number | null;
  images: number;
  expectedImages: number | null;
  imagesPerDay: number;
  imageStatus: Status;
  batteryNow: number | null;
  batteryLow: number | null;
  batteryFromVoltage: boolean;
  // Change in the daily low, % per day (least squares over whole days); null under 3 days.
  dailyLowTrend: number | null;
  imageDelay: { medianS: number | null; p95S: number | null; maxS: number | null; count: number } | null;
  telemetryDelay: { medianS: number | null; p95S: number | null; maxS: number | null; count: number } | null;
  uploadGaps: Gap[];
  recordingGaps: Gap[];
  issues: { status: Status; text: string }[];
  status: Status;
}

export interface TrendsModel {
  fromMs: number;
  toMs: number;
  bucket: 'hour' | 'day';
  starts: number[];
  images: Map<number, Map<number, TrendsImageBucket>>;
  telemetry: Map<number, Map<number, TrendsTelemetryBucket>>;
  summaries: DeviceSummary[];
  // Each camera's first bucket with any photo or reading in the range; absent: none at all.
  // Buckets before it read as "no data yet" (a camera new to service), not as missing photos.
  firstData: Map<number, number>;
  gaps: Gap[];
  // Cameras with rows from before ReceivedAt was recorded: where their arrival times start in
  // the range (null: not at all). Their delays and upload gaps only cover the tracked part.
  arrivalTracking: { deviceId: number; from: number | null }[];
}

function byDeviceAndStart<T extends { deviceId: number; start: string }>(rows: T[]) {
  const map = new Map<number, Map<number, T>>();
  for (const r of rows) {
    let m = map.get(r.deviceId);
    if (!m) map.set(r.deviceId, (m = new Map()));
    m.set(Date.parse(r.start), r);
  }
  return map;
}

function slopePerDay(points: { x: number; y: number }[]): number | null {
  if (points.length < 3) return null;
  const n = points.length;
  const mx = points.reduce((a, p) => a + p.x, 0) / n;
  const my = points.reduce((a, p) => a + p.y, 0) / n;
  let num = 0;
  let den = 0;
  for (const p of points) {
    num += (p.x - mx) * (p.y - my);
    den += (p.x - mx) ** 2;
  }
  return den === 0 ? null : (num / den) * DAY;
}

export function fmtDuration(seconds: number | null | undefined): string {
  if (seconds == null) return '-';
  const s = Math.round(seconds);
  if (s < 90) return `${s} s`;
  const m = Math.round(s / 60);
  if (m < 90) return `${m} min`;
  const h = Math.floor(m / 60);
  if (h < 48) return m % 60 ? `${h} h ${m % 60} min` : `${h} h`;
  const days = Math.floor(h / 24);
  return h % 24 ? `${days} d ${h % 24} h` : `${days} d`;
}

export function buildModel(t: Trends): TrendsModel {
  const fromMs = Date.parse(t.from);
  const toMs = Date.parse(t.to);
  const starts = bucketStarts(fromMs, toMs, t.bucket);
  const images = byDeviceAndStart(t.imageBuckets);
  const telemetry = byDeviceAndStart(t.telemetryBuckets);

  const gaps: Gap[] = [];
  const devicesById = new Map(t.devices.map((d) => [d.id, d]));
  for (const [kind, list] of [['upload', t.uploadGaps], ['recording', t.recordingGaps]] as const) {
    for (const g of list) {
      const d = devicesById.get(g.deviceId);
      if (!d) continue;
      const gap = classifyGap(d, kind, g, fromMs, toMs);
      if (gap.endMs > gap.startMs) gaps.push(gap);
    }
  }
  gaps.sort((a, b) => b.startMs - a.startMs);

  // Cameras with rows from before arrival times were recorded, and where their tracking starts
  // (null: none in the range has one).
  const arrivalTracking: { deviceId: number; from: number | null }[] = [];
  for (const d of t.devices) {
    let missing = false;
    let first: number | null = null;
    for (const m of [images.get(d.id), telemetry.get(d.id)]) {
      for (const [s, b] of m ?? []) {
        if (b.receivedCount < b.count) missing = true;
        if (b.receivedCount > 0 && (first === null || s < first)) first = s;
      }
    }
    if (missing) arrivalTracking.push({ deviceId: d.id, from: first });
  }

  const firstData = new Map<number, number>();
  for (const m of [images, telemetry]) {
    for (const [id, buckets] of m) {
      for (const s of buckets.keys()) if (!firstData.has(id) || s < firstData.get(id)!) firstData.set(id, s);
    }
  }

  const summaries = t.devices.map((d): DeviceSummary => {
    const imgs = images.get(d.id) ?? new Map<number, TrendsImageBucket>();
    const tel = telemetry.get(d.id) ?? new Map<number, TrendsTelemetryBucket>();
    const total = [...imgs.values()].reduce((a, b) => a + b.count, 0);
    const first = firstData.get(d.id);
    const countFrom = first === undefined ? fromMs : Math.max(fromMs, first);
    const expected = first === undefined ? null : expectedImages(d, countFrom, settledEnd(d, toMs));
    const imgStatus = imageStatus(total, expected);

    const telSorted = [...tel.entries()].sort((a, b) => a[0] - b[0]).map(([, b]) => b);
    const withBattery = telSorted.filter((b) => b.batteryPercentAvg != null);
    const batteryNow = withBattery.length ? withBattery[withBattery.length - 1].batteryPercentAvg : null;
    const lows = withBattery.map((b) => b.batteryPercentMin ?? b.batteryPercentAvg!);
    const batteryLow = lows.length ? Math.min(...lows) : null;

    // Daily lows over whole local days only (today and a part-day at the start would skew it).
    const dailyLow = new Map<string, { x: number; y: number }>();
    for (const b of withBattery) {
      const s = Date.parse(b.start);
      const key = dayKey(s);
      const dayStart = new Date(s);
      dayStart.setHours(0, 0, 0, 0);
      if (dayStart.getTime() < fromMs || nextBucket(dayStart.getTime(), 'day') > toMs) continue;
      const v = b.batteryPercentMin ?? b.batteryPercentAvg!;
      const cur = dailyLow.get(key);
      if (!cur || v < cur.y) dailyLow.set(key, { x: dayStart.getTime(), y: v });
    }
    const dailyLowTrend = slopePerDay([...dailyLow.values()]);

    const delay = (kind: 'image' | 'telemetry') => {
      const r = t.delays.find((x) => x.deviceId === d.id && x.kind === kind);
      return r ? { medianS: r.medianS, p95S: r.p95S, maxS: r.maxS, count: r.count } : null;
    };
    const imageDelay = delay('image');
    const telemetryDelay = delay('telemetry');
    const myGaps = gaps.filter((g) => g.deviceId === d.id);
    const uploadGaps = myGaps.filter((g) => g.kind === 'upload');
    const recordingGaps = myGaps.filter((g) => g.kind === 'recording');

    const issues: { status: Status; text: string }[] = [];
    if (first === undefined && !offMode(d)) issues.push({ status: 'serious', text: 'No photos or readings in this range' });
    if (expected !== null && expected >= 1 && imgStatus !== 'ok') {
      issues.push({ status: imgStatus, text: `${Math.round((1 - total / expected) * 100)}% of photos missing` });
    }
    const openGap = uploadGaps.find((g) => g.ongoing && !g.expected);
    if (openGap) issues.push({ status: 'critical', text: `Nothing received for ${fmtDuration((openGap.endMs - openGap.startMs) / 1000)}` });
    const badUpload = uploadGaps.filter((g) => !g.expected && g !== openGap);
    if (badUpload.length) {
      const longest = Math.max(...badUpload.map((g) => g.endMs - g.startMs));
      issues.push({ status: longest > 6 * HOUR ? 'serious' : 'warning', text: `${badUpload.length} upload gap${badUpload.length > 1 ? 's' : ''} (longest ${fmtDuration(longest / 1000)})` });
    }
    const badRecording = recordingGaps.filter((g) => !g.expected);
    if (badRecording.length) {
      const longest = Math.max(...badRecording.map((g) => g.endMs - g.startMs));
      issues.push({ status: 'serious', text: `Not recording ${badRecording.length === 1 ? 'once' : `${badRecording.length} times`} (longest ${fmtDuration(longest / 1000)})` });
    }
    const delayS = delayStatus(d, imageDelay?.p95S);
    if (delayS !== 'ok' && delayS !== 'untracked') issues.push({ status: delayS, text: `Photos slow to arrive (95% within ${fmtDuration(imageDelay!.p95S)})` });
    const battS = batteryStatus(batteryLow);
    if (battS !== 'ok' && battS !== 'untracked') issues.push({ status: battS, text: `Battery fell to ${Math.round(batteryLow!)}%` });
    if (dailyLowTrend !== null && dailyLowTrend <= -2) issues.push({ status: 'warning', text: `Daily low falling ${Math.abs(dailyLowTrend).toFixed(1)}% a day` });

    return {
      device: d, dataFromMs: first !== undefined && (expectedImages(d, fromMs, first) ?? 0) >= 1 ? first : null,
      images: total, expectedImages: expected, imagesPerDay: total / Math.max((toMs - countFrom) / DAY, 1 / 24), imageStatus: imgStatus,
      batteryNow, batteryLow, batteryFromVoltage: withBattery.some((b) => b.batteryPercentFromVoltage), dailyLowTrend,
      imageDelay, telemetryDelay, uploadGaps, recordingGaps, issues,
      status: issues.length ? worst(...issues.map((i) => i.status)) : offMode(d) ? 'idle' : 'ok',
    };
  });

  return { fromMs, toMs, bucket: t.bucket, starts, images, telemetry, summaries, firstData, gaps, arrivalTracking };
}
