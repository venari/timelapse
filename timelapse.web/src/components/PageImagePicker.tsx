import { useState } from 'react';
import { Check, ImageOff, Loader2, Search } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { errorMessage } from '@/api/client';
import type { FindImagesResult, PageImage } from '@/types';

// Picks the image a web page feed fetches. "Find images" asks the API for every image on the
// page, each with a selector that keeps finding it when the page is republished; clicking one
// sets the field. The selector box stays editable for unusual pages.
export function PageImagePicker({
  id,
  value,
  placeholder,
  onChange,
  onFind,
}: {
  id: string;
  value: string;
  placeholder?: string;
  onChange: (value: string) => void;
  onFind: () => Promise<FindImagesResult>;
}) {
  const [result, setResult] = useState<FindImagesResult | null>(null);
  const [finding, setFinding] = useState(false);

  const find = async () => {
    setFinding(true);
    try {
      setResult(await onFind());
    } catch (e) {
      setResult({ ok: false, error: errorMessage(e) });
    } finally {
      setFinding(false);
    }
  };

  const images = result?.images ?? [];
  return (
    <div className="space-y-3">
      <div className="flex gap-2">
        <Input id={id} value={value} placeholder={placeholder} className="font-mono text-sm" onChange={(e) => onChange(e.target.value)} />
        <Button type="button" variant="outline" disabled={finding} onClick={find}>
          {finding ? <Loader2 className="h-4 w-4 mr-2 animate-spin" /> : <Search className="h-4 w-4 mr-2" />}
          Find images
        </Button>
      </div>
      {result && !result.ok && <p className="text-sm text-destructive">{result.error}</p>}
      {result?.ok && result.note && <p className="text-sm text-muted-foreground">{result.note}</p>}
      {images.length > 0 && (
        <div className="grid grid-cols-2 sm:grid-cols-3 gap-3">
          {images.map((image) => (
            <ImageChoice key={image.url} image={image} selected={image.selector === value.trim()} onPick={() => onChange(image.selector)} />
          ))}
        </div>
      )}
    </div>
  );
}

function ImageChoice({ image, selected, onPick }: { image: PageImage; selected: boolean; onPick: () => void }) {
  const [failed, setFailed] = useState(false);
  const file = decodeURIComponent(new URL(image.url).pathname.split('/').pop() || image.url);
  return (
    <button
      type="button"
      onClick={onPick}
      title={image.url}
      className={`text-left rounded-md border overflow-hidden transition hover:border-primary ${selected ? 'ring-2 ring-primary border-primary' : ''}`}
    >
      <div className="aspect-video bg-muted flex items-center justify-center relative">
        {failed ? (
          <ImageOff className="h-6 w-6 text-muted-foreground" />
        ) : (
          // Shown straight from the page's own site; no-referrer so it isn't told where from.
          <img src={image.url} alt={image.alt ?? ''} referrerPolicy="no-referrer" loading="lazy" className="w-full h-full object-contain" onError={() => setFailed(true)} />
        )}
        {selected && (
          <span className="absolute top-1 right-1 rounded-full bg-primary text-primary-foreground p-0.5">
            <Check className="h-3 w-3" />
          </span>
        )}
      </div>
      <div className="p-2 space-y-0.5">
        <p className="text-xs font-medium truncate">{image.alt || file}</p>
        <p className="text-xs text-muted-foreground truncate">
          {image.kind !== 'image' ? `${image.kind} · ` : ''}
          {image.width && image.height ? `${image.width}×${image.height} · ` : ''}
          <span className="font-mono">{image.selector}</span>
        </p>
      </div>
    </button>
  );
}
