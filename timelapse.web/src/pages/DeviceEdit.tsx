import { useEffect, useState } from 'react';
import axios from 'axios';
import { Link, useParams, useNavigate } from 'react-router-dom';
import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { useForm, Controller } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { z } from 'zod';
import { api } from '@/api/client';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Switch } from '@/components/ui/switch';
import { Textarea } from '@/components/ui/textarea';
import { Button } from '@/components/ui/button';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { PlacementLine } from '@/components/PlacementLine';
import { DeviceOwnerCard } from '@/components/DeviceOwnerCard';
import { PrivacyMaskEditor } from '@/components/PrivacyMaskEditor';
import { DeviceNav } from '@/components/DeviceNav';
import { LastSeen } from '@/components/DeviceCard';
import { Eye, EyeOff, Loader2 } from 'lucide-react';
import type { DeviceUpdateRequest } from '@/types';

// The API answers a rejected save with 400 and a {field: message} object (DeviceUpdateService) -
// show those messages rather than axios's generic "Request failed with status code 400".
function saveErrorMessage(error: unknown): string {
  if (axios.isAxiosError(error) && error.response?.data && typeof error.response.data === 'object') {
    const messages = Object.values(error.response.data as Record<string, unknown>).filter(
      (m): m is string => typeof m === 'string'
    );
    if (messages.length > 0) {
      return messages.join(' ');
    }
  }
  return error instanceof Error ? error.message : 'Failed to save device';
}

const deviceEditSchema = z.object({
  name: z.string().min(1, 'Name is required'),
  description: z.string().optional().nullable(),
  shortDescription: z.string().optional().nullable(),
  supportMode: z.boolean(),
  monitoringMode: z.boolean(),
  hibernateMode: z.boolean(),
  powerOff: z.boolean(),
  service: z.boolean(),
  wideAngle: z.boolean(),
  retired: z.boolean(),
  sleepDuringNight: z.boolean(),
  // Plain z.number() (not z.coerce.number()) so the schema's input and output types
  // match - the number inputs below already coerce via register(..., { valueAsNumber:
  // true }), and mixing that with z.coerce breaks zodResolver's generic inference.
  daytimeStartsAtH: z.number().int(),
  daytimeEndsAtH: z.number().int(),
  utcOffsetMinutes: z.number().int(),
  cameraIntervalS: z.number().int(),
  apiUrl: z.string(),
  hflip: z.boolean(),
  vflip: z.boolean(),
  enableLongExposureAtNight: z.boolean(),
  longExposureXclkHz: z.number().int(),
  irMode: z.enum(['auto', 'off', 'night']),
  irFilterDirection: z.enum(['auto', 'normal', 'reversed']),
  irColour: z.boolean(),
  geoIntervalS: z.number().int(),
  autoSyncPeriodS: z.number().int(),
  configCheckIntervalS: z.number().int().min(0),
  resetSetupApAttempts: z.boolean(),
  wifiEnabled: z.boolean(),
  cellularEnabled: z.boolean(),
  wifiSsid: z.string().max(32, 'At most 32 characters'),
  wifiPassword: z
    .string()
    .refine((p) => p.length === 0 || (p.length >= 8 && p.length <= 64), 'Empty (open network) or 8-64 characters'),
  networkConfigRevision: z.number().int(),
  // 0 = no update (stay on the running firmware), otherwise a Firmware id.
  targetFirmwareId: z.number().int(),
  allowFirmwareOverCellular: z.boolean(),
});

type DeviceEditForm = z.infer<typeof deviceEditSchema>;

const emptyDefaults: DeviceEditForm = {
  name: '',
  description: '',
  shortDescription: '',
  supportMode: false,
  monitoringMode: false,
  hibernateMode: false,
  powerOff: false,
  service: false,
  wideAngle: false,
  retired: false,
  sleepDuringNight: false,
  daytimeStartsAtH: 7,
  daytimeEndsAtH: 17,
  utcOffsetMinutes: 720,
  cameraIntervalS: 300,
  apiUrl: '',
  hflip: false,
  vflip: false,
  enableLongExposureAtNight: true,
  longExposureXclkHz: 8000000,
  irMode: 'auto',
  irFilterDirection: 'auto',
  irColour: false,
  geoIntervalS: 0,
  autoSyncPeriodS: 300,
  configCheckIntervalS: 0,
  resetSetupApAttempts: false,
  wifiEnabled: true,
  cellularEnabled: true,
  wifiSsid: '',
  wifiPassword: '',
  networkConfigRevision: 0,
  targetFirmwareId: 0,
  allowFirmwareOverCellular: true,
};

const RECORDED_LOCATIONS_DAYS = 7;

export function DeviceEdit() {
  const { deviceId } = useParams<{ deviceId: string }>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  const {
    data: device,
    isLoading: deviceLoading,
    error: deviceError,
  } = useQuery({
    queryKey: ['device', deviceId],
    queryFn: () => api.getDevice(Number(deviceId)),
    enabled: !!deviceId,
  });

  const { data: currentUser } = useQuery({ queryKey: ['auth', 'me'], queryFn: api.getCurrentUser });

  const { data: firmware, isLoading: firmwareLoading, isError: firmwareError } = useQuery({
    queryKey: ['firmware'],
    queryFn: api.getFirmware,
  });

  const { data: recordedLocations } = useQuery({
    queryKey: ['recordedLocations', deviceId, RECORDED_LOCATIONS_DAYS],
    queryFn: () => api.getRecordedLocations(Number(deviceId), RECORDED_LOCATIONS_DAYS),
    enabled: !!deviceId,
  });

  const {
    register,
    control,
    handleSubmit,
    watch,
    reset,
    formState: { errors },
  } = useForm<DeviceEditForm>({
    resolver: zodResolver(deviceEditSchema),
    defaultValues: emptyDefaults,
  });

  useEffect(() => {
    if (!device) return;

    reset({
      name: device.name,
      description: device.description ?? '',
      shortDescription: device.shortDescription ?? '',
      supportMode: device.supportMode,
      monitoringMode: device.monitoringMode,
      hibernateMode: device.hibernateMode,
      powerOff: device.powerOff,
      service: device.service,
      wideAngle: device.wideAngle,
      retired: device.retired,
      sleepDuringNight: device.sleepDuringNight ?? emptyDefaults.sleepDuringNight,
      daytimeStartsAtH: device.daytimeStartsAtH ?? emptyDefaults.daytimeStartsAtH,
      daytimeEndsAtH: device.daytimeEndsAtH ?? emptyDefaults.daytimeEndsAtH,
      utcOffsetMinutes: device.utcOffsetMinutes ?? emptyDefaults.utcOffsetMinutes,
      cameraIntervalS: device.cameraIntervalS ?? emptyDefaults.cameraIntervalS,
      apiUrl: device.apiUrl ?? emptyDefaults.apiUrl,
      hflip: device.hflip ?? emptyDefaults.hflip,
      vflip: device.vflip ?? emptyDefaults.vflip,
      enableLongExposureAtNight: device.enableLongExposureAtNight ?? emptyDefaults.enableLongExposureAtNight,
      longExposureXclkHz: device.longExposureXclkHz ?? emptyDefaults.longExposureXclkHz,
      irMode: device.irMode ?? emptyDefaults.irMode,
      irFilterDirection: device.irFilterDirection ?? emptyDefaults.irFilterDirection,
      irColour: device.irColour ?? emptyDefaults.irColour,
      geoIntervalS: device.geoIntervalS ?? emptyDefaults.geoIntervalS,
      autoSyncPeriodS: device.autoSyncPeriodS ?? emptyDefaults.autoSyncPeriodS,
      configCheckIntervalS: device.configCheckIntervalS ?? emptyDefaults.configCheckIntervalS,
      resetSetupApAttempts: device.resetSetupApAttempts ?? emptyDefaults.resetSetupApAttempts,
      wifiEnabled: device.wifiEnabled ?? emptyDefaults.wifiEnabled,
      cellularEnabled: device.cellularEnabled ?? emptyDefaults.cellularEnabled,
      wifiSsid: device.wifiSsid ?? emptyDefaults.wifiSsid,
      wifiPassword: device.wifiPassword ?? emptyDefaults.wifiPassword,
      networkConfigRevision: device.networkConfigRevision ?? emptyDefaults.networkConfigRevision,
      targetFirmwareId: device.targetFirmwareId ?? 0,
      allowFirmwareOverCellular: device.allowFirmwareOverCellular ?? emptyDefaults.allowFirmwareOverCellular,
    });
  }, [device, reset]);

  const mutation = useMutation({
    mutationFn: (payload: DeviceUpdateRequest) => api.updateDevice(Number(deviceId), payload),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['device', deviceId] });
      queryClient.invalidateQueries({ queryKey: ['devices'] });
      navigate(`/device/${deviceId}`);
    },
  });

  const onSubmit = (values: DeviceEditForm) => {
    mutation.mutate(values as DeviceUpdateRequest);
  };

  const [showWifiPassword, setShowWifiPassword] = useState(false);
  const wifiEnabled = watch('wifiEnabled');
  const cellularEnabled = watch('cellularEnabled');
  const wifiSsid = watch('wifiSsid');
  const wifiPassword = watch('wifiPassword');
  const wifiCredsChanged =
    !!device && (wifiSsid !== (device.wifiSsid ?? '') || wifiPassword !== (device.wifiPassword ?? ''));

  // Images for this device's board (all of them until it has reported one), plus whatever it's
  // currently targeted at even if that's for another board, so the select can show it.
  const firmwareChoices = (firmware ?? []).filter(
    (f) => !device?.firmwareBoard || f.board === device.firmwareBoard || f.id === device?.targetFirmwareId
  );
  // The device's current target, if the list doesn't have it (e.g. the list failed to load) -
  // the select still needs an item for it, or it shows nothing.
  const targetMissingFromList =
    !!device?.targetFirmwareId && !firmwareChoices.some((f) => f.id === device.targetFirmwareId);
  const formatUtc = (iso?: string | null) => (iso ? new Date(iso).toLocaleString() : '');

  const isFeed = device?.externalFeedId != null;

  if (deviceLoading) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <Loader2 className="h-8 w-8 animate-spin text-primary" />
      </div>
    );
  }

  if (deviceError) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <div className="text-center">
          <h2 className="text-2xl font-bold text-destructive mb-2">Error Loading Device</h2>
          <p className="text-muted-foreground">
            {deviceError instanceof Error ? deviceError.message : 'An unknown error occurred'}
          </p>
        </div>
      </div>
    );
  }

  return (
    <div className="container mx-auto py-8 px-4 max-w-3xl">
      <div className="mb-6">
        <h1 className="text-4xl font-bold mb-2">Edit {device?.name}</h1>
        <p className="text-muted-foreground">Update device settings, camera configuration and network</p>
        {device && <DeviceNav device={device} />}
      </div>

      {currentUser?.isStaff && device && <DeviceOwnerCard device={device} />}

      <form onSubmit={handleSubmit(onSubmit)} className="space-y-6">
        <Card>
          <CardHeader>
            <CardTitle>Device</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="space-y-2">
              <Label>Serial Number</Label>
              <Input value={device?.serialNumber ?? ''} disabled />
              <LastSeen lastSeenAt={device?.lastSeenAt} />
            </div>
            <div className="space-y-2">
              <Label htmlFor="name">Name</Label>
              <Input id="name" {...register('name')} />
              {errors.name && <p className="text-sm text-destructive">{errors.name.message}</p>}
            </div>
            <div className="space-y-2">
              <Label htmlFor="shortDescription">Short Description</Label>
              <Input id="shortDescription" {...register('shortDescription')} />
            </div>
            <div className="space-y-2">
              <Label htmlFor="description">Description</Label>
              <Textarea id="description" rows={3} {...register('description')} />
            </div>

            {(
              [
                ['supportMode', 'Support Mode'],
                ['monitoringMode', 'Monitoring Mode'],
                ['hibernateMode', 'Hibernate Mode'],
                ['powerOff', 'Power Off'],
                ['wideAngle', 'Wide Angle'],
                ['service', 'Service'],
                ['retired', 'Retired'],
              ] as const
            ).map(([field, label]) => (
              <div key={field} className="flex items-center justify-between">
                <Label htmlFor={field}>{label}</Label>
                <Controller
                  name={field}
                  control={control}
                  render={({ field: { value, onChange } }) => (
                    <Switch id={field} checked={value} onCheckedChange={onChange} />
                  )}
                />
              </div>
            ))}
          </CardContent>
        </Card>

        {/* Board settings - they don't apply to an external feed, whose photos the server fetches. */}
        {!isFeed && (<>
        <Card>
          <CardHeader>
            <CardTitle>Camera Configuration</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="flex items-center justify-between">
              <Label htmlFor="sleepDuringNight">Sleep During Night</Label>
              <Controller
                name="sleepDuringNight"
                control={control}
                render={({ field: { value, onChange } }) => (
                  <Switch id="sleepDuringNight" checked={value} onCheckedChange={onChange} />
                )}
              />
            </div>
            <div className="grid grid-cols-2 gap-4">
              <div className="space-y-2">
                <Label htmlFor="daytimeStartsAtH">Daytime Starts At (h)</Label>
                <Input id="daytimeStartsAtH" type="number" {...register('daytimeStartsAtH', { valueAsNumber: true })} />
              </div>
              <div className="space-y-2">
                <Label htmlFor="daytimeEndsAtH">Daytime Ends At (h)</Label>
                <Input id="daytimeEndsAtH" type="number" {...register('daytimeEndsAtH', { valueAsNumber: true })} />
              </div>
              <div className="space-y-2">
                <Label htmlFor="utcOffsetMinutes">UTC Offset (minutes)</Label>
                <Input id="utcOffsetMinutes" type="number" {...register('utcOffsetMinutes', { valueAsNumber: true })} />
                <p className="text-sm text-muted-foreground">
                  Only affects Daytime Starts/Ends At above. NZST = 720, NZDT = 780 - not
                  auto-adjusted for daylight saving.
                </p>
              </div>
              <div className="space-y-2">
                <Label htmlFor="cameraIntervalS">Camera Interval (s)</Label>
                <Input id="cameraIntervalS" type="number" {...register('cameraIntervalS', { valueAsNumber: true })} />
              </div>
              <div className="space-y-2">
                <Label htmlFor="geoIntervalS">Geo Interval (s)</Label>
                <Input id="geoIntervalS" type="number" {...register('geoIntervalS', { valueAsNumber: true })} />
              </div>
              <div className="space-y-2">
                <Label htmlFor="autoSyncPeriodS">Auto Sync Period (s)</Label>
                <Input id="autoSyncPeriodS" type="number" {...register('autoSyncPeriodS', { valueAsNumber: true })} />
              </div>
              <div className="space-y-2">
                <Label htmlFor="configCheckIntervalS">Config Check Interval (s, 0 = off)</Label>
                <Input id="configCheckIntervalS" type="number" {...register('configCheckIntervalS', { valueAsNumber: true })} />
              </div>
            </div>
            <div className="flex items-center justify-between">
              <Label htmlFor="hflip">Horizontal Flip</Label>
              <Controller
                name="hflip"
                control={control}
                render={({ field: { value, onChange } }) => (
                  <Switch id="hflip" checked={value} onCheckedChange={onChange} />
                )}
              />
            </div>
            <div className="flex items-center justify-between">
              <Label htmlFor="vflip">Vertical Flip</Label>
              <Controller
                name="vflip"
                control={control}
                render={({ field: { value, onChange } }) => (
                  <Switch id="vflip" checked={value} onCheckedChange={onChange} />
                )}
              />
            </div>
            <div className="flex items-center justify-between">
              <Label htmlFor="enableLongExposureAtNight">Enable Long Exposure At Night</Label>
              <Controller
                name="enableLongExposureAtNight"
                control={control}
                render={({ field: { value, onChange } }) => (
                  <Switch id="enableLongExposureAtNight" checked={value} onCheckedChange={onChange} />
                )}
              />
            </div>
            <div className="space-y-2">
              <Label htmlFor="longExposureXclkHz">Long Exposure XCLK (Hz)</Label>
              <Input id="longExposureXclkHz" type="number" {...register('longExposureXclkHz', { valueAsNumber: true })} />
            </div>
            <div className="flex items-center justify-between">
              <Label htmlFor="resetSetupApAttempts">Reset Setup AP Attempts</Label>
              <Controller
                name="resetSetupApAttempts"
                control={control}
                render={({ field: { value, onChange } }) => (
                  <Switch id="resetSetupApAttempts" checked={value} onCheckedChange={onChange} />
                )}
              />
            </div>
            <p className="text-sm text-muted-foreground">
              Lets the device re-enter setup-AP mode next time it power-cycles. Clears itself once
              the device picks it up.
            </p>
            <div className="space-y-2">
              <Label htmlFor="apiUrl">API URL</Label>
              <Input id="apiUrl" {...register('apiUrl')} />
            </div>
          </CardContent>
        </Card>

        {/* Hidden once the board has said it has no IR board; shown (with a note) if it hasn't said. */}
        {device?.irBoardFitted !== false && (
          <Card>
            <CardHeader>
              <CardTitle>Infrared Night Photos</CardTitle>
            </CardHeader>
            <CardContent className="space-y-4">
              <p className="text-sm text-muted-foreground">
                {device?.irBoardFitted
                  ? `Infrared board fitted: ${device.irStatus}.`
                  : "This camera hasn't reported whether it has an infrared board. These settings do nothing without one."}
              </p>
              <div className="space-y-2">
                <Label htmlFor="irMode">Infrared LEDs</Label>
                <Controller
                  name="irMode"
                  control={control}
                  render={({ field: { value, onChange } }) => (
                    <Select value={value} onValueChange={onChange}>
                      <SelectTrigger id="irMode">
                        <SelectValue />
                      </SelectTrigger>
                      <SelectContent>
                        <SelectItem value="auto">At night</SelectItem>
                        <SelectItem value="off">Off</SelectItem>
                        <SelectItem value="night">Always (testing)</SelectItem>
                      </SelectContent>
                    </Select>
                  )}
                />
                <p className="text-sm text-muted-foreground">
                  Always uses it in daylight too - set it back afterwards.
                </p>
              </div>
              <div className="flex items-center justify-between">
                <Label htmlFor="irColour">Keep Infrared Photos in Colour</Label>
                <Controller
                  name="irColour"
                  control={control}
                  render={({ field: { value, onChange } }) => (
                    <Switch id="irColour" checked={value} onCheckedChange={onChange} />
                  )}
                />
              </div>
              <p className="text-sm text-muted-foreground">
                Infrared has no real colours, so expect a pink or purple cast. Off makes these photos black and white.
              </p>
              <div className="space-y-2">
                <Label htmlFor="irFilterDirection">Filter Direction</Label>
                <Controller
                  name="irFilterDirection"
                  control={control}
                  render={({ field: { value, onChange } }) => (
                    <Select value={value} onValueChange={onChange}>
                      <SelectTrigger id="irFilterDirection">
                        <SelectValue />
                      </SelectTrigger>
                      <SelectContent>
                        <SelectItem value="auto">Auto - the camera works it out</SelectItem>
                        <SelectItem value="normal">Normal</SelectItem>
                        <SelectItem value="reversed">Reversed</SelectItem>
                      </SelectContent>
                    </Select>
                  )}
                />
                <p className="text-sm text-muted-foreground">
                  Leave on Auto unless daytime photos stay pink or purple, or night photos stay dark: the camera
                  corrects a filter wired back to front on its first night photo after a restart. Otherwise pick
                  whichever of Normal and Reversed it isn't using now.
                </p>
              </div>
            </CardContent>
          </Card>
        )}

        <Card>
          <CardHeader>
            <CardTitle>Network</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <p className="text-sm text-muted-foreground">
              These can also be changed on the board's setup page. A change made there replaces
              what's here. A change saved here reaches the board the next time it connects.
            </p>
            {(
              [
                ['wifiEnabled', 'WiFi Enabled'],
                ['cellularEnabled', 'Cellular Enabled'],
              ] as const
            ).map(([field, label]) => (
              <div key={field} className="flex items-center justify-between">
                <Label htmlFor={field}>{label}</Label>
                <Controller
                  name={field}
                  control={control}
                  render={({ field: { value, onChange } }) => (
                    <Switch id={field} checked={value} onCheckedChange={onChange} />
                  )}
                />
              </div>
            ))}
            {!wifiEnabled && !cellularEnabled && (
              <p className="text-sm text-destructive">
                WiFi and cellular can't both be turned off from here: the board would never connect
                again to pick up a change. Only the board's setup page can do that.
              </p>
            )}
            <div className="space-y-2">
              <Label htmlFor="wifiSsid">WiFi Network (SSID)</Label>
              <Input id="wifiSsid" maxLength={32} autoComplete="off" {...register('wifiSsid')} />
              <p className="text-sm text-muted-foreground">Leave blank to use the network built into the firmware.</p>
              {errors.wifiSsid && <p className="text-sm text-destructive">{errors.wifiSsid.message}</p>}
            </div>
            <div className="space-y-2">
              <Label htmlFor="wifiPassword">WiFi Password</Label>
              <div className="flex gap-2">
                <Input
                  id="wifiPassword"
                  type={showWifiPassword ? 'text' : 'password'}
                  maxLength={64}
                  autoComplete="new-password"
                  {...register('wifiPassword')}
                />
                <Button
                  type="button"
                  variant="outline"
                  size="icon"
                  onClick={() => setShowWifiPassword((s) => !s)}
                  aria-label={showWifiPassword ? 'Hide password' : 'Show password'}
                >
                  {showWifiPassword ? <EyeOff className="h-4 w-4" /> : <Eye className="h-4 w-4" />}
                </Button>
              </div>
              {errors.wifiPassword && <p className="text-sm text-destructive">{errors.wifiPassword.message}</p>}
            </div>
            {!cellularEnabled && wifiCredsChanged && (
              <p className="text-sm text-amber-600">
                Without cellular, the board can only reach the server over WiFi. If the network name
                or password is wrong, it won't connect again until someone fixes it on the board's
                setup page.
              </p>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>Firmware</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="space-y-1 text-sm">
              <div>
                <span className="text-muted-foreground">Running: </span>
                {device?.firmwareVersion ? (
                  <>
                    <code>{device.firmwareVersion}</code>
                    <span className="text-muted-foreground">
                      {' '}on {device.firmwareBoard}, reported {formatUtc(device.firmwareReportedAt)}
                    </span>
                  </>
                ) : (
                  <span className="text-muted-foreground">not reported yet (firmware from before OTA support)</span>
                )}
              </div>
              {device?.firmwareUpdateStatus && (
                <div>
                  <span className="text-muted-foreground">Last update report: </span>
                  {device.firmwareUpdateStatus}
                  <span className="text-muted-foreground"> ({formatUtc(device.firmwareUpdateStatusAt)})</span>
                </div>
              )}
            </div>
            <div className="space-y-2">
              <Label htmlFor="targetFirmwareId">Update To</Label>
              <Controller
                name="targetFirmwareId"
                control={control}
                render={({ field: { value, onChange } }) =>
                  // Only mounted once the list has loaded: a Radix Select given its value before
                  // the matching item exists shows a blank trigger, and doesn't fill it in when the
                  // items arrive later - which is what a page refresh did (device loads first).
                  firmwareLoading ? (
                    <Input id="targetFirmwareId" value="Loading firmware list..." disabled />
                  ) : (
                  <Select value={String(value)} onValueChange={(v) => onChange(Number(v))}>
                    <SelectTrigger id="targetFirmwareId">
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value="0">No update - stay on the running firmware</SelectItem>
                      {targetMissingFromList && device?.targetFirmwareId && (
                        <SelectItem value={String(device.targetFirmwareId)}>
                          {device.targetFirmwareVersion || `Firmware ${device.targetFirmwareId}`}
                        </SelectItem>
                      )}
                      {firmwareChoices.map((f) => (
                        <SelectItem key={f.id} value={String(f.id)}>
                          {f.version} ({f.board}, {new Date(f.uploadedAt).toLocaleDateString()}
                          {f.notes ? ` - ${f.notes}` : ''})
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                  )
                }
              />
              {firmwareError && (
                <p className="text-sm text-destructive">Couldn't load the firmware list.</p>
              )}
              <p className="text-sm text-muted-foreground">
                The board downloads it next time it syncs, switches to it, and keeps it only if it
                reaches the server on its first wake. Otherwise it goes back to the previous
                firmware by itself. Upload images on the <Link to="/firmware-updates" className="underline">Firmware</Link> page.
              </p>
              {errors.targetFirmwareId && (
                <p className="text-sm text-destructive">{errors.targetFirmwareId.message}</p>
              )}
            </div>
            <div className="flex items-center justify-between">
              <Label htmlFor="allowFirmwareOverCellular">Allow Firmware Download Over Cellular (about 1.2 MB)</Label>
              <Controller
                name="allowFirmwareOverCellular"
                control={control}
                render={({ field: { value, onChange } }) => (
                  <Switch id="allowFirmwareOverCellular" checked={value} onCheckedChange={onChange} />
                )}
              />
            </div>
          </CardContent>
        </Card>
        </>)}

        <Card>
          <CardHeader>
            <CardTitle>Where it is</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            {device && <PlacementLine device={device} />}
            <p className="text-sm text-muted-foreground">
              A camera's position and direction belong to the site viewpoint it's on - set them on the site page
              ("Camera position"), where its recent GPS fixes are shown on the map. Everywhere it has ever been is
              under Location history on its{' '}
              <Link to={`/device/${deviceId}`} className="text-primary hover:underline">
                camera page
              </Link>
              .
            </p>
            {recordedLocations && recordedLocations.length > 0 && (
              <div className="space-y-2">
                <Label>GPS fixes reported in the last {RECORDED_LOCATIONS_DAYS} days</Label>
                <div className="max-h-48 overflow-y-auto rounded-md border divide-y">
                  {recordedLocations.map((point) => (
                    <div key={point.id} className="flex items-center justify-between px-3 py-2 text-sm">
                      <span>{new Date(point.timestamp).toLocaleString()}</span>
                      <span className="text-muted-foreground">
                        {point.latitude.toFixed(6)}, {point.longitude.toFixed(6)}
                      </span>
                    </div>
                  ))}
                </div>
              </div>
            )}
          </CardContent>
        </Card>

        {mutation.isError && (
          <p className="text-sm text-destructive">
            {saveErrorMessage(mutation.error)}
          </p>
        )}

        <Button type="submit" size="lg" disabled={mutation.isPending}>
          {mutation.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
          Save
        </Button>
      </form>

      {/* Saved on its own, not with the form above - it doesn't go to the camera. */}
      {deviceId && (
        <div className="mt-6">
          <PrivacyMaskEditor
            description="Areas to hide in every photo this camera takes, wherever it's installed. Sites it's on can add their own areas too."
            queryKey={['privacyMask', 'device', Number(deviceId)]}
            load={() => api.getDevicePrivacyMask(Number(deviceId))}
            save={(polygons, style) => api.setDevicePrivacyMask(Number(deviceId), polygons, style)}
          />
        </div>
      )}
    </div>
  );
}
