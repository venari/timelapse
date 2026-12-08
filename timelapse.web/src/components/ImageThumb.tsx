import { useState } from 'react';
import { getImageUrl } from '@/lib/imageUtils';

// An image thumbnail that says so when the file can't be loaded (e.g. images from before Oct
// 2024, whose blob container no longer exists) instead of showing a broken image.
export function ImageThumb({ imageId, alt }: { imageId: number; alt: string }) {
  const [failed, setFailed] = useState<number | null>(null);
  if (failed === imageId) {
    return (
      <div className="w-full h-full flex items-center justify-center">
        <p className="text-sm text-muted-foreground">Image no longer available</p>
      </div>
    );
  }
  return <img src={getImageUrl(imageId)} alt={alt} className="w-full h-full object-cover" onError={() => setFailed(imageId)} />;
}
