import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Textarea } from '@/components/ui/textarea';
import { selectClass } from '@/lib/siteUi';
import { RegionPicker } from '@/components/RegionPicker';
import { PageImagePicker } from '@/components/PageImagePicker';
import type { FindImagesResult, SourceField } from '@/types';

// One field of a descriptor-driven form - an external feed source's settings, or a storage
// provider's. The API describes the fields (SourceField); secrets show as "saved" once set.
export function DescriptorFieldInput({
  field,
  sampleImage,
  onFindImages,
  value,
  isSet,
  onChange,
  onClear,
}: {
  field: SourceField;
  // For a Region field: the photo to draw on (feeds only).
  sampleImage?: string | null;
  // For an ImageSelector field: lists the images on the feed's page (feeds only).
  onFindImages?: () => Promise<FindImagesResult>;
  value: string;
  isSet: boolean;
  onChange: (value: string) => void;
  onClear: () => void;
}) {
  const id = `field-${field.key}`;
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
  } else if (field.type === 'ImageSelector' && onFindImages) {
    input = <PageImagePicker id={id} value={value} placeholder={field.placeholder ?? undefined} onChange={onChange} onFind={onFindImages} />;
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
