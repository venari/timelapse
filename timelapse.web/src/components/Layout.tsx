import { Suspense, useEffect } from 'react';
import { Link, Outlet } from 'react-router-dom';
import { PageLoading } from '@/components/PageLoading';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Camera } from 'lucide-react';
import { api } from '@/api/client';
import { Button } from '@/components/ui/button';
import { setFaroUser } from '@/lib/faro';

export function Layout() {
  const queryClient = useQueryClient();
  const { data: user } = useQuery({
    queryKey: ['auth', 'me'],
    queryFn: api.getCurrentUser,
  });

  useEffect(() => setFaroUser(user?.email), [user?.email]);

  const handleLogout = async () => {
    await api.logout();
    setFaroUser(null);
    queryClient.clear();
    window.location.href = '/login';
  };

  return (
    <div className="min-h-screen bg-background">
      <nav className="border-b">
        <div className="container mx-auto px-4 py-4">
          <div className="flex items-center gap-6">
            <Link to="/dashboard" className="flex items-center gap-2 font-bold text-xl">
              <Camera className="h-6 w-6" />
              Envirocam
            </Link>
            <div className="flex gap-4">
              <Link to="/dashboard" className="text-sm hover:underline">
                Sites
              </Link>
              <Link to="/event" className="text-sm hover:underline">
                Events
              </Link>
              <Link to="/cameras" className="text-sm hover:underline">
                Cameras
              </Link>
              <Link to="/teams" className="text-sm hover:underline">
                Teams
              </Link>
              {user?.isStaff && (
                <Link to="/firmware-updates" className="text-sm hover:underline">
                  Firmware
                </Link>
              )}
            </div>
            {user && (
              <div className="ml-auto flex items-center gap-3">
{/* Password, email and two-factor settings are still the Identity (Razor) pages. */}
                <a
                  href="/Identity/Account/Manage"
                  className="text-sm text-muted-foreground hover:underline"
                  title={`Account settings - ${user.teams.map((t) => `${t.name} (${t.role})`).join(', ')}`}
                >
                  {user.email}
                  {user.isStaff ? ' · Venari staff' : user.teams.length === 1 ? ` · ${user.teams[0].name}` : ''}
                </a>
                <Button variant="outline" size="sm" onClick={handleLogout}>
                  Log out
                </Button>
              </div>
            )}
          </div>
        </div>
      </nav>

      <Suspense fallback={<PageLoading />}>
        <Outlet />
      </Suspense>
    </div>
  );
}
