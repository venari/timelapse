import { API_BASE_URL } from '@/api/client';

export function getLogUrl(deviceId: number, date: string): string {
  return `${API_BASE_URL}/api/Log?deviceId=${deviceId}&date=${date}`;
}

export function getCoreDumpUrl(deviceId: number, fileName: string): string {
  return `${API_BASE_URL}/api/Log/CoreDump/${fileName}?deviceId=${deviceId}`;
}
