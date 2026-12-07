import L from 'leaflet';

// Map geometry shared by the viewpoint editor and the camera location history map.

export const NZ_CENTER: [number, number] = [-41.288889, 174.777222];
const EARTH_RADIUS_M = 6371000;
const toRad = (d: number) => (d * Math.PI) / 180;
const toDeg = (r: number) => (r * 180) / Math.PI;

// Compass bearing (0 = north, clockwise) from one point to another.
export function bearing(from: L.LatLng, to: L.LatLng): number {
  const φ1 = toRad(from.lat);
  const φ2 = toRad(to.lat);
  const Δλ = toRad(to.lng - from.lng);
  const y = Math.sin(Δλ) * Math.cos(φ2);
  const x = Math.cos(φ1) * Math.sin(φ2) - Math.sin(φ1) * Math.cos(φ2) * Math.cos(Δλ);
  return (toDeg(Math.atan2(y, x)) + 360) % 360;
}

// The point `distance` metres from `from` along a compass bearing.
export function destination(from: L.LatLng, bearingDeg: number, distance: number): L.LatLng {
  const δ = distance / EARTH_RADIUS_M;
  const θ = toRad(bearingDeg);
  const φ1 = toRad(from.lat);
  const λ1 = toRad(from.lng);
  const φ2 = Math.asin(Math.sin(φ1) * Math.cos(δ) + Math.cos(φ1) * Math.sin(δ) * Math.cos(θ));
  const λ2 = λ1 + Math.atan2(Math.sin(θ) * Math.sin(δ) * Math.cos(φ1), Math.cos(δ) - Math.sin(φ1) * Math.sin(φ2));
  return L.latLng(toDeg(φ2), toDeg(λ2));
}

export function conePoints(at: L.LatLng, heading: number, fov: number, distance: number): L.LatLng[] {
  const points = [at];
  for (let a = heading - fov / 2; a <= heading + fov / 2 + 0.001; a += fov / 12) {
    points.push(destination(at, a, distance));
  }
  return points;
}

// Metres covered by `px` screen pixels at the map's current zoom, around a point.
export function pixelsToMetres(map: L.Map, at: L.LatLng, px: number): number {
  const p = map.latLngToContainerPoint(at);
  return map.distance(at, map.containerPointToLatLng(L.point(p.x + px, p.y)));
}
