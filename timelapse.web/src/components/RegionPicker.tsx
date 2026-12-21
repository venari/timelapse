import { useRef, useState, type PointerEvent as ReactPointerEvent } from 'react';

// An area of a photo, as fractions of its width and height.
interface Region {
  x: number;
  y: number;
  w: number;
  h: number;
}

// "x,y,w,h" - how a Region field is stored (see SourceFieldType.Region in the API).
function parseRegion(value: string): Region | null {
  const parts = value.split(',').map(Number);
  if (parts.length !== 4 || parts.some((n) => !Number.isFinite(n))) return null;
  const [x, y, w, h] = parts;
  return w > 0 && h > 0 ? { x, y, w, h } : null;
}

function formatRegion(r: Region): string {
  return [r.x, r.y, r.w, r.h].map((n) => n.toFixed(4)).join(',');
}

const clamp = (n: number) => Math.min(1, Math.max(0, n));

// Drag on a sample photo to mark an area. Any image source works (a proxied photo or a data URL).
export function RegionPicker({ imageUrl, value, onChange }: { imageUrl: string; value: string; onChange: (value: string) => void }) {
  const frameRef = useRef<HTMLDivElement>(null);
  const [drag, setDrag] = useState<{ from: { x: number; y: number }; to: { x: number; y: number } } | null>(null);

  const point = (e: ReactPointerEvent) => {
    const box = frameRef.current!.getBoundingClientRect();
    return { x: clamp((e.clientX - box.left) / box.width), y: clamp((e.clientY - box.top) / box.height) };
  };
  const toRegion = (a: { x: number; y: number }, b: { x: number; y: number }): Region => ({
    x: Math.min(a.x, b.x),
    y: Math.min(a.y, b.y),
    w: Math.abs(a.x - b.x),
    h: Math.abs(a.y - b.y),
  });

  const shown = drag ? toRegion(drag.from, drag.to) : parseRegion(value);

  return (
    <div className="space-y-1">
      <div
        ref={frameRef}
        className="relative inline-block max-w-full cursor-crosshair select-none touch-none rounded border overflow-hidden"
        onPointerDown={(e) => {
          e.preventDefault();
          frameRef.current?.setPointerCapture(e.pointerId);
          const p = point(e);
          setDrag({ from: p, to: p });
        }}
        onPointerMove={(e) => drag && setDrag({ ...drag, to: point(e) })}
        onPointerUp={(e) => {
          if (!drag) return;
          frameRef.current?.releasePointerCapture(e.pointerId);
          const r = toRegion(drag.from, point(e));
          setDrag(null);
          // A click without a drag leaves the box as it was.
          if (r.w > 0.005 && r.h > 0.005) onChange(formatRegion(r));
        }}
      >
        <img src={imageUrl} alt="Sample photo - drag to mark the area" className="block max-w-full" draggable={false} />
        {shown && (
          <div
            className="absolute border-2 border-amber-400 bg-amber-400/15 shadow-[0_0_0_9999px_rgba(0,0,0,0.35)] pointer-events-none"
            style={{ left: `${shown.x * 100}%`, top: `${shown.y * 100}%`, width: `${shown.w * 100}%`, height: `${shown.h * 100}%` }}
          />
        )}
      </div>
      <p className="text-xs text-muted-foreground">Drag on the photo to draw the box.</p>
    </div>
  );
}
