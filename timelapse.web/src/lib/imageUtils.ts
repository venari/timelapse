import { API_BASE_URL } from '@/api/client';

export function getImageUrl(imageId: number): string {
  return `${API_BASE_URL}/api/Image/Proxy/${imageId}`;
}
