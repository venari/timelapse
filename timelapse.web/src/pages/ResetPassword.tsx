import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useMutation } from '@tanstack/react-query';
import { Loader2 } from 'lucide-react';
import { api, errorMessage } from '@/api/client';
import { AuthCard } from '@/components/AuthCard';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';

// Where the password reset email links to: /reset-password?email=...&code=...
// Links sent by the old Identity pages have no email, so it can be typed in.
export function ResetPassword() {
  const [searchParams] = useSearchParams();
  const code = searchParams.get('code') ?? '';
  const [email, setEmail] = useState(searchParams.get('email') ?? '');
  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');
  const reset = useMutation({ mutationFn: () => api.resetPassword(email.trim(), code, password) });
  const mismatch = confirm !== '' && password !== confirm;

  if (!code) {
    return (
      <AuthCard title="Reset your password">
        <div className="space-y-4 text-sm">
          <p>This link is incomplete. Copy the whole link from the email, or ask for a new one.</p>
          <Link to="/forgot-password" className="block text-center text-muted-foreground hover:underline">
            Send me a new link
          </Link>
        </div>
      </AuthCard>
    );
  }

  if (reset.isSuccess) {
    return (
      <AuthCard title="Password changed">
        <div className="space-y-4 text-sm">
          <p>You can now sign in with your new password.</p>
          <Button asChild className="w-full">
            <Link to={`/login?email=${encodeURIComponent(email.trim())}`}>Sign in</Link>
          </Button>
        </div>
      </AuthCard>
    );
  }

  return (
    <AuthCard title="Choose a new password">
      <form
        onSubmit={(e) => {
          e.preventDefault();
          if (!mismatch) reset.mutate();
        }}
        className="space-y-4"
      >
        <div className="space-y-2">
          <Label htmlFor="email">Email</Label>
          <Input id="email" type="email" autoComplete="username" required value={email} onChange={(e) => setEmail(e.target.value)} />
        </div>
        <div className="space-y-2">
          <Label htmlFor="password">New password</Label>
          <Input id="password" type="password" autoComplete="new-password" required value={password} onChange={(e) => setPassword(e.target.value)} />
        </div>
        <div className="space-y-2">
          <Label htmlFor="confirm">Confirm new password</Label>
          <Input id="confirm" type="password" autoComplete="new-password" required value={confirm} onChange={(e) => setConfirm(e.target.value)} />
          {mismatch && <p className="text-sm text-destructive">The passwords don't match.</p>}
        </div>
        {reset.error && (
          <p className="text-sm text-destructive">
            {errorMessage(reset.error)}{' '}
            {/* Expired or already-used links can't be fixed here; password rule errors can. */}
            {errorMessage(reset.error).includes('expired') && (
              <Link to={`/forgot-password?email=${encodeURIComponent(email.trim())}`} className="underline">
                Send a new link
              </Link>
            )}
          </p>
        )}
        <Button type="submit" className="w-full" disabled={reset.isPending || mismatch}>
          {reset.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
          Change password
        </Button>
      </form>
    </AuthCard>
  );
}
