import axios from 'axios';
import type {
  EventSubscriptionMode,
  TeamEventSubscription,
  Device,
  Telemetry,
  Image,
  DeviceUpdateRequest,
  RecordedLocation,
  EventSummary,
  EventDetail,
  EventType,
  CreateEventRequest,
  UpdateEventRequest,
  Firmware,
  CurrentUser,
  Team,
  TeamDetail,
  TeamRole,
  InviteInfo,
  LocationHistory,
  Project,
  Site,
  SiteRequest,
  Viewpoint,
  ViewpointRequest,
  Assignment,
  ImageSource,
  DeviceClaim,
  MaskPolygon,
  MaskStyle,
  PrivacyMask,
  Trends,
  SourceDescriptor,
  ExternalFeed,
  ExternalFeedRequest,
  ExternalFeedTestResult,
  FindImagesResult,
  StorageLocation,
  StorageLocationRequest,
  StorageVerifyResult,
  TeamStorage,
} from '@/types';
import { noteApiVersion } from '@/lib/version';

// Server error message from a failed call ({ error: "..." } bodies), else the axios message.
export function errorMessage(error: unknown, fallback = 'Something went wrong'): string {
  if (axios.isAxiosError(error)) {
    const data = error.response?.data as { error?: string; errors?: Record<string, string[]> } | undefined;
    if (data?.error) return data.error;
    // ASP.NET model validation (e.g. a malformed email address): { errors: { Field: [messages] } }.
    const firstValidation = data?.errors && Object.values(data.errors).flat()[0];
    if (firstValidation) return firstValidation;
    if (error.response?.status === 403) return "You don't have permission to do that.";
    if (error.response?.status === 404) return 'Not found.';
  }
  return error instanceof Error ? error.message : fallback;
}

// In production the app is served from the same ASP.NET host as the API (see
// vite.config.ts's build.outDir + Program.cs's fallback routes), so the correct
// default there is a same-origin relative URL - never localhost. VITE_API_BASE_URL
// still overrides this for a split-origin deployment if one is ever needed.
// The localhost fallback only applies to `npm run dev`, where the API runs on a
// separate port (see .env.development / .env.example).
export const API_BASE_URL = import.meta.env.VITE_API_BASE_URL || (import.meta.env.PROD ? '' : 'http://localhost:5000');

const apiClient = axios.create({
  baseURL: API_BASE_URL,
  withCredentials: true,
  headers: {
    'Content-Type': 'application/json',
  },
});

// Every data endpoint requires an ASP.NET Identity session cookie now. Bounce
// unauthenticated requests to the React login screen rather than failing silently -
// except calls to Auth itself, where a 401 is an expected "not logged in" result
// (e.g. the Me check on load), not something that should force a navigation.
apiClient.interceptors.response.use(
  (response) => {
    noteApiVersion(response.headers['x-app-version']);
    return response;
  },
  (error) => {
    noteApiVersion(error.response?.headers?.['x-app-version']);
    const isAuthCall = error.config?.url?.startsWith('/api/Auth/');
    if (error.response?.status === 401 && !isAuthCall) {
      const returnUrl = encodeURIComponent(window.location.pathname + window.location.search);
      window.location.href = `/login?returnUrl=${returnUrl}`;
    }
    return Promise.reject(error);
  }
);

export const api = {
  // Auth
  async login(email: string, password: string, rememberMe: boolean): Promise<{ email: string }> {
    const response = await apiClient.post<{ email: string }>('/api/Auth/Login', {
      email,
      password,
      rememberMe,
    });
    return response.data;
  },

  async logout(): Promise<void> {
    await apiClient.post('/api/Auth/Logout');
  },

  async getCurrentUser(): Promise<CurrentUser | null> {
    try {
      const response = await apiClient.get<CurrentUser>('/api/Auth/Me');
      return response.data;
    } catch (error) {
      if (axios.isAxiosError(error) && error.response?.status === 401) {
        return null;
      }
      throw error;
    }
  },

  // Account: password reset, email confirmation and settings. The anonymous calls answer the
  // same whether or not the account exists.
  async forgotPassword(email: string): Promise<void> {
    await apiClient.post('/api/Account/ForgotPassword', { email });
  },

  async resetPassword(email: string, code: string, password: string): Promise<void> {
    await apiClient.post('/api/Account/ResetPassword', { email, code, password });
  },

  async confirmEmail(userId: string, code: string): Promise<{ email: string }> {
    const response = await apiClient.post<{ email: string }>('/api/Account/ConfirmEmail', { userId, code });
    return response.data;
  },

  async resendConfirmation(email: string): Promise<void> {
    await apiClient.post('/api/Account/ResendConfirmation', { email });
  },

  async confirmEmailChange(userId: string, email: string, code: string): Promise<{ email: string }> {
    const response = await apiClient.post<{ email: string }>('/api/Account/ConfirmEmailChange', { userId, email, code });
    return response.data;
  },

  async changePassword(currentPassword: string, newPassword: string): Promise<void> {
    await apiClient.post('/api/Account/ChangePassword', { currentPassword, newPassword });
  },

  async changeEmail(email: string): Promise<void> {
    await apiClient.post('/api/Account/ChangeEmail', { email });
  },

  // Event email notifications - the signed-in user's own, one setting per team.
  async getEventSubscriptions(): Promise<TeamEventSubscription[]> {
    const response = await apiClient.get<TeamEventSubscription[]>('/api/Notifications/EventSubscriptions');
    return response.data;
  },

  async setEventSubscription(teamId: number, mode: EventSubscriptionMode, siteIds: number[]): Promise<void> {
    await apiClient.put(`/api/Notifications/EventSubscriptions/${teamId}`, { mode, siteIds });
  },

  // Devices
  // Retired cameras are left out unless includeRetired.
  async getDevices(includeRetired = false): Promise<Device[]> {
    const response = await apiClient.get<Device[]>(`/api/Devices${includeRetired ? '?includeRetired=true' : ''}`);
    return response.data;
  },

  async getDevice(deviceId: number): Promise<Device> {
    const response = await apiClient.get<Device>(`/api/Devices/${deviceId}`);
    return response.data;
  },

  async updateDevice(deviceId: number, payload: DeviceUpdateRequest): Promise<Device> {
    const response = await apiClient.put<Device>(`/api/Devices/${deviceId}`, payload);
    return response.data;
  },

  async requestAdhocCapture(deviceId: number): Promise<void> {
    await apiClient.post(`/api/Devices/${deviceId}/AdhocCapture`);
  },

  async cancelAdhocCapture(deviceId: number): Promise<void> {
    await apiClient.delete(`/api/Devices/${deviceId}/AdhocCapture`);
  },

  // The same request, made to whichever camera is at a viewpoint now (the site page).
  async requestViewpointPhoto(viewpointId: number): Promise<void> {
    await apiClient.post(`/api/Viewpoints/${viewpointId}/AdhocCapture`);
  },

  async cancelViewpointPhoto(viewpointId: number): Promise<void> {
    await apiClient.delete(`/api/Viewpoints/${viewpointId}/AdhocCapture`);
  },

  async getDevicePrivacyMask(deviceId: number): Promise<PrivacyMask> {
    const response = await apiClient.get<PrivacyMask>(`/api/Devices/${deviceId}/PrivacyMask`);
    return response.data;
  },

  async setDevicePrivacyMask(deviceId: number, polygons: MaskPolygon[], style: MaskStyle): Promise<PrivacyMask> {
    const response = await apiClient.put<PrivacyMask>(`/api/Devices/${deviceId}/PrivacyMask`, { polygons, style });
    return response.data;
  },

  async getViewpointPrivacyMask(viewpointId: number): Promise<PrivacyMask> {
    const response = await apiClient.get<PrivacyMask>(`/api/Viewpoints/${viewpointId}/PrivacyMask`);
    return response.data;
  },

  async setViewpointPrivacyMask(viewpointId: number, polygons: MaskPolygon[], style: MaskStyle): Promise<PrivacyMask> {
    const response = await apiClient.put<PrivacyMask>(`/api/Viewpoints/${viewpointId}/PrivacyMask`, { polygons, style });
    return response.data;
  },

  async requestSetupAp(deviceId: number): Promise<void> {
    await apiClient.post(`/api/Devices/${deviceId}/SetupAp`);
  },

  async cancelSetupAp(deviceId: number): Promise<void> {
    await apiClient.delete(`/api/Devices/${deviceId}/SetupAp`);
  },

  async getLocationHistory(deviceId: number): Promise<LocationHistory> {
    const response = await apiClient.get<LocationHistory>(`/api/Devices/${deviceId}/LocationHistory`);
    return response.data;
  },

  async getRecordedLocations(deviceId: number, days = 3): Promise<RecordedLocation[]> {
    const response = await apiClient.get<RecordedLocation[]>(
      `/api/Devices/${deviceId}/RecordedLocations?days=${days}`
    );
    return response.data;
  },

  async getBasemapConfig(): Promise<{ url: string }> {
    const response = await apiClient.get<{ url: string }>('/api/Config/Basemap');
    return response.data;
  },

  // Events
  async getEvents(days: number, siteId?: number): Promise<EventSummary[]> {
    const siteParam = siteId != null ? `&siteId=${siteId}` : '';
    const response = await apiClient.get<EventSummary[]>(`/api/Event?days=${days}${siteParam}`);
    return response.data;
  },

  // Events overlapping a time window, for one camera or one viewpoint (the image player).
  async getSourceEvents(source: ImageSource, from: string, to: string): Promise<EventSummary[]> {
    const filter = source.kind === 'device' ? `deviceId=${source.id}` : `viewpointId=${source.id}`;
    const response = await apiClient.get<EventSummary[]>(`/api/Event?${filter}&from=${from}&to=${to}`);
    return response.data;
  },

  async getEventTypes(): Promise<EventType[]> {
    const response = await apiClient.get<EventType[]>('/api/Event/Types');
    return response.data;
  },

  async getEvent(eventId: number): Promise<EventDetail> {
    const response = await apiClient.get<EventDetail>(`/api/Event/${eventId}`);
    return response.data;
  },

  async createEvent(payload: CreateEventRequest): Promise<EventDetail> {
    const response = await apiClient.post<EventDetail>('/api/Event', payload);
    return response.data;
  },

  async updateEvent(eventId: number, payload: UpdateEventRequest): Promise<EventDetail> {
    const response = await apiClient.put<EventDetail>(`/api/Event/${eventId}`, payload);
    return response.data;
  },

  async deleteEvent(eventId: number): Promise<void> {
    await apiClient.delete(`/api/Event?eventId=${eventId}`);
  },

  // Images
  async getImage(imageId: number): Promise<Image> {
    const response = await apiClient.get<Image>(`/api/Image/${imageId}`);
    return response.data;
  },

  async getImagesBetweenDates(
    deviceId: number,
    startDate: string,
    endDate: string
  ): Promise<Image[]> {
    // Note: This endpoint might not exist in the current backend
    // You may need to add it or use a different approach
    const response = await apiClient.get<Image[]>(
      `/api/Image/GetImagesBetweenDates?deviceId=${deviceId}&startDate=${startDate}&endDate=${endDate}`
    );
    return response.data;
  },

  // Camera trends: every camera the user's teams own, bucketed by hour (up to 31 days) or day.
  async getTrends(params: {
    from: string;
    to: string;
    bucket: 'hour' | 'day';
    tz: string;
    includeRetired: boolean;
    minGapMinutes: number;
  }): Promise<Trends> {
    const response = await apiClient.get<Trends>('/api/Trends', {
      params: { ...params, includeRetired: params.includeRetired || undefined },
    });
    return response.data;
  },

  // Telemetry
  async getLatest24HoursTelemetry(deviceId: number): Promise<Telemetry[]> {
    const response = await apiClient.get<Telemetry[]>(
      `/api/Telemetry/GetLatest24HoursTelemetry?deviceId=${deviceId}`
    );
    return response.data;
  },

  async getTelemetryBetweenDates(
    deviceId: number,
    startDate: string,
    endDate: string,
    fullDetail = false
  ): Promise<Telemetry[]> {
    try {
      const response = await apiClient.get<Telemetry[]>(
        `/api/Telemetry/GetTelemetryBetweenDates?deviceId=${deviceId}&startDate=${startDate}&endDate=${endDate}&aggregate=${!fullDetail}`
      );
      return response.data;
    } catch (error) {
      // The API returns 404 when a window contains no readings (common when
      // panning/zooming to an empty period) - treat that as "no data", not an error.
      if (axios.isAxiosError(error) && error.response?.status === 404) {
        return [];
      }
      throw error;
    }
  },

  // Logs (see LogController - the device's SD-card log pushed up via uploadPendingLogs())
  async getLogDates(deviceId: number): Promise<string[]> {
    const response = await apiClient.get<string[]>(`/api/Log/Dates?deviceId=${deviceId}`);
    return response.data;
  },

  async getLog(deviceId: number, date: string): Promise<string> {
    try {
      const response = await apiClient.get<string>(`/api/Log?deviceId=${deviceId}&date=${date}`, {
        // Log content is plain text, not JSON - without this axios's default response
        // transform tries (and, for most log content, fails) to JSON.parse() the body.
        responseType: 'text',
        transformResponse: (data) => data,
      });
      return response.data;
    } catch (error) {
      // 404 means nothing's been pushed for that date yet (e.g. today, before the
      // device's first wake) - treat as an empty log rather than an error.
      if (axios.isAxiosError(error) && error.response?.status === 404) {
        return '';
      }
      throw error;
    }
  },

  // Firmware (over-the-air updates - see FirmwareController)
  async getFirmware(): Promise<Firmware[]> {
    const response = await apiClient.get<Firmware[]>('/api/Firmware');
    return response.data;
  },

  async uploadFirmware(file: File, notes: string): Promise<Firmware> {
    const form = new FormData();
    form.append('File', file);
    form.append('Notes', notes);
    // Explicit multipart header: the client's JSON default would otherwise make axios
    // serialise the FormData as JSON. The browser fills in the boundary.
    const response = await apiClient.post<Firmware>('/api/Firmware', form, {
      headers: { 'Content-Type': 'multipart/form-data' },
    });
    return response.data;
  },

  async deleteFirmware(firmwareId: number): Promise<void> {
    await apiClient.delete(`/api/Firmware/${firmwareId}`);
  },

  async getCoreDumps(deviceId: number): Promise<string[]> {
    const response = await apiClient.get<string[]>(`/api/Log/CoreDump?deviceId=${deviceId}`);
    return response.data;
  },
  // Teams & projects
  async getTeams(includeArchived = false): Promise<Team[]> {
    const response = await apiClient.get<Team[]>(`/api/Teams${includeArchived ? '?includeArchived=true' : ''}`);
    return response.data;
  },

  async getTeam(id: number): Promise<TeamDetail> {
    const response = await apiClient.get<TeamDetail>(`/api/Teams/${id}`);
    return response.data;
  },

  async createTeam(name: string): Promise<{ id: number; name: string }> {
    const response = await apiClient.post<{ id: number; name: string }>('/api/Teams', { name, archived: false });
    return response.data;
  },

  async updateTeam(id: number, name: string, archived: boolean): Promise<void> {
    await apiClient.put(`/api/Teams/${id}`, { name, archived });
  },

  async changeMemberRole(teamId: number, userId: string, role: TeamRole): Promise<void> {
    await apiClient.put(`/api/Teams/${teamId}/Members/${encodeURIComponent(userId)}`, { role });
  },

  async removeMember(teamId: number, userId: string): Promise<void> {
    await apiClient.delete(`/api/Teams/${teamId}/Members/${encodeURIComponent(userId)}`);
  },

  async inviteToTeam(teamId: number, email: string, role: TeamRole): Promise<{ added?: boolean; invited?: boolean; emailSent: boolean }> {
    const response = await apiClient.post(`/api/Teams/${teamId}/Invites`, { email, role });
    return response.data;
  },

  async resendInvite(inviteId: number): Promise<{ emailSent: boolean }> {
    const response = await apiClient.post(`/api/Invites/${inviteId}/Resend`);
    return response.data;
  },

  async revokeInvite(inviteId: number): Promise<void> {
    await apiClient.delete(`/api/Invites/${inviteId}`);
  },

  async getInvite(token: string): Promise<InviteInfo> {
    const response = await apiClient.get<InviteInfo>(`/api/Invites/Token/${encodeURIComponent(token)}`);
    return response.data;
  },

  async acceptInvite(token: string, password: string | null): Promise<{ signedIn: boolean; teamId: number; teamName: string }> {
    const response = await apiClient.post(`/api/Invites/Token/${encodeURIComponent(token)}/Accept`, { password });
    return response.data;
  },

  async getProjects(teamId?: number): Promise<Project[]> {
    const response = await apiClient.get<Project[]>(`/api/Projects${teamId != null ? `?teamId=${teamId}` : ''}`);
    return response.data;
  },

  async createProject(payload: { teamId: number; name: string; description: string }): Promise<Project> {
    const response = await apiClient.post<Project>('/api/Projects', { ...payload, archived: false });
    return response.data;
  },

  // Sites & viewpoints
  async getSites(includeArchived = false): Promise<Site[]> {
    const response = await apiClient.get<Site[]>(`/api/Sites?includeArchived=${includeArchived}`);
    return response.data;
  },

  async getSite(siteId: number): Promise<Site> {
    const response = await apiClient.get<Site>(`/api/Sites/${siteId}`);
    return response.data;
  },

  async createSite(payload: SiteRequest): Promise<Site> {
    const response = await apiClient.post<Site>('/api/Sites', payload);
    return response.data;
  },

  async updateSite(siteId: number, payload: SiteRequest): Promise<Site> {
    const response = await apiClient.put<Site>(`/api/Sites/${siteId}`, payload);
    return response.data;
  },

  async deleteSite(siteId: number): Promise<void> {
    await apiClient.delete(`/api/Sites/${siteId}`);
  },

  async createViewpoint(siteId: number, payload: ViewpointRequest): Promise<Viewpoint> {
    const response = await apiClient.post<Viewpoint>(`/api/Sites/${siteId}/Viewpoints`, payload);
    return response.data;
  },

  async updateViewpoint(viewpointId: number, payload: ViewpointRequest): Promise<Viewpoint> {
    const response = await apiClient.put<Viewpoint>(`/api/Viewpoints/${viewpointId}`, payload);
    return response.data;
  },

  async deleteViewpoint(viewpointId: number): Promise<void> {
    await apiClient.delete(`/api/Viewpoints/${viewpointId}`);
  },

  // Images from a camera's own feed or a viewpoint's (across camera swaps).
  async getSourceImages(source: ImageSource, startDate: string, endDate: string): Promise<Image[]> {
    const url = source.kind === 'device'
      ? `/api/Image/GetImagesBetweenDates?deviceId=${source.id}&startDate=${startDate}&endDate=${endDate}`
      : `/api/Viewpoints/${source.id}/Images?startDate=${startDate}&endDate=${endDate}`;
    const response = await apiClient.get<Image[]>(url);
    return response.data;
  },

  // Camera assignments
  async getAssignments(filter: { deviceId?: number; viewpointId?: number }): Promise<Assignment[]> {
    const q = filter.deviceId != null ? `deviceId=${filter.deviceId}` : `viewpointId=${filter.viewpointId}`;
    const response = await apiClient.get<Assignment[]>(`/api/Assignments?${q}`);
    return response.data;
  },

  // Put a camera at a viewpoint from `at` (default now): ends whatever it was doing and whatever
  // camera the viewpoint had at that moment.
  async assignCamera(payload: { deviceId: number; viewpointId: number; at?: string; endReason?: string }): Promise<Assignment> {
    const response = await apiClient.post<Assignment>('/api/Assignments/Assign', payload);
    return response.data;
  },

  // Take the camera off its viewpoint (to maintenance).
  async endAssignment(assignmentId: number, payload: { at?: string; endReason?: string }): Promise<Assignment> {
    const response = await apiClient.post<Assignment>(`/api/Assignments/${assignmentId}/End`, payload);
    return response.data;
  },

  async updateAssignment(
    assignmentId: number,
    payload: { viewpointId: number; startTime: string; endTime: string | null; endReason: string }
  ): Promise<Assignment> {
    const response = await apiClient.put<Assignment>(`/api/Assignments/${assignmentId}`, payload);
    return response.data;
  },

  async deleteAssignment(assignmentId: number): Promise<void> {
    await apiClient.delete(`/api/Assignments/${assignmentId}`);
  },

  async setDeviceOwner(deviceId: number, teamId: number | null): Promise<Device> {
    const response = await apiClient.put<Device>(`/api/Devices/${deviceId}/Owner`, { teamId });
    return response.data;
  },

  // Camera claim codes - see DeviceClaimsController.
  async getDeviceClaims(teamId: number, viewpointId?: number): Promise<DeviceClaim[]> {
    const q = new URLSearchParams({ teamId: String(teamId) });
    if (viewpointId != null) q.set('viewpointId', String(viewpointId));
    const response = await apiClient.get<DeviceClaim[]>(`/api/DeviceClaims?${q}`);
    return response.data;
  },

  async createDeviceClaim(teamId: number, viewpointId?: number): Promise<DeviceClaim> {
    const response = await apiClient.post<DeviceClaim>('/api/DeviceClaims', { teamId, viewpointId: viewpointId ?? null });
    return response.data;
  },

  async cancelDeviceClaim(id: number): Promise<DeviceClaim> {
    const response = await apiClient.delete<DeviceClaim>(`/api/DeviceClaims/${id}`);
    return response.data;
  },

  // External imagery feeds - see ExternalFeedsController.
  async getFeedSources(): Promise<SourceDescriptor[]> {
    const response = await apiClient.get<SourceDescriptor[]>('/api/ExternalFeeds/Sources');
    return response.data;
  },

  async getExternalFeeds(teamId?: number): Promise<ExternalFeed[]> {
    const response = await apiClient.get<ExternalFeed[]>(`/api/ExternalFeeds${teamId != null ? `?teamId=${teamId}` : ''}`);
    return response.data;
  },

  async getExternalFeed(id: number): Promise<ExternalFeed> {
    const response = await apiClient.get<ExternalFeed>(`/api/ExternalFeeds/${id}`);
    return response.data;
  },

  async createExternalFeed(request: ExternalFeedRequest): Promise<ExternalFeed> {
    const response = await apiClient.post<ExternalFeed>('/api/ExternalFeeds', request);
    return response.data;
  },

  async updateExternalFeed(id: number, request: ExternalFeedRequest): Promise<ExternalFeed> {
    const response = await apiClient.put<ExternalFeed>(`/api/ExternalFeeds/${id}`, request);
    return response.data;
  },

  async deleteExternalFeed(id: number): Promise<void> {
    await apiClient.delete(`/api/ExternalFeeds/${id}`);
  },

  async pollExternalFeedNow(id: number): Promise<ExternalFeed> {
    const response = await apiClient.post<ExternalFeed>(`/api/ExternalFeeds/${id}/PollNow`);
    return response.data;
  },

  // Fetches once with these settings without storing anything. feedId fills in stored secrets.
  async testExternalFeed(request: ExternalFeedRequest & { feedId?: number }): Promise<ExternalFeedTestResult> {
    const response = await apiClient.post<ExternalFeedTestResult>('/api/ExternalFeeds/Test', request);
    return response.data;
  },

  async findFeedImages(request: ExternalFeedRequest & { feedId?: number }): Promise<FindImagesResult> {
    const response = await apiClient.post<FindImagesResult>('/api/ExternalFeeds/FindImages', request);
    return response.data;
  },

  // Teams' own photo storage
  async getStorageProviders(): Promise<SourceDescriptor[]> {
    const response = await apiClient.get<SourceDescriptor[]>('/api/StorageLocations/Providers');
    return response.data;
  },

  async getTeamStorage(teamId: number): Promise<TeamStorage> {
    const response = await apiClient.get<TeamStorage>(`/api/StorageLocations/Team/${teamId}`);
    return response.data;
  },

  async verifyStorage(request: StorageLocationRequest & { locationId?: number }): Promise<StorageVerifyResult> {
    const response = await apiClient.post<StorageVerifyResult>('/api/StorageLocations/Verify', request);
    return response.data;
  },

  async createStorageLocation(request: StorageLocationRequest): Promise<{ location: StorageLocation; warning: string | null }> {
    const response = await apiClient.post<{ location: StorageLocation; warning: string | null }>('/api/StorageLocations', request);
    return response.data;
  },

  async updateStorageLocation(id: number, request: StorageLocationRequest): Promise<{ location: StorageLocation; warning: string | null }> {
    const response = await apiClient.put<{ location: StorageLocation; warning: string | null }>(`/api/StorageLocations/${id}`, request);
    return response.data;
  },

  async deleteStorageLocation(id: number): Promise<void> {
    await apiClient.delete(`/api/StorageLocations/${id}`);
  },

  async assignStorage(request: { teamId: number; level: 'team' | 'project' | 'site'; id?: number; storageLocationId: number | null }): Promise<void> {
    await apiClient.put('/api/StorageLocations/Assign', request);
  },
};

export default apiClient;
