import { useEffect, useRef, useState } from 'react';
import L from 'leaflet';
import 'leaflet/dist/leaflet.css';
import { LocateControl } from 'leaflet.locatecontrol';
import 'leaflet.locatecontrol/dist/L.Control.Locate.min.css';

const NZ_CENTER: [number, number] = [-41.288889, 174.777222];
const EARTH_RADIUS_M = 6371000;
// The view cone is drawn this many screen pixels long whatever the zoom, so the aim handle at
// its tip is always within reach.
const CONE_PX = 110;

const toRad = (d: number) => (d * Math.PI) / 180;
const toDeg = (r: number) => (r * 180) / Math.PI;

// Compass bearing (0 = north, clockwise) from one point to another.
function bearing(from: L.LatLng, to: L.LatLng): number {
  const φ1 = toRad(from.lat);
  const φ2 = toRad(to.lat);
  const Δλ = toRad(to.lng - from.lng);
  const y = Math.sin(Δλ) * Math.cos(φ2);
  const x = Math.cos(φ1) * Math.sin(φ2) - Math.sin(φ1) * Math.cos(φ2) * Math.cos(Δλ);
  return (toDeg(Math.atan2(y, x)) + 360) % 360;
}

// The point `distance` metres from `from` along a compass bearing.
function destination(from: L.LatLng, bearingDeg: number, distance: number): L.LatLng {
  const δ = distance / EARTH_RADIUS_M;
  const θ = toRad(bearingDeg);
  const φ1 = toRad(from.lat);
  const λ1 = toRad(from.lng);
  const φ2 = Math.asin(Math.sin(φ1) * Math.cos(δ) + Math.cos(φ1) * Math.sin(δ) * Math.cos(θ));
  const λ2 = λ1 + Math.atan2(Math.sin(θ) * Math.sin(δ) * Math.cos(φ1), Math.cos(δ) - Math.sin(φ1) * Math.sin(φ2));
  return L.latLng(toDeg(φ2), toDeg(λ2));
}

function conePoints(at: L.LatLng, heading: number, fov: number, distance: number): L.LatLng[] {
  const points = [at];
  for (let a = heading - fov / 2; a <= heading + fov / 2 + 0.001; a += fov / 12) {
    points.push(destination(at, a, distance));
  }
  return points;
}

// Metres covered by CONE_PX screen pixels at the map's current zoom, around a point.
function pixelsToMetres(map: L.Map, at: L.LatLng, px: number): number {
  const p = map.latLngToContainerPoint(at);
  return map.distance(at, map.containerPointToLatLng(L.point(p.x + px, p.y)));
}

const cameraIcon = L.divIcon({
  className: '',
  html: '<div style="width:18px;height:18px;border-radius:50%;background:#dc2626;border:3px solid white;box-shadow:0 0 4px rgba(0,0,0,.6);cursor:move"></div>',
  iconSize: [18, 18],
  iconAnchor: [9, 9],
});
const aimIcon = L.divIcon({
  className: '',
  html: '<div title="Drag to point the camera" style="width:16px;height:16px;border-radius:50%;background:white;border:3px solid #dc2626;box-shadow:0 0 4px rgba(0,0,0,.6);cursor:grab"></div>',
  iconSize: [16, 16],
  iconAnchor: [8, 8],
});

export interface MapViewpoint {
  name: string;
  latitude: number;
  longitude: number;
  heading: number | null;
}

export interface MapPoint {
  latitude: number;
  longitude: number;
  label: string;
}

interface ViewpointMapProps {
  latitude: number | null;
  longitude: number | null;
  heading: number | null;
  /** Horizontal field of view of the camera, for the cone. */
  fov: number;
  basemapUrl: string | null;
  /** The site's own pin, if it has one. */
  site?: MapPoint | null;
  /** The site's other viewpoints, drawn faintly for reference. */
  others?: MapViewpoint[];
  /** Recent GPS fixes from the camera on this viewpoint - click one to put the camera there. */
  fixes?: MapPoint[];
  onPlace: (lat: number, lon: number) => void;
  onAim: (heading: number) => void;
}

// Place a viewpoint and point it: click to drop the camera, then click (or drag the white
// handle to) whatever it's looking at. The camera pin can be dragged to move it.
export function ViewpointMap({ latitude, longitude, heading, fov, basemapUrl, site, others, fixes, onPlace, onAim }: ViewpointMapProps) {
  const containerRef = useRef<HTMLDivElement>(null);
  const mapRef = useRef<L.Map | null>(null);
  const osmRef = useRef<L.TileLayer | null>(null);
  const aerialRef = useRef<L.TileLayer | null>(null);
  const cameraRef = useRef<L.Marker | null>(null);
  const aimRef = useRef<L.Marker | null>(null);
  const coneRef = useRef<L.Polygon | null>(null);
  const draggingRef = useRef<'camera' | 'aim' | null>(null);
  const contextRef = useRef<L.LayerGroup | null>(null);
  const [zoom, setZoom] = useState(0);
  // Whether the initial view has been chosen (see the framing effect below).
  const framedRef = useRef(false);

  // Latest values for the Leaflet event handlers, which are bound once.
  const live = useRef({ latitude, longitude, onPlace, onAim });
  live.current = { latitude, longitude, onPlace, onAim };

  useEffect(() => {
    if (!containerRef.current || mapRef.current) return;
    const map = L.map(containerRef.current);
    mapRef.current = map;
    // A view straight away: Leaflet can't convert between pixels and coordinates until it has
    // one, and the layers below do that. The framing effect replaces it with the real one.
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
    new LocateControl().addTo(map);

    map.on('zoomend', () => setZoom(map.getZoom()));
    map.on('click', (e: L.LeafletMouseEvent) => {
      const { latitude: lat, longitude: lon } = live.current;
      if (lat == null || lon == null) {
        live.current.onPlace(round6(e.latlng.lat), round6(e.latlng.lng));
      } else {
        live.current.onAim(Math.round(bearing(L.latLng(lat, lon), e.latlng)));
      }
    });

    return () => {
      map.remove();
      mapRef.current = null;
      // A fresh map (React StrictMode mounts twice in development) needs framing again.
      framedRef.current = false;
      cameraRef.current = aimRef.current = coneRef.current = contextRef.current = null;
    };
  }, []);

  // Aerial imagery is the useful view for placing a camera - switch to it once its URL (which
  // carries the API key, so comes from the server) arrives.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !basemapUrl || !aerialRef.current) return;
    aerialRef.current.setUrl(basemapUrl);
    if (osmRef.current && map.hasLayer(osmRef.current)) {
      map.removeLayer(osmRef.current);
      aerialRef.current.addTo(map);
    }
  }, [basemapUrl]);

  // Initial view: the viewpoint, else the site and its other viewpoints, else the camera's GPS
  // fixes, else New Zealand. Only once - after that the user is in charge of the view.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || framedRef.current) return;
    const points: L.LatLng[] = [];
    if (latitude != null && longitude != null) {
      map.setView([latitude, longitude], 18);
    } else {
      if (site) points.push(L.latLng(site.latitude, site.longitude));
      others?.forEach((o) => points.push(L.latLng(o.latitude, o.longitude)));
      if (points.length === 0) fixes?.forEach((f) => points.push(L.latLng(f.latitude, f.longitude)));
      if (points.length === 1) map.setView(points[0], 18);
      else if (points.length > 1) map.fitBounds(L.latLngBounds(points), { maxZoom: 18, padding: [40, 40] });
      else map.setView(NZ_CENTER, 5);
      // Fixes arrive after the first render - give them a chance before settling on NZ.
      if (points.length === 0 && fixes === undefined) return;
    }
    framedRef.current = true;
    setZoom(map.getZoom());
  }, [latitude, longitude, site, others, fixes]);

  // The camera, its cone and the aim handle - created once and moved, never recreated, so a
  // drag in progress isn't interrupted by the re-render it causes.
  useEffect(() => {
    const map = mapRef.current;
    if (!map) return;

    if (latitude == null || longitude == null) {
      cameraRef.current?.remove();
      aimRef.current?.remove();
      coneRef.current?.remove();
      cameraRef.current = aimRef.current = coneRef.current = null;
      return;
    }
    const at = L.latLng(latitude, longitude);

    if (!cameraRef.current) {
      cameraRef.current = L.marker(at, { icon: cameraIcon, draggable: true, zIndexOffset: 1000 })
        .bindTooltip('Camera - drag to move')
        .on('dragstart', () => (draggingRef.current = 'camera'))
        .on('drag', (e) => {
          const p = (e.target as L.Marker).getLatLng();
          live.current.onPlace(round6(p.lat), round6(p.lng));
        })
        .on('dragend', () => (draggingRef.current = null))
        .addTo(map);
    } else if (draggingRef.current !== 'camera') {
      cameraRef.current.setLatLng(at);
    }

    if (heading == null) {
      aimRef.current?.remove();
      coneRef.current?.remove();
      aimRef.current = coneRef.current = null;
      return;
    }

    const distance = pixelsToMetres(map, at, CONE_PX);
    const cone = conePoints(at, heading, fov, distance);
    if (!coneRef.current) {
      coneRef.current = L.polygon(cone, { color: '#dc2626', weight: 2, fillOpacity: 0.25, interactive: false }).addTo(map);
    } else {
      coneRef.current.setLatLngs(cone);
    }

    const tip = destination(at, heading, distance);
    if (!aimRef.current) {
      aimRef.current = L.marker(tip, { icon: aimIcon, draggable: true, zIndexOffset: 1001 })
        .on('dragstart', () => (draggingRef.current = 'aim'))
        .on('drag', (e) => {
          const { latitude: lat, longitude: lon } = live.current;
          if (lat == null || lon == null) return;
          live.current.onAim(Math.round(bearing(L.latLng(lat, lon), (e.target as L.Marker).getLatLng())));
        })
        .on('dragend', () => {
          draggingRef.current = null;
          // Snap back onto the end of the cone.
          const { latitude: lat, longitude: lon } = live.current;
          if (lat != null && lon != null && aimRef.current && coneRef.current) {
            const ring = coneRef.current.getLatLngs()[0] as L.LatLng[];
            aimRef.current.setLatLng(ring[Math.floor(ring.length / 2)]);
          }
        })
        .addTo(map);
    } else if (draggingRef.current !== 'aim') {
      aimRef.current.setLatLng(tip);
    }
  }, [latitude, longitude, heading, fov, zoom]);

  // Reference layers: the site pin, the site's other viewpoints, the camera's GPS fixes.
  useEffect(() => {
    const map = mapRef.current;
    if (!map) return;
    contextRef.current?.remove();
    const group = L.layerGroup();
    if (site) {
      L.circleMarker([site.latitude, site.longitude], { radius: 5, color: '#111827', fillColor: '#111827', fillOpacity: 0.8, weight: 1 })
        .bindTooltip(site.label)
        .addTo(group);
    }
    others?.forEach((o) => {
      const at = L.latLng(o.latitude, o.longitude);
      if (o.heading != null) {
        L.polygon(conePoints(at, o.heading, 75, pixelsToMetres(map, at, CONE_PX * 0.7)), {
          color: '#6b7280',
          weight: 1,
          fillOpacity: 0.15,
          interactive: false,
        }).addTo(group);
      }
      L.circleMarker(at, { radius: 6, color: '#6b7280', fillColor: '#6b7280', fillOpacity: 0.8, weight: 2 })
        .bindTooltip(o.name, { permanent: true, direction: 'right', className: 'text-xs' })
        .addTo(group);
    });
    fixes?.forEach((f) => {
      L.circleMarker([f.latitude, f.longitude], { radius: 6, color: '#2563eb', fillColor: '#2563eb', fillOpacity: 0.7, weight: 2 })
        .bindTooltip(f.label)
        .on('click', (e) => {
          L.DomEvent.stopPropagation(e);
          live.current.onPlace(f.latitude, f.longitude);
        })
        .addTo(group);
    });
    group.addTo(map);
    contextRef.current = group;
  }, [site, others, fixes, zoom]);

  return <div ref={containerRef} className="h-[420px] w-full rounded-md border z-0" />;
}

const round6 = (n: number) => Number(n.toFixed(6));
