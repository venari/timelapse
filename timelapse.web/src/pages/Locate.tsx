import { useEffect, useRef, useState } from 'react';
import { Card, CardContent, CardHeader, CardTitle, CardDescription } from '@/components/ui/card';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Check, Copy, Loader2, MapPin } from 'lucide-react';

// Public helper page for installers. The camera's setup-AP page is plain HTTP, so browsers
// refuse it navigator.geolocation; this page (served over HTTPS) gets the phone's position and
// copies it in the "lat, lon" format the setup page's "Camera location" paste box accepts.
// It lives outside <Layout> and makes no API calls, so it works without signing in.

const GOOD_ACCURACY_M = 10;

type Fix = { lat: number; lon: number; accuracy: number; time: number };

function formatCoords(fix: Fix) {
  return `${fix.lat.toFixed(6)}, ${fix.lon.toFixed(6)}`;
}

export function Locate() {
  const [fix, setFix] = useState<Fix | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  const [watching, setWatching] = useState(true);
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (!watching) return;
    if (!window.isSecureContext || !navigator.geolocation) {
      setError('This browser will not share its location with this page.');
      return;
    }
    const id = navigator.geolocation.watchPosition(
      (p) => {
        setError(null);
        setFix((prev) => {
          const next = {
            lat: p.coords.latitude,
            lon: p.coords.longitude,
            accuracy: p.coords.accuracy,
            time: p.timestamp,
          };
          // Keep the best fix seen so the reading doesn't jump back to a worse one,
          // unless the old one is stale (phone has moved / been a while).
          if (prev && prev.accuracy < next.accuracy && next.time - prev.time < 30000) return prev;
          return next;
        });
      },
      (e) => {
        setError(
          e.code === e.PERMISSION_DENIED
            ? 'Location permission was denied. Allow location for this site in your browser settings and reload.'
            : `Could not get location (${e.message}).`,
        );
      },
      { enableHighAccuracy: true, maximumAge: 0, timeout: 30000 },
    );
    return () => navigator.geolocation.clearWatch(id);
  }, [watching]);

  const text = fix ? formatCoords(fix) : '';
  const good = fix !== null && fix.accuracy <= GOOD_ACCURACY_M;

  const copy = async () => {
    if (!text) return;
    try {
      await navigator.clipboard.writeText(text);
      setCopied(true);
      setTimeout(() => setCopied(false), 2500);
    } catch {
      // Clipboard API blocked - select the text so the user can copy it by hand.
      inputRef.current?.focus();
      inputRef.current?.select();
    }
  };

  return (
    <div className="min-h-screen flex items-start sm:items-center justify-center bg-background px-4 py-8">
      <Card className="w-full max-w-md">
        <CardHeader className="items-center text-center space-y-2">
          <MapPin className="h-8 w-8" />
          <CardTitle>Camera location</CardTitle>
          <CardDescription>
            Copy this phone's position for the camera setup page
          </CardDescription>
        </CardHeader>
        <CardContent className="space-y-4">
          <ol className="list-decimal pl-5 text-sm space-y-1 text-muted-foreground">
            <li>Open this page <b>before</b> joining the camera's WiFi hotspot.</li>
            <li>Stand at the camera and wait for accuracy of about {GOOD_ACCURACY_M} m or better.</li>
            <li>Tap <b>Copy</b>.</li>
            <li>Join the camera hotspot, paste into "Camera location" and tap <b>Save pasted location</b>.</li>
          </ol>

          {error && <p className="text-sm text-destructive">{error}</p>}

          {!fix && !error && (
            <p className="flex items-center text-sm text-muted-foreground">
              <Loader2 className="h-4 w-4 mr-2 animate-spin" /> Getting location...
            </p>
          )}

          {fix && (
            <>
              <Input
                ref={inputRef}
                readOnly
                value={text}
                onFocus={(e) => e.target.select()}
                className="font-mono text-center text-lg"
              />
              <p className={`text-sm text-center ${good ? 'text-green-600' : 'text-amber-600'}`}>
                Accuracy ±{Math.round(fix.accuracy)} m
                {!good && ' - still improving, keep waiting'}
                {watching ? '' : ' (paused)'}
              </p>
              <Button className="w-full" onClick={copy}>
                {copied ? <Check className="h-4 w-4 mr-2" /> : <Copy className="h-4 w-4 mr-2" />}
                {copied ? 'Copied' : 'Copy'}
              </Button>
              <div className="flex justify-between text-sm">
                <a
                  className="underline"
                  href={`https://www.google.com/maps/search/?api=1&query=${fix.lat},${fix.lon}`}
                  target="_blank"
                  rel="noreferrer"
                >
                  Check on map
                </a>
                <button className="underline" onClick={() => setWatching((w) => !w)}>
                  {watching ? 'Pause updates' : 'Resume updates'}
                </button>
              </div>
            </>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
