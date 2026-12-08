import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useMutation } from '@tanstack/react-query';
import { Loader2 } from 'lucide-react';
import { api, errorMessage } from '@/api/client';
import { AuthCard } from '@/components/AuthCard';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';

// Emails a password reset link. The answer is the same whether or not the account exists.
export function ForgotPassword() {
  const [searchParams] = useSearchParams();
  const [email, setEmail] = useState(searchParams.get('email') ?? '');
  const send = useMutation({ mutationFn: () => api.forgotPassword(email.trim()) });

  if (send.isSuccess) {
    return (
      <AuthCard title="Check your email">
        <div className="space-y-4 text-sm">
          <p>
            If there's an account for <b>{email.trim()}</b>, we've sent it a link to choose a new password. It may take a
            few minutes to arrive - check your spam folder too.
          </p>
          <Link to="/login" className="block text-center text-muted-foreground hover:underline">
            Back to sign in
          </Link>
        </div>
      </AuthCard>
    );
  }

  return (
    <AuthCard title="Forgot your password?" description="Enter your email and we'll send you a link to reset it.">
      <form
        onSubmit={(e) => {
          e.preventDefault();
          send.mutate();
        }}
        className="space-y-4"
      >
        <div className="space-y-2">
          <Label htmlFor="email">Email</Label>
          <Input id="email" type="email" autoComplete="username" required value={email} onChange={(e) => setEmail(e.target.value)} />
        </div>
        {send.error && <p className="text-sm text-destructive">{errorMessage(send.error)}</p>}
        <Button type="submit" className="w-full" disabled={send.isPending}>
          {send.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
          Send reset link
        </Button>
        <Link to="/login" className="block text-center text-sm text-muted-foreground hover:underline">
          Back to sign in
        </Link>
      </form>
    </AuthCard>
  );
}
