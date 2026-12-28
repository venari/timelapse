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
  // Infrared night photos - see Device.IrMode in timelapse.core. irBoardFitted/irStatus are what
  // the board reports (null = firmware from before it reported this).
  irMode?: IrMode;
  irFilterDirection?: IrFilterDirection;
  irColour?: boolean;
  irBoardFitted?: boolean | null;
  irStatus?: string | null;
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
  // Teams/sites. ownerTeam = who owns the camera. currentAssignment = where it is now (null = in
  // maintenance; then lastAssignment = where it was last). Site/viewpoint fields are null when
  // the site belongs to a team the user isn't in (e.g. a camera leased out to a customer).
  ownerTeamId?: number | null;
  ownerTeamName?: string | null;
  currentAssignment?: Placement | null;
  lastAssignment?: Placement | null;
  // Whether the user can change this camera (owner-team Admin or Venari staff).
  canManage?: boolean;
  // Set when this "camera" is an external imagery feed (photos fetched by the server, not
  // uploaded by a board) - see ExternalFeed. Board-only settings don't apply to it.
  externalFeedId?: number | null;
}

export interface Placement {
  id: number;
  viewpointId: number | null;
  viewpointName: string | null;
  siteId: number | null;
  siteName: string | null;
  startTime: string;
  endTime: string | null;
  endReason: string;
}

// GET /api/Auth/Me
export type TeamRole = 'Viewer' | 'Member' | 'Admin' | 'Owner';

export interface CurrentUser {
  email: string;
  // Venari staff (Identity "Admin" role) - sees and can do everything.
  isStaff: boolean;
  teams: { id: number; name: string; role: TeamRole }[];
}

export interface Team {
  id: number;
  name: string;
  archived: boolean;
  createdAt: string;
  memberCount: number;
  siteCount: number;
  deviceCount: number;
  myRole: TeamRole | null;
}

export interface TeamMemberRow {
  userId: string;
  email: string;
  role: TeamRole;
  createdAt: string;
  isMe: boolean;
  canManage: boolean;
}

export interface TeamInviteRow {
  id: number;
  email: string;
  role: TeamRole;
  createdAt: string;
  expiresAt: string;
  expired: boolean;
  canManage: boolean;
}

// GET /api/Teams/{id} - the team page.
export interface TeamDetail {
  id: number;
  name: string;
  archived: boolean;
  createdAt: string;
  myRole: TeamRole | null;
  canRename: boolean;
  canManageMembers: boolean;
  canAddCameras: boolean;
  canManageStorage: boolean;
  assignableRoles: TeamRole[];
  members: TeamMemberRow[];
  invites: TeamInviteRow[];
  siteCount: number;
  deviceCount: number;
}

// GET /api/Invites/Token/{token} - what the invite link's page shows.
export interface InviteInfo {
  email: string;
  teamName: string;
  role: TeamRole;
  expiresAt: string;
  hasAccount: boolean;
}

export interface Project {
  id: number;
  teamId: number;
  teamName: string;
  name: string;
  description: string;
  archived: boolean;
  siteCount: number;
  canManage: boolean;
}

// The camera on a viewpoint right now, with the status a site team sees (not its config).
export interface CurrentCamera {
  assignmentId: number;
  deviceId: number;
  name: string;
  since: string;
  lastSeenAt: string | null;
  batteryPercent: number | null;
  telemetryAt: string | null;
  wideAngle: boolean;
  // "Request photo now" from the site page: allowed for the site's team (Member up) or whoever
  // manages the camera. The request fields mirror Device.adhocCaptureRequestedAt/DeliveredAt.
  canRequestPhoto: boolean;
  adhocCaptureRequestedAt: string | null;
  adhocCaptureDeliveredAt: string | null;
}

export interface Viewpoint {
  id: number;
  siteId: number;
  name: string;
  description: string;
  sortOrder: number;
  latitude: number | null;
  longitude: number | null;
  heading: number | null;
  pitch: number | null;
  heightMM: number | null;
  archived: boolean;
  currentCamera: CurrentCamera | null;
  latestImage: { id: number; timestamp: string; deviceId: number } | null;
  // GET /api/Sites/{id} only: every camera that has been here, oldest first.
  assignments?: Assignment[];
}

export interface Site {
  id: number;
  name: string;
  description: string;
  latitude: number | null;
  longitude: number | null;
  archived: boolean;
  createdAt?: string;
  teamId: number;
  teamName: string;
  projectId: number | null;
  projectName: string | null;
  canManage: boolean;
  viewpoints: Viewpoint[];
}

export interface Assignment {
  id: number;
  deviceId: number;
  deviceName: string;
  viewpointId: number | null;
  viewpointName?: string | null;
  siteId?: number | null;
  siteName?: string | null;
  startTime: string;
  endTime: string | null;
  endReason: string;
  createdAt?: string;
}

export interface SiteRequest {
  teamId: number;
  projectId: number | null;
  name: string;
  description: string;
  latitude: number | null;
  longitude: number | null;
  archived: boolean;
}

export interface ViewpointRequest {
  name: string;
  description: string;
  sortOrder: number;
  latitude: number | null;
  longitude: number | null;
  heading: number | null;
  pitch: number | null;
  heightMM: number | null;
  archived: boolean;
}

// Where a set of images comes from: a camera's own feed, or a viewpoint's (across swaps).
export type ImageSource = { kind: 'device'; id: number } | { kind: 'viewpoint'; id: number };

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
  blobUri: string | null;
  deviceId: number;
}

// GET /api/Devices/{id}/LocationHistory - everywhere a camera has been.
export interface LocationHistory {
  // Site stints, oldest first. Site/viewpoint fields are null for a site the user can't see.
  placements: {
    assignmentId: number;
    startTime: string;
    endTime: string | null;
    endReason: string;
    siteId: number | null;
    siteName: string | null;
    viewpointId: number | null;
    viewpointName: string | null;
    latitude: number | null;
    longitude: number | null;
    heading: number | null;
  }[];
  gpsFixes: { latitude: number; longitude: number; timestamp: string }[];
  // Hand-entered positions from before sites existed (device_location).
  manualPositions: {
    latitude: number;
    longitude: number;
    heading: number | null;
    pitch: number | null;
    heightMM: number | null;
    description: string | null;
    timestamp: string;
  }[];
}

// A raw GPS fix reported by the device (see timelapse.core's RecordedLocation). A camera's
// confirmed position and direction live on the site Viewpoint it's assigned to.
export interface RecordedLocation {
  id: number;
  deviceId: number;
  latitude: number;
  longitude: number;
  timestamp: string;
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
  irMode?: IrMode;
  irFilterDirection?: IrFilterDirection;
  irColour?: boolean;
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
}

export type IrMode = 'auto' | 'off' | 'night';
export type IrFilterDirection = 'auto' | 'normal' | 'reversed';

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
  // Where it happened; null for an event on a camera that was in maintenance.
  site: { id: number; name: string } | null;
  viewpoint: { id: number; name: string } | null;
  eventTypes: EventType[];
  startImage: Image | null;
  endImage: Image | null;
  createdBy: string;
}

export interface EventDetail extends EventSummary {
  lastEditedDate: string;
  lastEditedBy: string;
  canEdit: boolean;
  eventImages: { id: number; timestamp: string; blobUri: string | null; deviceId: number }[];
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

// Event email notifications for one of the user's teams (see EventSubscription in timelapse.core).
// None: off. All: every event in the team. Sites: only events at siteIds.
export type EventSubscriptionMode = 'None' | 'All' | 'Sites';

export interface TeamEventSubscription {
  teamId: number;
  teamName: string;
  mode: EventSubscriptionMode;
  siteIds: number[];
  sites: { id: number; name: string; archived: boolean }[];
}

// A camera claim code (GET/POST /api/DeviceClaims) - typed into a camera's setup page to add it to
// a team, and optionally straight onto a viewpoint.
export type DeviceClaimStatus = 'Waiting' | 'Used' | 'Expired' | 'Cancelled';

export interface DeviceClaim {
  id: number;
  code: string; // XXXX-XXXX
  status: DeviceClaimStatus;
  teamId: number;
  teamName: string;
  viewpointId: number | null;
  viewpointName: string | null;
  siteId: number | null;
  siteName: string | null;
  createdAt: string;
  expiresAt: string;
  cancelledAt: string | null;
  usedAt: string | null;
  deviceId: number | null;
  deviceName: string | null;
  lastError: string | null;
  lastErrorAt: string | null;
  lastErrorSerialNumber: string | null;
}

// A privacy mask: areas blacked out of a camera's photos as they're uploaded (burnt in on the
// server - see Helpers/PrivacyMask in timelapse.api). Each polygon is a list of [x, y] points as
// fractions (0-1) of the photo's width and height.
export type MaskPolygon = [number, number][];

// How masked areas are hidden: painted black, or pixelated into coarse blocks (1/40 of the
// photo's width) - which keeps a sense of the scene, e.g. that a car is parked there.
export type MaskStyle = 'black' | 'pixelate';

export interface PrivacyMask {
  polygons: MaskPolygon[];
  style: MaskStyle;
  // Viewpoint masks only: the current camera's own mask, shown read-only (it may belong to
  // another team).
  cameraPolygons?: MaskPolygon[];
  cameraStyle?: MaskStyle;
  canEdit: boolean;
  // The most recent photo, to draw on. May already have the old mask burnt in.
  latestImageId: number | null;
}

// GET api/Trends - the camera trends page. All times UTC ISO strings; buckets start at the
// viewer's local hour/midnight (the tz sent).
export interface TrendsDevice {
  id: number;
  name: string;
  shortDescription: string | null;
  retired: boolean;
  supportMode: boolean;
  monitoringMode: boolean;
  hibernateMode: boolean;
  powerOff: boolean;
  service: boolean;
  cameraIntervalS: number;
  autoSyncPeriodS: number;
  sleepDuringNight: boolean;
  daytimeStartsAtH: number;
  daytimeEndsAtH: number;
  utcOffsetMinutes: number;
  lastSeenAt: string | null;
  firmwareVersion: string | null;
  ownerTeamId: number | null;
  ownerTeamName: string | null;
}

export interface TrendsImageBucket {
  deviceId: number;
  start: string;
  count: number;
  // How many of them have an arrival time (rows from before 2026-12 don't).
  receivedCount: number;
  medianDelayS: number | null;
  maxDelayS: number | null;
}

export interface TrendsTelemetryBucket {
  deviceId: number;
  start: string;
  count: number;
  batteryPercentMin: number | null;
  batteryPercentAvg: number | null;
  batteryPercentMax: number | null;
  // ESP32s report voltage only; the percentage is worked out from it.
  batteryPercentFromVoltage: boolean;
  voltageMinMv: number | null;
  voltageAvgMv: number | null;
  voltageMaxMv: number | null;
  maxPendingImages: number | null;
  maxPendingTelemetry: number | null;
  receivedCount: number;
  medianDelayS: number | null;
  maxDelayS: number | null;
  temperatureMinC: number | null;
  temperatureMaxC: number | null;
}

export interface TrendsDelaySummary {
  kind: 'image' | 'telemetry';
  deviceId: number;
  count: number;
  medianS: number | null;
  p95S: number | null;
  maxS: number | null;
}

// end null: nothing since start, up to the end of the range.
export interface TrendsGap {
  deviceId: number;
  start: string;
  end: string | null;
}

export interface Trends {
  from: string;
  to: string;
  bucket: 'hour' | 'day';
  timeZone: string;
  minGapMinutes: number;
  devices: TrendsDevice[];
  imageBuckets: TrendsImageBucket[];
  telemetryBuckets: TrendsTelemetryBucket[];
  delays: TrendsDelaySummary[];
  // No image or telemetry arrived (by arrival time).
  uploadGaps: TrendsGap[];
  // No telemetry recorded (by the camera's own timestamps).
  recordingGaps: TrendsGap[];
}

// External imagery feeds - see ExternalFeedsController and ExternalImagery/ImagerySource.cs. Each
// kind of source describes its own form fields, so the feed form is built from these.
// Region: an area of the photo, "x,y,w,h" as fractions - drawn on a sample photo.
// ImageSelector: a CSS selector picking an image out of a web page, with a Find images picker.
export type SourceFieldType = 'Text' | 'Url' | 'Password' | 'Number' | 'Select' | 'TextArea' | 'Region' | 'ImageSelector';

export interface SourceField {
  key: string;
  label: string;
  type: SourceFieldType;
  required: boolean;
  // Stored encrypted and never sent back: the form only learns whether one is set.
  secret: boolean;
  help?: string | null;
  default?: string | null;
  placeholder?: string | null;
  options?: { value: string; label: string }[] | null;
  // Only shown (and only required) while another field has one of these values.
  showWhen?: { field: string; values: string[] } | null;
  // Which part of the form it's in; null = the source's connection settings.
  section?: string | null;
}

export interface SourceDescriptor {
  type: string;
  name: string;
  description: string;
  fields: SourceField[];
  minPollIntervalS: number;
}

export interface ExternalFeed {
  id: number;
  deviceId: number;
  name: string;
  teamId: number | null;
  teamName: string | null;
  sourceType: string;
  sourceName: string;
  // Non-secret fields (only for those who can manage the feed).
  settings: Record<string, string>;
  // Which secret fields have a value stored.
  secretsSet: string[];
  pollIntervalS: number;
  enabled: boolean;
  retired: boolean;
  nextPollAt: string;
  lastPollAt: string | null;
  lastSuccessAt: string | null;
  lastImageAt: string | null;
  lastError: string | null;
  // How the last photo's time was decided, for feeds reading it from the photo.
  lastImageTimeNote: string | null;
  // A suggested clock correction, when recent photos' times look an hour out.
  clockSuggestion: string | null;
  consecutiveFailures: number;
  // The latest photo - a sample for drawing areas on.
  latestImageId: number | null;
  createdAt: string;
  canManage: boolean;
}

export interface ExternalFeedRequest {
  teamId?: number;
  name: string;
  sourceType: string;
  settings: Record<string, string>;
  // Blank or missing = keep the stored value.
  secrets: Record<string, string>;
  clearSecrets?: string[];
  pollIntervalS: number;
  enabled: boolean;
}

// A web page feed's picker: the images found on the page.
export interface PageImage {
  url: string;
  // Picks out this image - what the feed's "Which image" field is set to.
  selector: string;
  kind: string;
  alt: string | null;
  width: number | null;
  height: number | null;
}

export interface FindImagesResult {
  ok: boolean;
  error?: string;
  pageUrl?: string;
  images?: PageImage[];
  note?: string | null;
}

export interface ExternalFeedTestResult {
  ok: boolean;
  error?: string;
  imageCount?: number;
  bytes?: number;
  width?: number;
  height?: number;
  capturedAt?: string | null;
  note?: string | null;
  elapsedMs?: number;
  // A small JPEG data: URL of what came back.
  preview?: string | null;
  // The time the photo would be stored with. source: overlay (read from the photo), source (the
  // source said, e.g. Last-Modified) or fetched.
  time?: {
    source: 'overlay' | 'source' | 'fetched';
    utc: string;
    fromImage: boolean;
    textRead: string | null;
    localTime: string | null;
    note: string | null;
    clockSuggestion: string | null;
  };
}

// A team's own photo storage (see StorageLocation in the API).
export interface StorageLocation {
  id: number;
  teamId: number;
  name: string;
  provider: string;
  providerName: string;
  settings: Record<string, string>;
  secretsSet: string[];
  verifiedAt: string | null;
  lastError: string | null;
  lastErrorAt: string | null;
  imageCount: number;
}

export interface TeamStorage {
  teamStorageLocationId: number | null;
  locations: StorageLocation[];
  projects: { id: number; name: string; storageLocationId: number | null }[];
  sites: { id: number; name: string; projectId: number | null; storageLocationId: number | null }[];
}

export interface StorageLocationRequest {
  teamId?: number;
  name?: string;
  provider?: string;
  settings?: Record<string, string>;
  secrets?: Record<string, string>;
}

export interface StorageVerifyResult {
  ok: boolean;
  message: string;
  warning: string | null;
}
