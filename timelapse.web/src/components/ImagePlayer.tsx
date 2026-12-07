import { useCallback, useEffect, useMemo, useReducer, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Tabs, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { ImageTimeline, type TimelineEvent, type TimelineMarker } from '@/components/ImageTimeline';
import { nearestIndex } from '@/lib/frames';
import {
  Play,
  Pause,
  Loader2,
  ChevronLeft,
  ChevronRight,
  ChevronsLeft,
  ChevronsRight,
  Download,
  Flag,
  ZoomIn,
  ZoomOut,
  X,
  ImageOff,
  Radio,
} from 'lucide-react';
import { format } from 'date-fns';
import { getImageUrl } from '@/lib/imageUtils';
import { selectClass, toLocalInput, fromLocalInput } from '@/lib/siteUi';
import type { ImageSource } from '@/types';

interface ImagePlayerProps {
  /** A camera's own feed, or a viewpoint's (which runs across camera swaps). */
  source: ImageSource;
  title?: string;
  /** Device sleep schedule, so overnight gaps read as expected. */
  night?: { startHour: number; endHour: number; utcOffsetMinutes: number };
  /** Gaps longer than this are flagged as missing footage. */
  gapThresholdMs?: number;
  /** Moments to flag on the timeline - camera swaps on a viewpoint. */
  markers?: TimelineMarker[];
  /** Label for the camera that took an image (shown on the frame) - for viewpoints. */
  cameraName?: (deviceId: number) => string | undefined;
  /** When the most recent image was taken, to explain an empty window. */
  latestAt?: string | null;
  /** The window (and frame) to open on when the URL doesn't say - instead of the last 24 hours. */
  defaultView?: { from: number; to: number; at: number };
  /** Told whenever the frame on the playhead changes (the event pages' frame picker). */
  onFrameChange?: (image: { id: number; timestamp: string }) => void;
  /** Hide the "Create Event" button (already on an event page). */
  hideCreateEvent?: boolean;
  /** Extra controls shown under the player's own (the event pages' Mark as Start / End). */
  actions?: React.ReactNode;
}

const MINUTE = 60 * 1000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

// "Last N" windows follow the newest images as they arrive; a custom window stays put.
const PRESETS = { '1h': HOUR, '24h': DAY, '48h': 2 * DAY, '7d': 7 * DAY, '30d': 30 * DAY } as const;
type Preset = keyof typeof PRESETS;
const PRESET_LABELS: Record<Preset, string> = {
  '1h': '1 hour',
  '24h': '24 hours',
  '48h': '48 hours',
  '7d': '7 days',
  '30d': '30 days',
};
const DEFAULT_PRESET: Preset = '24h';
type ViewWindow = { kind: 'preset'; preset: Preset } | { kind: 'custom'; from: number; to: number };

const MIN_SPAN = 10 * MINUTE;
const MAX_SPAN = 31 * DAY;
// Loading every frame of a long window is a lot of downloading; by default load about this many
// (every 2nd, 5th... frame) and let the user ask for more.
const TARGET_PLAY_FRAMES = 600;
const STRIDES = [1, 2, 3, 5, 10, 15, 20, 30, 60, 120];
const SPEEDS = [5, 10, 20, 30];
const BULK_CONCURRENCY = 6;
// While the user drags across the timeline, wait for them to settle before fetching a frame.
const SCRUB_SETTLE_MS = 80;
// The frame area: 16:9, but never so tall that the timeline and controls drop off the screen.
const FRAME_BOX = 'aspect-video max-h-[60vh] w-full';
// Narrower than this, the window choices, playback and step/zoom buttons don't fit on one row.
const ONE_ROW_BAR_PX = 1150;

const nowMinute = () => Math.ceil(Date.now() / MINUTE) * MINUTE;
const isPreset = (v: string | null): v is Preset => v != null && v in PRESETS;

function readWindow(params: URLSearchParams, fallback?: { from: number; to: number }): ViewWindow {
  const from = Date.parse(params.get('from') ?? '');
  const to = Date.parse(params.get('to') ?? '');
  if (!isNaN(from) && !isNaN(to) && to > from) return { kind: 'custom', from, to: Math.min(to, from + MAX_SPAN) };
  const range = params.get('range');
  if (isPreset(range)) return { kind: 'preset', preset: range };
  return fallback ? { kind: 'custom', ...fallback } : { kind: 'preset', preset: DEFAULT_PRESET };
}

function bounds(w: ViewWindow): { from: number; to: number } {
  if (w.kind === 'custom') return w;
  const to = nowMinute();
  return { from: to - PRESETS[w.preset], to };
}

// A window ending now becomes the matching live preset, if there is one.
function normalise(from: number, to: number): ViewWindow {
  const now = nowMinute();
  if (to >= now) {
    const preset = (Object.keys(PRESETS) as Preset[]).find((p) => PRESETS[p] === to - from);
    if (preset) return { kind: 'preset', preset };
    return { kind: 'custom', from: now - (to - from), to: now };
  }
  return { kind: 'custom', from, to };
}

const ordinal = (n: number) => {
  const s = ['th', 'st', 'nd', 'rd'];
  const v = n % 100;
  return n + (s[(v - 20) % 10] || s[v] || s[0]);
};

// The image browser shared by the camera page and the site page. Frames are fetched only as
// they're looked at, so any point in the window can be reached straight away; "Load frames"
// fetches the lot (or every Nth) so they can be played smoothly. The window is in the URL
// (?range= or ?from=&to=, plus ?at= to start at a moment), so a view can be linked to.
export function ImagePlayer({
  source,
  title = 'Images',
  night,
  gapThresholdMs,
  markers,
  cameraName,
  latestAt,
  defaultView,
  onFrameChange,
  hideCreateEvent,
  actions,
}: ImagePlayerProps) {
  const [searchParams, setSearchParams] = useSearchParams();
  const view = readWindow(searchParams, defaultView);
  const { from: windowStart, to: windowEnd } = bounds(view);
  const live = view.kind === 'preset';
  const windowKey = view.kind === 'preset' ? view.preset : `${view.from}-${view.to}`;

  const [currentIndex, setCurrentIndex] = useState(0);
  const [isPlaying, setIsPlaying] = useState(false);
  const [fps, setFps] = useState(20);
  const [stride, setStride] = useState<number | null>(null); // null = automatic
  // Where to put the playhead once the next window's images arrive (epoch ms); null = newest.
  const pendingAtRef = useRef<number | null>(
    Date.parse(searchParams.get('at') ?? '') ||
      (searchParams.has('from') || searchParams.has('range') ? null : (defaultView?.at ?? null))
  );

  const {
    data: images,
    isLoading: imagesLoading,
    error: imagesError,
  } = useQuery({
    queryKey: ['images', source.kind, source.id, windowKey],
    queryFn: () => {
      // Recomputed on every fetch so a live window slides forward on each refetch.
      const { from, to } = bounds(view);
      return api.getSourceImages(source, new Date(from).toISOString(), new Date(to).toISOString());
    },
    refetchInterval: live ? 30000 : false,
  });

  const { data: events } = useQuery({
    queryKey: ['sourceEvents', source.kind, source.id, windowKey],
    queryFn: () => {
      const { from, to } = bounds(view);
      return api.getSourceEvents(source, new Date(from).toISOString(), new Date(to).toISOString());
    },
    refetchInterval: live ? 60000 : false,
  });

  const times = useMemo(() => (images ?? []).map((i) => new Date(i.timestamp).getTime()), [images]);

  // --- Frame cache -------------------------------------------------------------------------
  // Image ids whose bytes the browser has (the elements are kept so it doesn't drop them), ids
  // that failed, and loads in progress. Keyed by id, not position, since a live window's list
  // shifts as it refreshes.
  const loadedRef = useRef(new Map<number, HTMLImageElement>());
  const failedRef = useRef(new Set<number>());
  const inflightRef = useRef(new Map<number, Promise<boolean>>());
  const [, rerender] = useReducer((x: number) => x + 1, 0);

  const loadFrame = useCallback((id: number): Promise<boolean> => {
    if (loadedRef.current.has(id)) return Promise.resolve(true);
    if (failedRef.current.has(id)) return Promise.resolve(false);
    const existing = inflightRef.current.get(id);
    if (existing) return existing;
    const promise = new Promise<boolean>((resolve) => {
      const img = new window.Image();
      img.decoding = 'async';
      img.onload = () => {
        loadedRef.current.set(id, img);
        inflightRef.current.delete(id);
        resolve(true);
      };
      img.onerror = () => {
        failedRef.current.add(id);
        inflightRef.current.delete(id);
        resolve(false);
      };
      img.src = getImageUrl(id);
    });
    inflightRef.current.set(id, promise);
    return promise;
  }, []);

  // --- Keeping the playhead in place across refreshes / landing it in a new window -----------
  const lastRef = useRef<{ windowKey: string; ids: number[] }>({ windowKey: '', ids: [] });
  useEffect(() => {
    if (!images) return;
    const last = lastRef.current;
    const ids = images.map((i) => i.id);
    if (last.windowKey === windowKey && last.ids.length > 0) {
      // A refresh of the same window. Follow the newest frame if that's where the user was,
      // otherwise stay on the same frame (its position shifts as old frames fall off the start).
      const wasLatest = currentIndex >= last.ids.length - 1;
      const sameFrame = ids.indexOf(last.ids[Math.min(currentIndex, last.ids.length - 1)]);
      setCurrentIndex(wasLatest || sameFrame < 0 ? Math.max(0, ids.length - 1) : sameFrame);
    } else {
      const at = pendingAtRef.current;
      pendingAtRef.current = null;
      setCurrentIndex(at != null ? nearestIndex(times, at) : Math.max(0, ids.length - 1));
      setIsPlaying(false);
      cancelBulk();
    }
    lastRef.current = { windowKey, ids };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [images]);

  const index = images && images.length > 0 ? Math.min(currentIndex, images.length - 1) : 0;
  const currentImage = images?.[index];
  const currentId = currentImage?.id;

  // --- Showing the current frame ---------------------------------------------------------------
  // The last frame that finished loading stays on screen until the requested one arrives, so
  // scrubbing never flashes to black.
  const [shownId, setShownId] = useState<number | null>(null);
  const currentIdRef = useRef<number | undefined>(undefined);
  currentIdRef.current = currentId;

  const onFrameChangeRef = useRef(onFrameChange);
  onFrameChangeRef.current = onFrameChange;
  useEffect(() => {
    if (currentImage) onFrameChangeRef.current?.({ id: currentImage.id, timestamp: currentImage.timestamp });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [currentId]);

  useEffect(() => {
    if (currentId == null || !images) return;
    const prefetchAround = () => {
      // Make stepping with the arrow buttons instant.
      [index + 1, index + 2, index - 1].forEach((i) => images[i] && loadFrame(images[i].id));
    };
    if (loadedRef.current.has(currentId)) {
      setShownId(currentId);
      if (!isPlaying) prefetchAround();
      return;
    }
    const timer = window.setTimeout(
      () => {
        loadFrame(currentId).then((ok) => {
          if (currentIdRef.current !== currentId) return;
          if (ok) setShownId(currentId);
          else rerender();
          prefetchAround();
        });
      },
      isPlaying ? 0 : SCRUB_SETTLE_MS
    );
    return () => window.clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [currentId]);

  // --- Loading frames for playback -------------------------------------------------------------
  const total = images?.length ?? 0;
  const autoStride = STRIDES.find((s) => Math.ceil(total / s) <= TARGET_PLAY_FRAMES) ?? STRIDES[STRIDES.length - 1];
  const effectiveStride = stride ?? autoStride;
  // The frames that play: every Nth, always including the newest.
  const playIndices = useMemo(() => {
    const out: number[] = [];
    for (let i = 0; i < total; i += effectiveStride) out.push(i);
    if (total > 0 && out[out.length - 1] !== total - 1) out.push(total - 1);
    return out;
  }, [total, effectiveStride]);

  type Bulk = { state: 'idle' } | { state: 'loading'; done: number; total: number } | { state: 'ready' };
  const [bulk, setBulk] = useState<Bulk>({ state: 'idle' });
  const bulkRunRef = useRef(0);

  function cancelBulk() {
    bulkRunRef.current++;
    setBulk({ state: 'idle' });
  }

  const startBulk = async () => {
    if (!images) return;
    const run = ++bulkRunRef.current;
    // From the playhead onwards first - that's what plays first.
    const order = [...playIndices.filter((i) => i >= index), ...playIndices.filter((i) => i < index)].map((i) => images[i].id);
    let done = 0;
    setBulk({ state: 'loading', done, total: order.length });
    let next = 0;
    const worker = async () => {
      while (next < order.length && bulkRunRef.current === run) {
        await loadFrame(order[next++]);
        done++;
        if (bulkRunRef.current === run && (done % 5 === 0 || done === order.length)) {
          setBulk({ state: 'loading', done, total: order.length });
        }
      }
    };
    await Promise.all(Array.from({ length: BULK_CONCURRENCY }, worker));
    if (bulkRunRef.current === run) setBulk({ state: 'ready' });
  };

  // --- Playback -------------------------------------------------------------------------------
  const playRef = useRef({ images, playIndices });
  playRef.current = { images, playIndices };

  useEffect(() => {
    if (!isPlaying) return;
    const timer = window.setInterval(() => {
      setCurrentIndex((prev) => {
        const { images, playIndices } = playRef.current;
        if (!images) return prev;
        const at = playIndices.findIndex((i) => i > prev);
        if (at < 0) {
          setIsPlaying(false);
          return prev;
        }
        const id = images[playIndices[at]].id;
        if (loadedRef.current.has(id) || failedRef.current.has(id)) return playIndices[at];
        loadFrame(id); // e.g. a frame that arrived since loading - wait for it
        return prev;
      });
    }, 1000 / fps);
    return () => window.clearInterval(timer);
  }, [isPlaying, fps, loadFrame]);

  const handlePlayPause = () => {
    if (isPlaying) {
      setIsPlaying(false);
      return;
    }
    // From where the playhead is; from the start if it's at the end.
    if (index >= total - 1) setCurrentIndex(0);
    setIsPlaying(true);
  };

  const handleSeek = (i: number) => {
    setCurrentIndex(i);
    setIsPlaying(false);
  };

  // --- Choosing the window ---------------------------------------------------------------------
  const setWindow = (w: ViewWindow, at: number | null) => {
    pendingAtRef.current = at;
    setIsPlaying(false);
    setSearchParams(
      (prev) => {
        const p = new URLSearchParams(prev);
        ['range', 'from', 'to', 'at'].forEach((k) => p.delete(k));
        if (w.kind === 'custom') {
          p.set('from', new Date(w.from).toISOString());
          p.set('to', new Date(w.to).toISOString());
        } else if (w.preset !== DEFAULT_PRESET || defaultView) {
          p.set('range', w.preset);
        }
        return p;
      },
      { replace: true }
    );
  };

  const span = windowEnd - windowStart;
  const playheadTime = currentImage ? new Date(currentImage.timestamp).getTime() : windowEnd;
  const atLatest = windowEnd >= nowMinute();

  const shiftWindow = (direction: -1 | 1) => {
    const to = Math.min(windowEnd + direction * span, nowMinute());
    setWindow(normalise(to - span, to), playheadTime + direction * span);
  };
  const zoom = (factor: number) => {
    const newSpan = Math.min(MAX_SPAN, Math.max(MIN_SPAN, span * factor));
    // Centred on the current frame, but never past now; zooming out of a live window stays live.
    const to = factor > 1 && live ? nowMinute() : Math.min(nowMinute(), playheadTime + newSpan / 2);
    setWindow(normalise(to - newSpan, to), playheadTime);
  };

  // Whether the control bar fits on one row (see the bar below).
  const barRef = useRef<HTMLDivElement>(null);
  const [wideBar, setWideBar] = useState(true);
  useEffect(() => {
    const bar = barRef.current;
    if (!bar) return;
    const observer = new ResizeObserver(([entry]) => setWideBar(entry.contentRect.width >= ONE_ROW_BAR_PX));
    observer.observe(bar);
    return () => observer.disconnect();
  }, []);

  const [draft, setDraft] = useState<{ from: string; to: string } | null>(null);
  const [draftError, setDraftError] = useState<string | null>(null);
  const openCustom = () => {
    setDraft({ from: toLocalInput(new Date(windowStart).toISOString()), to: toLocalInput(new Date(windowEnd).toISOString()) });
    setDraftError(null);
  };
  const applyCustom = (e: React.FormEvent) => {
    e.preventDefault();
    if (!draft) return;
    const from = Date.parse(fromLocalInput(draft.from) ?? '');
    const to = Date.parse(fromLocalInput(draft.to) ?? '');
    if (isNaN(from) || isNaN(to)) return setDraftError('Pick both a start and an end.');
    if (to <= from) return setDraftError('The end must be after the start.');
    if (to - from > MAX_SPAN) return setDraftError('Pick 31 days or less.');
    setDraft(null);
    setWindow(normalise(from, Math.min(to, nowMinute())), null);
  };

  const timelineEvents: TimelineEvent[] = useMemo(
    () =>
      (events ?? []).map((e) => ({
        id: e.id,
        start: new Date(e.startTime).getTime(),
        end: new Date(e.endTime).getTime(),
        label: [e.eventTypes.map((t) => t.name).join(', '), e.description].filter(Boolean).join(' - ') || 'Event',
      })),
    [events]
  );
  const goToEvent = (start: number) => {
    if (images && images.length > 0) handleSeek(nearestIndex(times, start));
  };

  if (imagesError) {
    return (
      <Card>
        <CardContent className="py-12 text-center">
          <h2 className="text-xl font-bold text-destructive mb-2">Error Loading Images</h2>
          <p className="text-muted-foreground">{errorMessage(imagesError)}</p>
        </CardContent>
      </Card>
    );
  }

  const currentFailed = currentId != null && failedRef.current.has(currentId);
  // A frame already loaded shows straight away (no waiting a render for the effect above).
  const displayId = currentId != null && loadedRef.current.has(currentId) ? currentId : shownId;
  const waiting = currentId != null && currentId !== displayId && !currentFailed;
  const shownImage = images?.find((i) => i.id === displayId) ?? null;
  const strideOptions = STRIDES.filter((s) => s === 1 || Math.ceil(total / s) >= 20);

  return (
    <Card>
      <CardHeader>
        <div className="flex justify-between items-center gap-4">
          <CardTitle>{title}</CardTitle>
          {currentImage && !hideCreateEvent && (
            <Link to={`/event/new/${currentImage.id}${source.kind === 'viewpoint' ? `?viewpointId=${source.id}` : ''}`}>
              <Button variant="outline" size="sm">
                <Flag className="h-4 w-4 mr-2" />
                Create Event
              </Button>
            </Link>
          )}
        </div>
      </CardHeader>

      <CardContent className="space-y-4">
        {imagesLoading ? (
          <div className={`flex items-center justify-center ${FRAME_BOX}`}>
            <Loader2 className="h-8 w-8 animate-spin text-primary" />
          </div>
        ) : images && images.length > 0 ? (
          <>
            <div className={`relative ${FRAME_BOX} bg-black rounded-lg overflow-hidden`}>
              {currentFailed ? (
                <div className="w-full h-full flex flex-col items-center justify-center gap-2 text-white/80 text-sm">
                  <ImageOff className="h-8 w-8" />
                  This frame is no longer available
                </div>
              ) : displayId != null ? (
                <img src={getImageUrl(displayId)} alt={`Frame ${index + 1}`} className="w-full h-full object-contain" />
              ) : null}
              {waiting && (
                <div className="absolute inset-0 flex items-center justify-center">
                  <Loader2 className="h-8 w-8 animate-spin text-white drop-shadow" />
                </div>
              )}
              <div className="absolute bottom-4 left-4 bg-black/70 text-white px-3 py-1 rounded text-sm">
                {currentImage && format(new Date(currentImage.timestamp), 'PPpp')}
                {currentImage && cameraName?.(currentImage.deviceId) && (
                  <span className="ml-2 opacity-75">· {cameraName(currentImage.deviceId)}</span>
                )}
                {waiting && shownImage && (
                  <span className="ml-2 opacity-60">(showing {format(new Date(shownImage.timestamp), 'HH:mm')})</span>
                )}
              </div>
            </div>

            <ImageTimeline
              images={images}
              currentIndex={index}
              windowStart={windowStart}
              windowEnd={windowEnd}
              onSeek={handleSeek}
              night={night}
              gapThresholdMs={gapThresholdMs}
              markers={markers}
              events={timelineEvents}
              onEventClick={(e) => goToEvent(e.start)}
            />
          </>
        ) : (
          <div className={`flex items-center justify-center ${FRAME_BOX}`}>
            <div className="text-center space-y-2">
              <p className="text-muted-foreground">
                No images between {format(new Date(windowStart), 'PPp')} and {format(new Date(windowEnd), 'PPp')}
              </p>
              {latestAt && new Date(latestAt).getTime() < windowStart && (
                <>
                  <p className="text-sm text-muted-foreground">
                    The most recent image is from {format(new Date(latestAt), 'PPp')}.
                  </p>
                  <Button
                    variant="outline"
                    size="sm"
                    onClick={() => {
                      const latest = new Date(latestAt).getTime();
                      const to = Math.ceil((latest + MINUTE) / MINUTE) * MINUTE;
                      setWindow({ kind: 'custom', from: to - span, to }, latest);
                    }}
                  >
                    Show the {formatSpan(span)} up to then
                  </Button>
                </>
              )}
            </div>
          </div>
        )}

        {/* Under the timeline: which window (left), playback (middle), step/zoom (right) - on one
            row when the card is wide enough, else playback on its own row above the other two.
            Frames are fetched as they're viewed; to play smoothly, load them first. */}
        <div ref={barRef} className="flex flex-wrap items-center justify-between gap-3">
          <Tabs
            value={draft ? 'custom' : view.kind === 'preset' ? view.preset : 'custom'}
            onValueChange={(v) => {
              if (v === 'custom') openCustom();
              else {
                setDraft(null);
                setWindow({ kind: 'preset', preset: v as Preset }, null);
              }
            }}
          >
            <TabsList>
              {(Object.keys(PRESETS) as Preset[]).map((p) => (
                <TabsTrigger key={p} value={p}>
                  {PRESET_LABELS[p]}
                </TabsTrigger>
              ))}
              <TabsTrigger value="custom" onClick={() => !draft && openCustom()}>
                Dates…
              </TabsTrigger>
            </TabsList>
          </Tabs>
          {total > 0 ? (
            <div className={`flex items-center justify-center gap-2 ${wideBar ? '' : 'order-first w-full'}`}>
              <Button
                variant="outline"
                size="icon"
                title="Previous frame"
                onClick={() => handleSeek(Math.max(0, index - 1))}
                disabled={!images?.length || index === 0}
              >
                <ChevronLeft className="h-4 w-4" />
              </Button>
              {bulk.state === 'ready' ? (
                <Button onClick={handlePlayPause} size="lg">
                  {isPlaying ? <Pause className="h-5 w-5 mr-2" /> : <Play className="h-5 w-5 mr-2" />}
                  {isPlaying ? 'Pause' : 'Play'}
                </Button>
              ) : bulk.state === 'loading' ? (
                <Button onClick={cancelBulk} size="lg" variant="secondary" title="Stop loading">
                  <X className="h-5 w-5 mr-2" />
                  Loading {Math.round((bulk.done / Math.max(1, bulk.total)) * 100)}%
                </Button>
              ) : (
                <Button
                  onClick={startBulk}
                  size="lg"
                  disabled={!images?.length}
                  title="Download the frames so they can be played"
                >
                  <Download className="h-5 w-5 mr-2" />
                  Load {playIndices.length.toLocaleString()} frames to play
                </Button>
              )}
              <Button
                variant="outline"
                size="icon"
                title="Next frame"
                onClick={() => handleSeek(Math.min(total - 1, index + 1))}
                disabled={index >= total - 1}
              >
                <ChevronRight className="h-4 w-4" />
              </Button>
            </div>
          ) : wideBar ? (
            <span />
          ) : null}
          <div className="flex items-center gap-1">
            <Button variant="outline" size="icon" title={`Earlier (back ${formatSpan(span)})`} onClick={() => shiftWindow(-1)}>
              <ChevronsLeft className="h-4 w-4" />
            </Button>
            <Button
              variant="outline"
              size="icon"
              title={`Later (forward ${formatSpan(span)})`}
              disabled={atLatest}
              onClick={() => shiftWindow(1)}
            >
              <ChevronsRight className="h-4 w-4" />
            </Button>
            <Button
              variant="outline"
              size="icon"
              title="Zoom in around the current frame"
              disabled={span <= MIN_SPAN}
              onClick={() => zoom(0.5)}
            >
              <ZoomIn className="h-4 w-4" />
            </Button>
            <Button variant="outline" size="icon" title="Zoom out" disabled={span >= MAX_SPAN} onClick={() => zoom(2)}>
              <ZoomOut className="h-4 w-4" />
            </Button>
            {!live && (
              <Button
                variant="outline"
                size="sm"
                title="Back to the newest images"
                onClick={() => setWindow({ kind: 'preset', preset: DEFAULT_PRESET }, null)}
              >
                <Radio className="h-4 w-4 mr-1" />
                Latest
              </Button>
            )}
          </div>
        </div>

        {actions}

        {draft && (
          <form onSubmit={applyCustom} className="flex flex-wrap items-center gap-2 text-sm">
            <span className="text-muted-foreground">From</span>
            <Input
              type="datetime-local"
              className="w-auto"
              value={draft.from}
              onChange={(e) => setDraft({ ...draft, from: e.target.value })}
            />
            <span className="text-muted-foreground">to</span>
            <Input
              type="datetime-local"
              className="w-auto"
              value={draft.to}
              onChange={(e) => setDraft({ ...draft, to: e.target.value })}
            />
            <Button type="submit" size="sm">
              Show
            </Button>
            <Button type="button" variant="ghost" size="sm" onClick={() => setDraft(null)}>
              Cancel
            </Button>
            {draftError && <span className="text-destructive">{draftError}</span>}
          </form>
        )}

        <div className="flex flex-col items-center gap-2">
          {bulk.state === 'loading' && (
            <div className="w-full max-w-md bg-secondary rounded-full h-2">
              <div
                className="bg-primary rounded-full h-2 transition-all duration-300"
                style={{ width: `${(bulk.done / Math.max(1, bulk.total)) * 100}%` }}
              />
            </div>
          )}

          <div className="flex flex-wrap items-center justify-center gap-3 text-xs text-muted-foreground">
            {total > TARGET_PLAY_FRAMES / 2 && (
              <label className="flex items-center gap-1.5">
                Play
                <select
                  className={`${selectClass} h-8 w-auto py-1 text-xs`}
                  value={effectiveStride}
                  disabled={bulk.state === 'loading' || isPlaying}
                  onChange={(e) => {
                    setStride(Number(e.target.value));
                    if (bulk.state === 'ready') setBulk({ state: 'idle' });
                  }}
                >
                  {strideOptions.map((s) => (
                    <option key={s} value={s}>
                      {s === 1 ? 'every frame' : `every ${ordinal(s)} frame`} ({Math.ceil(total / s).toLocaleString()})
                    </option>
                  ))}
                </select>
              </label>
            )}
            {bulk.state === 'ready' && (
              <label className="flex items-center gap-1.5">
                Speed
                <select
                  className={`${selectClass} h-8 w-auto py-1 text-xs`}
                  value={fps}
                  onChange={(e) => setFps(Number(e.target.value))}
                >
                  {SPEEDS.map((s) => (
                    <option key={s} value={s}>
                      {s} frames/s
                    </option>
                  ))}
                </select>
              </label>
            )}
            {bulk.state === 'idle' && total > 0 && <span>Click or drag the timeline to view any frame.</span>}
          </div>
        </div>

        {timelineEvents.length > 0 && (
          <div className="border-t pt-3">
            <p className="text-sm font-medium mb-1">Events in this window</p>
            <ul className="max-h-48 overflow-y-auto divide-y text-sm">
              {[...timelineEvents]
                .sort((a, b) => a.start - b.start)
                .map((e) => (
                  <li key={e.id} className="flex items-center gap-3 py-1.5">
                    <span className="inline-block h-2.5 w-2.5 rounded-sm bg-sky-500 shrink-0" />
                    <button type="button" className="text-left flex-1 min-w-0 hover:underline" onClick={() => goToEvent(e.start)}>
                      <span className="text-muted-foreground mr-2">
                        {format(new Date(e.start), 'd MMM HH:mm')}
                        {e.end > e.start && `–${format(new Date(e.end), e.end - e.start < DAY ? 'HH:mm' : 'd MMM HH:mm')}`}
                      </span>
                      <span className="truncate">{e.label}</span>
                    </button>
                    <Link to={`/event/${e.id}`} className="text-xs text-primary hover:underline shrink-0">
                      Open
                    </Link>
                  </li>
                ))}
            </ul>
          </div>
        )}
      </CardContent>
    </Card>
  );
}

function formatSpan(ms: number): string {
  if (ms >= 2 * DAY) return `${Math.round(ms / DAY)} days`;
  if (ms >= 2 * HOUR) return `${Math.round(ms / HOUR)} hours`;
  if (ms >= HOUR) return '1 hour';
  return `${Math.round(ms / MINUTE)} minutes`;
}
