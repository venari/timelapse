import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router-dom';
import { api, errorMessage } from '@/api/client';
import { DeviceCard } from '@/components/DeviceCard';
import { Tabs, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Loader2 } from 'lucide-react';

type Filter = 'all' | 'onSite' | 'maintenance' | 'retired';

// The hardware view: every camera the user's teams own (Venari staff: all), with its status and
// where it is. Customers browse sites (the dashboard) instead. Retired cameras get their own tab
// and are left out of the others.
export function Cameras() {
  const [filter, setFilter] = useState<Filter>('all');
  const { data: devices, isLoading, error } = useQuery({
    queryKey: ['devices', 'withRetired'],
    queryFn: () => api.getDevices(true),
    refetchInterval: 30000, // Refetch every 30 seconds for real-time updates
  });

  if (isLoading) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <Loader2 className="h-8 w-8 animate-spin text-primary" />
      </div>
    );
  }

  if (error) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <div className="text-center">
          <h2 className="text-2xl font-bold text-destructive mb-2">Error Loading Cameras</h2>
          <p className="text-muted-foreground">{errorMessage(error)}</p>
        </div>
      </div>
    );
  }

  const retired = (devices ?? []).filter((d) => d.retired);
  const all = (devices ?? []).filter((d) => !d.retired);
  const shown =
    filter === 'retired'
      ? retired
      : all.filter((d) => (filter === 'all' ? true : filter === 'onSite' ? !!d.currentAssignment : !d.currentAssignment));
  const maintenanceCount = all.filter((d) => !d.currentAssignment).length;

  return (
    <div className="container mx-auto py-8 px-4">
      <div className="mb-8 flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="text-4xl font-bold mb-2">Cameras</h1>
          <p className="text-muted-foreground">
            Camera hardware, status and where each one is ·{' '}
            <Link to="/cameras/trends" className="underline">Trends</Link>
          </p>
        </div>
        <Tabs value={filter} onValueChange={(v) => setFilter(v as Filter)}>
          <TabsList>
            <TabsTrigger value="all">All ({all.length})</TabsTrigger>
            <TabsTrigger value="onSite">On a site ({all.length - maintenanceCount})</TabsTrigger>
            <TabsTrigger value="maintenance">In maintenance ({maintenanceCount})</TabsTrigger>
            {retired.length > 0 && <TabsTrigger value="retired">Retired ({retired.length})</TabsTrigger>}
          </TabsList>
        </Tabs>
      </div>

      <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
        {shown.length > 0 ? (
          shown.map((device) => <DeviceCard key={device.id} device={device} />)
        ) : (
          <div className="col-span-full text-center py-12">
            <p className="text-muted-foreground">No cameras here</p>
          </div>
        )}
      </div>
    </div>
  );
}
