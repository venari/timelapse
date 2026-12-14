import { useRef, useState } from 'react';
import axios from 'axios';
import { Link } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '@/api/client';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Button } from '@/components/ui/button';
import { Loader2, Trash2, Upload } from 'lucide-react';
import type { DeviceRef } from '@/types';

// The API answers a rejected upload with 400 and {error: "..."} (FirmwareService.Upload).
function errorMessage(error: unknown): string {
  if (axios.isAxiosError(error) && typeof error.response?.data?.error === 'string') {
    return error.response.data.error;
  }
  return error instanceof Error ? error.message : 'Something went wrong';
}

function DeviceLinks({ devices }: { devices: DeviceRef[] }) {
  if (devices.length === 0) return <span className="text-muted-foreground">-</span>;
  return (
    <div className="flex flex-col">
      {devices.map((d) => (
        <Link key={d.id} to={`/device/${d.id}/edit`} className="hover:underline">
          {d.name}
        </Link>
      ))}
    </div>
  );
}

// Firmware images for over-the-air updates - see FirmwareController / Firmware in timelapse.core.
// Upload here (or with esp32/envirocam/scripts/upload_firmware.py), then choose one per device
// under Firmware on the device edit page.
export function Firmware() {
  const queryClient = useQueryClient();
  const fileInput = useRef<HTMLInputElement>(null);
  const [file, setFile] = useState<File | null>(null);
  const [notes, setNotes] = useState('');

  const { data: images, isLoading, error } = useQuery({
    queryKey: ['firmware'],
    queryFn: api.getFirmware,
  });

  const upload = useMutation({
    mutationFn: () => api.uploadFirmware(file!, notes),
    onSuccess: () => {
      setFile(null);
      setNotes('');
      if (fileInput.current) fileInput.current.value = '';
      queryClient.invalidateQueries({ queryKey: ['firmware'] });
    },
  });

  const remove = useMutation({
    mutationFn: (id: number) => api.deleteFirmware(id),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['firmware'] });
      queryClient.invalidateQueries({ queryKey: ['device'] });
    },
  });

  return (
    <div className="container mx-auto py-8 px-4">
      <div className="mb-6">
        <h1 className="text-4xl font-bold mb-2">Firmware</h1>
        <p className="text-muted-foreground">
          ESP32 images for over-the-air updates. Upload a build (
          <code className="break-all">esp32/envirocam/.pio/build/&lt;env&gt;/firmware.bin</code>, or run{' '}
          <code>scripts/upload_firmware.py</code>), then choose it under Firmware on a device's edit
          page. The version and board are read from the image itself.
        </p>
      </div>

      <Card className="mb-6">
        <CardHeader>
          <CardTitle>Upload</CardTitle>
        </CardHeader>
        <CardContent>
          <form
            className="grid gap-4 md:grid-cols-[1fr_1fr_auto] md:items-end"
            onSubmit={(e) => {
              e.preventDefault();
              if (file) upload.mutate();
            }}
          >
            <div className="space-y-2">
              <Label htmlFor="firmwareFile">Firmware Image (.bin)</Label>
              <Input
                id="firmwareFile"
                ref={fileInput}
                type="file"
                accept=".bin"
                onChange={(e) => setFile(e.target.files?.[0] ?? null)}
              />
            </div>
            <div className="space-y-2">
              <Label htmlFor="firmwareNotes">Notes</Label>
              <Input
                id="firmwareNotes"
                maxLength={200}
                placeholder="What changed"
                value={notes}
                onChange={(e) => setNotes(e.target.value)}
              />
            </div>
            <Button type="submit" disabled={!file || upload.isPending}>
              {upload.isPending ? <Loader2 className="h-4 w-4 mr-2 animate-spin" /> : <Upload className="h-4 w-4 mr-2" />}
              Upload
            </Button>
          </form>
          {upload.isError && <p className="mt-3 text-sm text-destructive">{errorMessage(upload.error)}</p>}
          {upload.isSuccess && (
            <p className="mt-3 text-sm text-green-700">
              Uploaded {upload.data.version} for {upload.data.board}.
            </p>
          )}
        </CardContent>
      </Card>

      {isLoading && (
        <div className="flex justify-center py-12">
          <Loader2 className="h-8 w-8 animate-spin text-primary" />
        </div>
      )}
      {error && <p className="text-destructive">{errorMessage(error)}</p>}
      {remove.isError && <p className="mb-4 text-sm text-destructive">{errorMessage(remove.error)}</p>}

      {images && images.length === 0 && (
        <p className="text-muted-foreground">No firmware uploaded yet.</p>
      )}
      {images && images.length > 0 && (
        <div className="overflow-x-auto rounded-md border">
          <table className="w-full text-sm">
            <thead className="bg-muted/50 text-left">
              <tr>
                <th className="px-3 py-2 font-medium">Version</th>
                <th className="px-3 py-2 font-medium">Board</th>
                <th className="px-3 py-2 font-medium">Size</th>
                <th className="px-3 py-2 font-medium">Uploaded</th>
                <th className="px-3 py-2 font-medium">Notes</th>
                <th className="px-3 py-2 font-medium">Targeted By</th>
                <th className="px-3 py-2 font-medium">Running On</th>
                <th className="px-3 py-2" />
              </tr>
            </thead>
            <tbody className="divide-y">
              {images.map((f) => (
                <tr key={f.id} className="align-top">
                  <td className="px-3 py-2"><code>{f.version}</code></td>
                  <td className="px-3 py-2">{f.board}</td>
                  <td className="px-3 py-2 whitespace-nowrap">{Math.round(f.sizeBytes / 1024)} KB</td>
                  <td className="px-3 py-2">
                    {new Date(f.uploadedAt).toLocaleString()}
                    {f.uploadedBy && <div className="text-muted-foreground">{f.uploadedBy}</div>}
                  </td>
                  <td className="px-3 py-2">{f.notes}</td>
                  <td className="px-3 py-2"><DeviceLinks devices={f.targetedBy} /></td>
                  <td className="px-3 py-2"><DeviceLinks devices={f.runningOn} /></td>
                  <td className="px-3 py-2">
                    <Button
                      variant="outline"
                      size="icon"
                      aria-label={`Delete ${f.version}`}
                      disabled={remove.isPending}
                      onClick={() => {
                        const warning = f.targetedBy.length > 0
                          ? ` ${f.targetedBy.length} device(s) targeting it will stop being offered an update.`
                          : '';
                        if (confirm(`Delete ${f.version}?${warning}`)) remove.mutate(f.id);
                      }}
                    >
                      <Trash2 className="h-4 w-4" />
                    </Button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}
