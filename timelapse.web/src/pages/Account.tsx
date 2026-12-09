import { useState } from 'react';
import { Link } from 'react-router-dom';
import { useMutation, useQuery } from '@tanstack/react-query';
import { Loader2 } from 'lucide-react';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { EventNotificationsCard } from '@/components/EventNotificationsCard';

// The signed-in user's settings: who they are, their teams, password and sign-in email.
export function Account() {
  const { data: user } = useQuery({ queryKey: ['auth', 'me'], queryFn: api.getCurrentUser });

  return (
    <div className="container mx-auto px-4 py-6 max-w-2xl space-y-6">
      <h1 className="text-2xl font-bold">Your account</h1>

      <Card>
        <CardHeader>
          <CardTitle>{user?.email ?? '…'}</CardTitle>
          <CardDescription>{user?.isStaff ? 'Venari staff - you can see and manage everything.' : 'Your sign-in email.'}</CardDescription>
        </CardHeader>
        {user && user.teams.length > 0 && (
          <CardContent>
            <p className="text-sm font-medium mb-2">Teams</p>
            <ul className="text-sm space-y-1">
              {user.teams.map((t) => (
                <li key={t.id}>
                  <Link to={`/team/${t.id}`} className="hover:underline">
                    {t.name}
                  </Link>{' '}
                  <span className="text-muted-foreground">· {t.role}</span>
                </li>
              ))}
            </ul>
          </CardContent>
        )}
      </Card>

      <EventNotificationsCard />
      <ChangePasswordCard />
      <ChangeEmailCard currentEmail={user?.email ?? ''} />
    </div>
  );
}

function ChangePasswordCard() {
  const [current, setCurrent] = useState('');
  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');
  const change = useMutation({
    mutationFn: () => api.changePassword(current, password),
    onSuccess: () => {
      setCurrent('');
      setPassword('');
      setConfirm('');
    },
  });
  const mismatch = confirm !== '' && password !== confirm;

  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-lg">Change password</CardTitle>
      </CardHeader>
      <CardContent>
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (!mismatch) change.mutate();
          }}
          className="space-y-4"
        >
          <div className="space-y-2">
            <Label htmlFor="current-password">Current password</Label>
            <Input id="current-password" type="password" autoComplete="current-password" required value={current} onChange={(e) => setCurrent(e.target.value)} />
            <p className="text-xs text-muted-foreground">
              Forgotten it? <Link to="/forgot-password" className="underline">Reset it by email</Link> instead.
            </p>
          </div>
          <div className="space-y-2">
            <Label htmlFor="new-password">New password</Label>
            <Input id="new-password" type="password" autoComplete="new-password" required value={password} onChange={(e) => setPassword(e.target.value)} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="confirm-password">Confirm new password</Label>
            <Input id="confirm-password" type="password" autoComplete="new-password" required value={confirm} onChange={(e) => setConfirm(e.target.value)} />
            {mismatch && <p className="text-sm text-destructive">The passwords don't match.</p>}
          </div>
          {change.error && <p className="text-sm text-destructive">{errorMessage(change.error)}</p>}
          {change.isSuccess && <p className="text-sm text-green-700">Your password has been changed.</p>}
          <Button type="submit" disabled={change.isPending || mismatch}>
            {change.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
            Change password
          </Button>
        </form>
      </CardContent>
    </Card>
  );
}

function ChangeEmailCard({ currentEmail }: { currentEmail: string }) {
  const [email, setEmail] = useState('');
  const [sentTo, setSentTo] = useState<string | null>(null);
  const change = useMutation({
    mutationFn: (to: string) => api.changeEmail(to),
    onSuccess: (_, to) => {
      setSentTo(to);
      setEmail('');
    },
  });

  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-lg">Change email</CardTitle>
        <CardDescription>
          We'll send a link to the new address. Your sign-in email changes when you open it - until then it stays{' '}
          {currentEmail || 'as it is'}.
        </CardDescription>
      </CardHeader>
      <CardContent>
        <form
          onSubmit={(e) => {
            e.preventDefault();
            change.mutate(email.trim());
          }}
          className="space-y-4"
        >
          <div className="space-y-2">
            <Label htmlFor="new-email">New email</Label>
            <Input id="new-email" type="email" autoComplete="email" required value={email} onChange={(e) => setEmail(e.target.value)} />
          </div>
          {change.error && <p className="text-sm text-destructive">{errorMessage(change.error)}</p>}
          {sentTo && !change.error && (
            <p className="text-sm text-green-700">
              We've sent a confirmation link to <b>{sentTo}</b>.
            </p>
          )}
          <Button type="submit" disabled={change.isPending}>
            {change.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
            Send confirmation link
          </Button>
        </form>
      </CardContent>
    </Card>
  );
}
