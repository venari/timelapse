export interface Device {
  id: number;
  serialNumber: string;
  name: string;
  shortDescription?: string;
  description?: string;
  supportMode: boolean;
  monitoringMode: boolean;
  retired: boolean;
  hibernateMode: boolean;
  powerOff: boolean;
  service: boolean;
  wideAngle: boolean;
  // Heartbeat: when the board last reached the API (config check, telemetry or image upload),
  // UTC - see Device.LastSeenAt in timelapse.core. Null until it next checks in.
  lastSeenAt?: string | null;
  // Ad-hoc capture (one photo + telemetry upload at the board's next config check) - see
  // Device.AdhocCaptureRequestId in timelapse.core. requestedAt is non-null while outstanding.
  adhocCaptureRequestId?: number;
  adhocCaptureRequestedAt?: string | null;
  // When the outstanding request first went out to the board in a config response.
  adhocCaptureDeliveredAt?: string | null;
  // Remote setup-AP window (the board's setup hotspot, opened on its next wake) - see
  // Device.SetupApRequestId in timelapse.core. requestedAt is non-null while outstanding;
  // lastResult/lastResultAt are what the board reported once the last window closed.
  setupApRequestId?: number;
  setupApRequestedAt?: string | null;
  setupApDeliveredAt?: string | null;
  setupApLastResult?: string | null;
  setupApLastResultAt?: string | null;
  // Only populated by GET /api/Devices/{id} (single-device), not the list endpoint.
  sleepDuringNight?: boolean;
  daytimeStartsAtH?: number;
  daytimeEndsAtH?: number;
  utcOffsetMinutes?: number;
  cameraIntervalS?: number;
  apiUrl?: string;
  hflip?: boolean;
  vflip?: boolean;
  enableLongExposureAtNight?: boolean;
  longExposureXclkHz?: number;
  geoIntervalS?: number;
  autoSyncPeriodS?: number;
  configCheckIntervalS?: number;
  resetSetupApAttempts?: boolean;
  // Network config - can also be changed on the board's setup page (see Device.WifiEnabled in
  // timelapse.core). The password is only included in GET /api/Devices/{id}, which needs a login.
  wifiEnabled?: boolean;
  cellularEnabled?: boolean;
  wifiSsid?: string;
  wifiPassword?: string;
  networkConfigRevision?: number;
  // Over-the-air firmware updates (single-device endpoint only) - see Device.TargetFirmwareId in
  // timelapse.core. firmwareVersion/firmwareBoard are what the board last said it runs.
  targetFirmwareId?: number | null;
  targetFirmwareVersion?: string;
  allowFirmwareOverCellular?: boolean;
  firmwareVersion?: string | null;
  firmwareBoard?: string | null;
  firmwareReportedAt?: string | null;
  firmwareUpdateStatus?: string | null;
  firmwareUpdateStatusAt?: string | null;
  latestTelemetry?: Telemetry;
  latestImage?: Image;
  deviceLocations?: DeviceLocation[];
}

export interface Telemetry {
  id: number;
  timestamp: string;
  temperatureC: number;
  batteryPercent: number;
  status?: string; // Raw JSON string from backend
  diskSpaceFree?: number | null;
  uptimeSeconds?: number;
  pendingImages?: number;
  uploadedImages?: number;
  pendingTelemetry?: number;
  uploadedTelemetry?: number;
  deviceId: number;
  // Computed properties from backend
  batteryVoltage?: number;
  batteryCurrent?: number;
  ioVoltage?: number;
  ioCurrent?: number;
  powerSwitch?: boolean;
  connectedToWirelessNetwork?: boolean;
  wirelessSSID?: string;
  connectedToInternet?: boolean;
  status_Battery?: string;
  charging?: boolean;
}

export interface Image {
  id: number;
  timestamp: string;
  blobUri: string;
  deviceId: number;
}

export interface DeviceLocation {
  id: number;
  deviceId: number;
  latitude: number;
  longitude: number;
  timestamp: string;
  heading?: number | null;
  pitch?: number | null;
  heightMM?: number | null;
  description?: string | null;
}

// A raw GPS fix reported by the device (see timelapse.core's RecordedLocation) - distinct from
// DeviceLocation, which is the curated location a technician has confirmed for the device.
export interface RecordedLocation {
  id: number;
  deviceId: number;
  latitude: number;
  longitude: number;
  timestamp: string;
}

export interface DeviceLocationUpdateRequest {
  locationMoved: boolean;
  description?: string | null;
  latitude?: number | null;
  longitude?: number | null;
  heading?: number | null;
  pitch?: number | null;
  heightMM?: number | null;
}

export interface DeviceUpdateRequest {
  name: string;
  description?: string | null;
  shortDescription?: string | null;
  supportMode: boolean;
  monitoringMode: boolean;
  hibernateMode: boolean;
  powerOff: boolean;
  service: boolean;
  wideAngle: boolean;
  retired: boolean;
  sleepDuringNight: boolean;
  daytimeStartsAtH: number;
  daytimeEndsAtH: number;
  utcOffsetMinutes: number;
  cameraIntervalS: number;
  apiUrl: string;
  hflip: boolean;
  vflip: boolean;
  enableLongExposureAtNight: boolean;
  longExposureXclkHz: number;
  geoIntervalS: number;
  autoSyncPeriodS: number;
  configCheckIntervalS: number;
  resetSetupApAttempts: boolean;
  wifiEnabled?: boolean;
  cellularEnabled?: boolean;
  wifiSsid?: string;
  wifiPassword?: string;
  networkConfigRevision?: number;
  allowFirmwareOverCellular?: boolean;
  // null/undefined = unchanged, 0 = no update, otherwise a Firmware id.
  targetFirmwareId?: number | null;
  location?: DeviceLocationUpdateRequest | null;
}

export interface DeviceRef {
  id: number;
  name: string;
}

// GET /api/Firmware - an uploaded OTA image, with the devices targeting/running it.
export interface Firmware {
  id: number;
  version: string;
  board: string;
  sizeBytes: number;
  sha256: string;
  notes: string;
  uploadedAt: string;
  uploadedBy: string;
  targetedBy: DeviceRef[];
  runningOn: DeviceRef[];
}

export interface EventType {
  id: number;
  name: string;
  description?: string | null;
}

export interface EventSummary {
  id: number;
  startTime: string;
  endTime: string;
  description?: string | null;
  createdDate: string;
  device: { id: number; name: string; description?: string | null };
  eventTypes: EventType[];
  startImage: Image | null;
  endImage: Image | null;
  createdBy: string;
}

export interface EventDetail extends EventSummary {
  lastEditedDate: string;
  lastEditedBy: string;
  eventImages: { id: number; timestamp: string; blobUri: string }[];
}

export interface CreateEventRequest {
  imageId: number;
  startTime: string;
  endTime: string;
  description: string;
  eventTypeIds: number[];
}

export interface UpdateEventRequest {
  startTime: string;
  endTime: string;
  description: string;
  eventTypeIds: number[];
}
