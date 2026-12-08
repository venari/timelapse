import { useEffect, useRef, useState } from 'react';
import L from 'leaflet';
import 'leaflet/dist/leaflet.css';
import { format } from 'date-fns';
import { NZ_CENTER, conePoints, pixelsToMetres } from '@/lib/geo';
import type { LocationHistory } from '@/types';

const CONE_PX = 70;

export interface MapFocus {
  latitude: number;
  longitude: number;
  // Changes on every request, so asking for the same place twice still moves the map.
  key: number;
}

interface Props {
  history: LocationHistory;
  /** Number shown on each viewpoint's pin, by viewpoint id (same numbers as the timeline). */
  viewpointNumbers: Map<number, number>;
  fov: number;
  basemapUrl: string | null;
  focus: MapFocus | null;
}

const numberIcon = (n: number) =>
  L.divIcon({
    className: '',
    html: `<div style="width:22px;height:22px;border-radius:50%;background:#dc2626;color:white;font:600 12px/22px system-ui;text-align:center;border:2px solid white;box-shadow:0 0 4px rgba(0,0,0,.6)">${n}</div>`,
    iconSize: [22, 22],
    iconAnchor: [11, 11],
  });

// Read-only map of everywhere a camera has been: numbered viewpoint pins with view cones (red),
// GPS fixes it reported (blue), and old hand-entered positions (grey).
export function LocationHistoryMap({ history, viewpointNumbers, fov, basemapUrl, focus }: Props) {
  const containerRef = useRef<HTMLDivElement>(null);
  const mapRef = useRef<L.Map | null>(null);
  const osmRef = useRef<L.TileLayer | null>(null);
  const aerialRef = useRef<L.TileLayer | null>(null);
  const layerRef = useRef<L.LayerGroup | null>(null);
  const framedRef = useRef(false);
  const [zoom, setZoom] = useState(0);

  useEffect(() => {
    if (!containerRef.current || mapRef.current) return;
    const map = L.map(containerRef.current);
    mapRef.current = map;
    // Leaflet needs a view before converting pixels to distances (the cones do).
    map.setView(NZ_CENTER, 5);
    osmRef.current = L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
      maxZoom: 21,
      maxNativeZoom: 19,
      attribution: '© OpenStreetMap',
    }).addTo(map);
    aerialRef.current = L.tileLayer('', {
      maxZoom: 21,
      attribution:
        '© <a href="//www.linz.govt.nz/linz-copyright">LINZ CC BY 4.0</a> © <a href="//www.linz.govt.nz/data/linz-data/linz-basemaps/data-attribution">Imagery Basemap contributors</a>',
    });
    L.control.layers({ Map: osmRef.current, Aerial: aerialRef.current }).addTo(map);
    map.on('zoomend', () => setZoom(map.getZoom()));
    return () => {
      map.remove();
      mapRef.current = null;
      layerRef.current = null;
      framedRef.current = false;
    };
  }, []);

  useEffect(() => {
    const map = mapRef.current;
    if (!map || !basemapUrl || !aerialRef.current) return;
    aerialRef.current.setUrl(basemapUrl);
    if (osmRef.current && map.hasLayer(osmRef.current)) {
      map.removeLayer(osmRef.current);
      aerialRef.current.addTo(map);
    }
  }, [basemapUrl]);

  // Everything, redrawn on zoom so the cones keep their on-screen size.
  useEffect(() => {
    const map = mapRef.current;
    if (!map) return;
    layerRef.current?.remove();
    const group = L.layerGroup();
    const points: L.LatLng[] = [];

    history.manualPositions.forEach((p) => {
      const at = L.latLng(p.latitude, p.longitude);
      points.push(at);
      L.circleMarker(at, { radius: 6, color: '#4b5563', fillColor: '#9ca3af', fillOpacity: 0.9, weight: 2 })
        .bindTooltip(`Hand-entered position, ${format(new Date(p.timestamp), 'PP')}${p.description ? ` - ${p.description}` : ''}`)
        .addTo(group);
    });

    history.gpsFixes.forEach((f) => {
      const at = L.latLng(f.latitude, f.longitude);
      points.push(at);
      L.circleMarker(at, { radius: 4, color: '#2563eb', fillColor: '#2563eb', fillOpacity: 0.6, weight: 1 })
        .bindTooltip(`GPS fix, ${format(new Date(f.timestamp), 'PPp')}`)
        .addTo(group);
    });

    // One pin per viewpoint, however many stints the camera had there.
    const seen = new Set<number>();
    history.placements.forEach((p) => {
      if (p.viewpointId == null || p.latitude == null || p.longitude == null || seen.has(p.viewpointId)) return;
      seen.add(p.viewpointId);
      const at = L.latLng(p.latitude, p.longitude);
      points.push(at);
      if (p.heading != null) {
        L.polygon(conePoints(at, p.heading, fov, pixelsToMetres(map, at, CONE_PX)), {
          color: '#dc2626',
          weight: 1,
          fillOpacity: 0.2,
          interactive: false,
        }).addTo(group);
      }
      const label = [p.siteName, p.viewpointName !== 'Main' ? p.viewpointName : null].filter(Boolean).join(' · ');
      L.marker(at, { icon: numberIcon(viewpointNumbers.get(p.viewpointId) ?? 0), zIndexOffset: 1000 })
        .bindTooltip(label)
        .addTo(group);
    });

    group.addTo(map);
    layerRef.current = group;

    if (!framedRef.current && points.length > 0) {
      framedRef.current = true;
      if (points.length === 1) map.setView(points[0], 17);
      else map.fitBounds(L.latLngBounds(points), { maxZoom: 17, padding: [30, 30] });
      setZoom(map.getZoom());
    }
  }, [history, viewpointNumbers, fov, zoom]);

  useEffect(() => {
    if (focus && mapRef.current) {
      mapRef.current.flyTo([focus.latitude, focus.longitude], Math.max(mapRef.current.getZoom(), 17));
    }
  }, [focus]);

  return <div ref={containerRef} className="h-[380px] w-full rounded-md border z-0" />;
}
