import { useQuery } from '@tanstack/react-query';
import { api } from '@/api/client';
import { Button } from '@/components/ui/button';
import { ImagePlayer } from '@/components/ImagePlayer';
import { timelineSchedule } from '@/lib/siteUi';
import { Flag, FlagOff } from 'lucide-react';
import type { ImageSource } from '@/types';

type Frame = { id: number; timestamp: string };
const HOUR = 60 * 60 * 1000;

interface Props {
  source: ImageSource;
  /** The camera the event is on - its sleep schedule shades overnight gaps. */
  deviceId: number;
  /** Where to open: the frame the event was started from, or the event being edited. */
  around: { start: string; end: string };
  currentImage: Frame | null;
  onNavigate: (image: Frame) => void;
  startTime: string | null;
  endTime: string | null;
  onStart: (timestamp: string) => void;
  onEnd: (timestamp: string) => void;
}

// The event pages' "Browse frames": the same player and timeline as the camera and site pages
// (opening on the hours around the event), with the chosen start and end marked on the timeline.
export function EventFramePicker({
  source,
  deviceId,
  around,
  currentImage,
  onNavigate,
  startTime,
  endTime,
  onStart,
  onEnd,
}: Props) {
  // The camera's sleep schedule, so overnight gaps read as expected. A site user may not be able
  // to see the camera itself (e.g. leased in), so this is optional.
  const { data: device } = useQuery({
    queryKey: ['device', deviceId],
    queryFn: () => api.getDevice(deviceId),
    retry: false,
  });
  const schedule = device ? timelineSchedule(device) : undefined;

  const start = new Date(around.start).getTime();
  const end = new Date(around.end).getTime();
  const markers = [
    ...(startTime ? [{ time: new Date(startTime).getTime(), label: 'Start' }] : []),
    ...(endTime ? [{ time: new Date(endTime).getTime(), label: 'End' }] : []),
  ];

  return (
    <ImagePlayer
      source={source}
      title="Browse frames"
      hideCreateEvent
      defaultView={{ from: start - 6 * HOUR, to: end + 6 * HOUR, at: start }}
      onFrameChange={onNavigate}
      markers={markers}
      night={schedule?.night}
      gapThresholdMs={schedule?.gapThresholdMs}
      actions={
        <div className="flex flex-wrap items-center justify-center gap-x-6 gap-y-2 border-t pt-4 text-sm">
          <Button
            type="button"
            variant="secondary"
            disabled={!currentImage}
            onClick={() => currentImage && onStart(currentImage.timestamp)}
          >
            <Flag className="h-4 w-4 mr-2" />
            Mark as Start
          </Button>
          <span>
            <span className="text-muted-foreground">Start: </span>
            {startTime ? new Date(startTime).toLocaleString() : '—'}
          </span>
          <Button
            type="button"
            variant="secondary"
            disabled={!currentImage}
            onClick={() => currentImage && onEnd(currentImage.timestamp)}
          >
            <FlagOff className="h-4 w-4 mr-2" />
            Mark as End
          </Button>
          <span>
            <span className="text-muted-foreground">End: </span>
            {endTime ? new Date(endTime).toLocaleString() : '—'}
          </span>
        </div>
      }
    />
  );
}
