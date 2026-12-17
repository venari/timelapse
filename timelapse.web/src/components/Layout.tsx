import { Suspense, useEffect, useState } from 'react';
import { Link, Outlet, useLocation } from 'react-router-dom';
import { PageLoading } from '@/components/PageLoading';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Camera, Menu, X } from 'lucide-react';
import { api } from '@/api/client';
import { Button } from '@/components/ui/button';
import { setFaroUser } from '@/lib/faro';
import { StaleVersionBanner, VersionFooter } from '@/components/VersionFooter';

export function Layout() {
  const queryClient = useQueryClient();
  const { data: user } = useQuery({
    queryKey: ['auth', 'me'],
    queryFn: api.getCurrentUser,
  });

  useEffect(() => setFaroUser(user?.email), [user?.email]);

  // Phone-width menu: closed again whenever a link in it is followed.
  const [menuOpen, setMenuOpen] = useState(false);
  const location = useLocation();
  useEffect(() => setMenuOpen(false), [location.pathname]);

  const links = [
    { to: '/dashboard', label: 'Sites' },
    { to: '/event', label: 'Events' },
    { to: '/cameras', label: 'Cameras' },
    { to: '/teams', label: 'Teams' },
    ...(user?.isStaff ? [{ to: '/firmware-updates', label: 'Firmware' }] : []),
  ];
  const accountLabel = user
    ? user.email + (user.isStaff ? ' · Venari staff' : user.teams.length === 1 ? ` · ${user.teams[0].name}` : '')
    : '';
  const accountTitle = user
    ? `Account settings - ${user.teams.map((t) => `${t.name} (${t.role})`).join(', ')}`
    : undefined;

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
            {/* Wide screens: everything in one row. */}
            <div className="hidden md:flex gap-4">
              {links.map((l) => (
                <Link key={l.to} to={l.to} className="text-sm hover:underline">
                  {l.label}
                </Link>
              ))}
            </div>
            {user && (
              <div className="ml-auto hidden md:flex min-w-0 items-center gap-3">
                <Link to="/account" className="truncate text-sm text-muted-foreground hover:underline" title={accountTitle}>
                  {accountLabel}
                </Link>
                <Button variant="outline" size="sm" onClick={handleLogout} className="shrink-0">
                  Log out
                </Button>
              </div>
            )}
            {/* Phones: a menu button, opening the same links as a list below. */}
            <Button
              variant="ghost"
              size="sm"
              className="ml-auto md:hidden"
              aria-label={menuOpen ? 'Close menu' : 'Open menu'}
              aria-expanded={menuOpen}
              aria-controls="site-menu"
              onClick={() => setMenuOpen(!menuOpen)}
            >
              {menuOpen ? <X className="h-5 w-5" /> : <Menu className="h-5 w-5" />}
            </Button>
          </div>
          {menuOpen && (
            <div id="site-menu" className="md:hidden mt-3 flex flex-col border-t pt-2">
              {links.map((l) => (
                <Link key={l.to} to={l.to} className="rounded px-2 py-2.5 text-sm hover:bg-muted">
                  {l.label}
                </Link>
              ))}
              {user && (
                <div className="mt-2 flex items-center gap-3 border-t pt-3">
                  <Link to="/account" className="min-w-0 flex-1 truncate text-sm text-muted-foreground hover:underline" title={accountTitle}>
                    {accountLabel}
                  </Link>
                  <Button variant="outline" size="sm" onClick={handleLogout} className="shrink-0">
                    Log out
                  </Button>
                </div>
              )}
            </div>
          )}
        </div>
      </nav>
      <StaleVersionBanner />

      <Suspense fallback={<PageLoading />}>
        <Outlet />
      </Suspense>
      <VersionFooter />
    </div>
  );
}
