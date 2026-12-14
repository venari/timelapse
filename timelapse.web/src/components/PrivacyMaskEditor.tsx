import { useEffect, useId, useRef, useState } from 'react';
import type { KeyboardEvent, MouseEvent as ReactMouseEvent, PointerEvent as ReactPointerEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Check, Loader2, Plus, Trash2, Undo2, X } from 'lucide-react';
import { errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { getImageUrl } from '@/lib/imageUtils';
import type { MaskPolygon, MaskStyle, PrivacyMask } from '@/types';

// How close (screen pixels) a click must be to an area's first point to close it.
const CLOSE_RADIUS_PX = 12;

interface PrivacyMaskEditorProps {
  title?: string;
  description: string;
  queryKey: unknown[];
  load: () => Promise<PrivacyMask>;
  save: (polygons: MaskPolygon[], style: MaskStyle) => Promise<PrivacyMask>;
}

const clamp = (v: number) => Math.min(1, Math.max(0, v));

const STYLE_LABELS: Record<MaskStyle, string> = { black: 'Black', pixelate: 'Pixelate' };

// Draws a privacy mask (Device.PrivacyMask / Viewpoint.PrivacyMask in timelapse.core) over the
// latest photo: areas the server blacks out or pixelates in every photo as it arrives. Burnt in, so photos
// already taken stay as they are - and the reference photo may already show the old mask.
export function PrivacyMaskEditor({ title = 'Privacy mask', description, queryKey, load, save }: PrivacyMaskEditorProps) {
  const queryClient = useQueryClient();
  const { data, isLoading, error } = useQuery({ queryKey, queryFn: load });

  // null = no unsaved changes (show what the server has).
  const [edited, setEdited] = useState<MaskPolygon[] | null>(null);
  const [editedStyle, setEditedStyle] = useState<MaskStyle | null>(null);
  // Per instance: a site page can have several of these open at once.
  const patternId = `pixelate-${useId().replace(/:/g, '')}`;
  const [drawing, setDrawing] = useState<MaskPolygon | null>(null);
  const [hover, setHover] = useState<[number, number] | null>(null);
  const [selected, setSelected] = useState<number | null>(null);
  const [dragging, setDragging] = useState<{ polygon: number; point: number } | null>(null);
  const [size, setSize] = useState({ w: 0, h: 0 });
  const [imageFailed, setImageFailed] = useState(false);
  const frameRef = useRef<HTMLDivElement>(null);
  // A drag ends with a click on the frame, which mustn't count as "click on nothing".
  const justDragged = useRef(false);

  const polygons = edited ?? data?.polygons ?? [];
  const style: MaskStyle = editedStyle ?? data?.style ?? 'black';
  const cameraPolygons = data?.cameraPolygons ?? [];
  const canEdit = !!data?.canEdit;
  const dirty = edited !== null || editedStyle !== null;
  const fillFor = (s: MaskStyle | undefined, opacity: number) =>
    s === 'pixelate' ? `url(#${patternId})` : `rgba(0,0,0,${opacity})`;

  useEffect(() => {
    const frame = frameRef.current;
    if (!frame) return;
    const observer = new ResizeObserver(([entry]) => {
      setSize({ w: entry.contentRect.width, h: entry.contentRect.height });
    });
    observer.observe(frame);
    return () => observer.disconnect();
  }, [data]);

  const mutation = useMutation({
    mutationFn: () => save(polygons, style),
    onSuccess: (result) => {
      queryClient.setQueryData(queryKey, result);
      setEdited(null);
      setEditedStyle(null);
      setSelected(null);
    },
  });

  function update(next: MaskPolygon[]) {
    setEdited(next);
    mutation.reset();
  }

  function pointAt(e: { clientX: number; clientY: number }): [number, number] {
    const rect = frameRef.current!.getBoundingClientRect();
    return [clamp((e.clientX - rect.left) / rect.width), clamp((e.clientY - rect.top) / rect.height)];
  }

  function startDrawing() {
    setSelected(null);
    setDrawing([]);
    frameRef.current?.focus();
  }

  function finishDrawing() {
    if (drawing && drawing.length >= 3) {
      update([...polygons, drawing]);
      setSelected(polygons.length);
    }
    setDrawing(null);
    setHover(null);
  }

  function cancelDrawing() {
    setDrawing(null);
    setHover(null);
  }

  function removeSelected() {
    if (selected === null) return;
    update(polygons.filter((_, i) => i !== selected));
    setSelected(null);
  }

  function onFrameClick(e: ReactMouseEvent) {
    if (justDragged.current) {
      justDragged.current = false;
      return;
    }
    if (!canEdit) return;
    if (!drawing) {
      setSelected(null);
      return;
    }
    const p = pointAt(e);
    if (drawing.length >= 3) {
      const [fx, fy] = drawing[0];
      const dx = (p[0] - fx) * size.w;
      const dy = (p[1] - fy) * size.h;
      if (Math.hypot(dx, dy) <= CLOSE_RADIUS_PX) {
        finishDrawing();
        return;
      }
    }
    setDrawing([...drawing, p]);
  }

  function onPointerMove(e: ReactPointerEvent) {
    if (dragging) {
      const p = pointAt(e);
      update(
        polygons.map((poly, i) =>
          i === dragging.polygon ? poly.map((pt, j) => (j === dragging.point ? p : pt)) : poly
        )
      );
      justDragged.current = true;
    } else if (drawing) {
      setHover(pointAt(e));
    }
  }

  function onPointerUp(e: ReactPointerEvent) {
    if (dragging) {
      frameRef.current?.releasePointerCapture(e.pointerId);
      setDragging(null);
    }
  }

  function onKeyDown(e: KeyboardEvent) {
    if (drawing) {
      if (e.key === 'Enter') finishDrawing();
      else if (e.key === 'Escape') cancelDrawing();
      else if (e.key === 'Backspace') setDrawing(drawing.slice(0, -1));
      else return;
      e.preventDefault();
    } else if (selected !== null && (e.key === 'Delete' || e.key === 'Backspace')) {
      removeSelected();
      e.preventDefault();
    } else if (selected !== null && e.key === 'Escape') {
      setSelected(null);
      e.preventDefault();
    }
  }

  const px = (poly: MaskPolygon) => poly.map(([x, y]) => `${x * size.w},${y * size.h}`).join(' ');

  return (
    <Card>
      <CardHeader>
        <CardTitle>{title}</CardTitle>
        <p className="text-sm text-muted-foreground">{description}</p>
      </CardHeader>
      <CardContent className="space-y-4">
        {isLoading && <Loader2 className="h-6 w-6 animate-spin text-primary" />}
        {error && <p className="text-sm text-destructive">{errorMessage(error, 'Failed to load the privacy mask')}</p>}
        {data && (
          <>
            <div
              ref={frameRef}
              tabIndex={canEdit ? 0 : undefined}
              onKeyDown={onKeyDown}
              onClick={onFrameClick}
              onPointerMove={onPointerMove}
              onPointerUp={onPointerUp}
              onPointerLeave={() => setHover(null)}
              className={`relative select-none overflow-hidden rounded-md border outline-none focus-visible:ring-2 focus-visible:ring-ring ${
                drawing ? 'cursor-crosshair' : ''
              } ${drawing || selected !== null ? 'touch-none' : ''}`}
            >
              {data.latestImageId != null && !imageFailed ? (
                <img
                  src={getImageUrl(data.latestImageId)}
                  alt="Latest photo"
                  draggable={false}
                  className="block w-full h-auto"
                  onError={() => setImageFailed(true)}
                />
              ) : (
                <div className="aspect-[4/3] w-full bg-muted flex items-start p-3">
                  <p className="text-sm text-muted-foreground">No photo to draw on yet - the frame is 4:3.</p>
                </div>
              )}
              <svg className="absolute inset-0 h-full w-full" viewBox={`0 0 ${size.w || 1} ${size.h || 1}`}>
                <defs>
                  {/* Stands in for pixelation, which only the server does. */}
                  <pattern id={patternId} width={16} height={16} patternUnits="userSpaceOnUse">
                    <rect width={16} height={16} fill="rgba(120,120,120,0.75)" />
                    <rect width={8} height={8} fill="rgba(70,70,70,0.75)" />
                    <rect x={8} y={8} width={8} height={8} fill="rgba(70,70,70,0.75)" />
                  </pattern>
                </defs>
                {cameraPolygons.map((poly, i) => (
                  <polygon
                    key={`camera-${i}`}
                    points={px(poly)}
                    fill={fillFor(data.cameraStyle, 0.45)}
                    stroke="#f59e0b"
                    strokeWidth={2}
                    strokeDasharray="6 4"
                    pointerEvents="none"
                  />
                ))}
                {polygons.map((poly, i) => (
                  <polygon
                    key={i}
                    points={px(poly)}
                    fill={fillFor(style, selected === i ? 0.5 : 0.7)}
                    fillOpacity={style === 'pixelate' && selected === i ? 0.7 : undefined}
                    stroke={selected === i ? '#3b82f6' : '#ef4444'}
                    strokeWidth={selected === i ? 3 : 2}
                    className={canEdit && !drawing ? 'cursor-pointer' : undefined}
                    pointerEvents={drawing ? 'none' : undefined}
                    onClick={(e) => {
                      if (!canEdit || drawing || justDragged.current) return;
                      e.stopPropagation();
                      setSelected(i);
                      frameRef.current?.focus();
                    }}
                  />
                ))}
                {selected !== null &&
                  polygons[selected]?.map(([x, y], j) => (
                    <circle
                      key={`handle-${j}`}
                      cx={x * size.w}
                      cy={y * size.h}
                      r={7}
                      fill="white"
                      stroke="#3b82f6"
                      strokeWidth={2}
                      className="cursor-move"
                      onPointerDown={(e) => {
                        e.stopPropagation();
                        // Swallows the click that follows, even with no movement - it would
                        // otherwise land on the frame and deselect the area.
                        justDragged.current = true;
                        frameRef.current?.setPointerCapture(e.pointerId);
                        setDragging({ polygon: selected, point: j });
                      }}
                    />
                  ))}
                {drawing && drawing.length > 0 && (
                  <>
                    <polyline
                      points={px(hover ? [...drawing, hover] : drawing)}
                      fill="rgba(59,130,246,0.2)"
                      stroke="#3b82f6"
                      strokeWidth={2}
                      strokeDasharray="6 4"
                      pointerEvents="none"
                    />
                    {drawing.map(([x, y], j) => (
                      <circle
                        key={`draw-${j}`}
                        cx={x * size.w}
                        cy={y * size.h}
                        r={j === 0 && drawing.length >= 3 ? CLOSE_RADIUS_PX - 4 : 4}
                        fill={j === 0 && drawing.length >= 3 ? 'rgba(59,130,246,0.4)' : '#3b82f6'}
                        stroke="white"
                        strokeWidth={1.5}
                        pointerEvents="none"
                      />
                    ))}
                  </>
                )}
              </svg>
            </div>

            {cameraPolygons.length > 0 && (
              <p className="text-xs text-muted-foreground">
                Dashed amber areas are the camera's own mask, set by the team that owns it - they're{' '}
                {data.cameraStyle === 'pixelate' ? 'pixelated' : 'blacked out'} too.
              </p>
            )}

            <div className="flex flex-wrap items-center gap-3">
              <span className="text-sm font-medium">Hide areas by</span>
              {canEdit ? (
                <div className="inline-flex rounded-md border p-0.5" role="radiogroup" aria-label="Mask style">
                  {(Object.keys(STYLE_LABELS) as MaskStyle[]).map((s) => (
                    <Button
                      key={s}
                      type="button"
                      size="sm"
                      variant={style === s ? 'default' : 'ghost'}
                      role="radio"
                      aria-checked={style === s}
                      className="h-7"
                      onClick={() => {
                        setEditedStyle(s === data.style ? null : s);
                        mutation.reset();
                      }}
                    >
                      {STYLE_LABELS[s]}
                    </Button>
                  ))}
                </div>
              ) : (
                <span className="text-sm">{STYLE_LABELS[style]}</span>
              )}
              <span className="text-xs text-muted-foreground">
                {style === 'pixelate'
                  ? 'Coarse blocks - shapes and colours still show, detail does not.'
                  : 'Solid black - nothing shows.'}
              </span>
            </div>

            {canEdit && (
              <div className="flex flex-wrap items-center gap-2">
                {drawing ? (
                  <>
                    <Button type="button" size="sm" onClick={finishDrawing} disabled={drawing.length < 3}>
                      <Check className="h-4 w-4 mr-2" />
                      Finish area
                    </Button>
                    <Button
                      type="button"
                      size="sm"
                      variant="outline"
                      onClick={() => setDrawing(drawing.slice(0, -1))}
                      disabled={drawing.length === 0}
                    >
                      <Undo2 className="h-4 w-4 mr-2" />
                      Undo point
                    </Button>
                    <Button type="button" size="sm" variant="ghost" onClick={cancelDrawing}>
                      <X className="h-4 w-4 mr-2" />
                      Cancel
                    </Button>
                    <span className="text-xs text-muted-foreground">
                      Click to add corners; click the first corner or press Enter to finish.
                    </span>
                  </>
                ) : (
                  <>
                    <Button type="button" size="sm" variant="outline" onClick={startDrawing}>
                      <Plus className="h-4 w-4 mr-2" />
                      Add area
                    </Button>
                    {selected !== null && (
                      <Button type="button" size="sm" variant="outline" onClick={removeSelected}>
                        <Trash2 className="h-4 w-4 mr-2" />
                        Delete area
                      </Button>
                    )}
                    {selected === null && polygons.length > 0 && (
                      <span className="text-xs text-muted-foreground">Click an area to move its corners or delete it.</span>
                    )}
                  </>
                )}
              </div>
            )}

            {canEdit && dirty && !drawing && (
              <div className="flex flex-wrap items-center gap-2 border-t pt-4">
                <Button type="button" onClick={() => mutation.mutate()} disabled={mutation.isPending}>
                  {mutation.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
                  Save mask
                </Button>
                <Button
                  type="button"
                  variant="ghost"
                  onClick={() => {
                    setEdited(null);
                    setEditedStyle(null);
                    setSelected(null);
                  }}
                  disabled={mutation.isPending}
                >
                  Discard changes
                </Button>
              </div>
            )}
            {mutation.isError && <p className="text-sm text-destructive">{errorMessage(mutation.error, 'Failed to save the mask')}</p>}
            {mutation.isSuccess && !dirty && (
              <p className="text-sm text-muted-foreground">
                Saved. New photos will be masked as they arrive - request a photo to check it.
              </p>
            )}

            <p className="text-xs text-muted-foreground">
              Masked areas are hidden in photos when they reach the server, before they're stored. Photos already
              taken aren't changed, and the photo above may already show areas masked earlier.
            </p>
          </>
        )}
      </CardContent>
    </Card>
  );
}
