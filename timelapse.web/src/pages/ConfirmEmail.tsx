import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Loader2 } from 'lucide-react';
import { api, errorMessage } from '@/api/client';
import { AuthCard } from '@/components/AuthCard';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';

// Confirming happens as soon as the page opens. useQuery rather than an effect, so React's
// double mount in development doesn't post the one-off token twice.
function useConfirmOnOpen<T>(key: unknown[], enabled: boolean, confirm: () => Promise<T>) {
  return useQuery({ queryKey: key, queryFn: confirm, enabled, retry: false, staleTime: Infinity, gcTime: Infinity });
}

// /confirm-email?userId=...&code=... from the confirmation email. Without a code (e.g. the old
// "resend confirmation" page's address) it offers to send a new email.
export function ConfirmEmail() {
  const [searchParams] = useSearchParams();
  const userId = searchParams.get('userId') ?? '';
  const code = searchParams.get('code') ?? '';
  const hasLink = userId !== '' && code !== '';
  const confirm = useConfirmOnOpen(['confirm-email', userId, code], hasLink, () => api.confirmEmail(userId, code));

  if (!hasLink) return <ResendConfirmation />;

  if (confirm.isPending) {
    return (
      <AuthCard title="Confirming your email">
        <div className="flex justify-center py-4">
          <Loader2 className="h-6 w-6 animate-spin" />
        </div>
      </AuthCard>
    );
  }

  if (confirm.error) {
    return (
      <AuthCard title="Couldn't confirm your email">
        <p className="text-sm text-destructive mb-4">{errorMessage(confirm.error)}</p>
        <ResendForm />
      </AuthCard>
    );
  }

  return (
    <AuthCard title="Email confirmed">
      <div className="space-y-4 text-sm">
        <p>Thanks - you can now sign in.</p>
        <Button asChild className="w-full">
          <Link to={`/login?email=${encodeURIComponent(confirm.data.email)}`}>Sign in</Link>
        </Button>
      </div>
    </AuthCard>
  );
}

function ResendConfirmation() {
  return (
    <AuthCard title="Confirm your email" description="We'll send you a new confirmation link.">
      <ResendForm />
    </AuthCard>
  );
}

export function ResendForm({ initialEmail = '' }: { initialEmail?: string }) {
  const [email, setEmail] = useState(initialEmail);
  const resend = useMutation({ mutationFn: () => api.resendConfirmation(email.trim()) });

  if (resend.isSuccess) {
    return (
      <p className="text-sm">
        If <b>{email.trim()}</b> has an account that still needs confirming, we've sent it a new link. It may take a few
        minutes to arrive.
      </p>
    );
  }

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault();
        resend.mutate();
      }}
      className="space-y-4"
    >
      <div className="space-y-2">
        <Label htmlFor="resend-email">Email</Label>
        <Input id="resend-email" type="email" autoComplete="username" required value={email} onChange={(e) => setEmail(e.target.value)} />
      </div>
      {resend.error && <p className="text-sm text-destructive">{errorMessage(resend.error)}</p>}
      <Button type="submit" className="w-full" disabled={resend.isPending}>
        {resend.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
        Send confirmation link
      </Button>
    </form>
  );
}

// /confirm-email-change?userId=...&email=...&code=... from the email sent to a new address.
export function ConfirmEmailChange() {
  const [searchParams] = useSearchParams();
  const queryClient = useQueryClient();
  const userId = searchParams.get('userId') ?? '';
  const email = searchParams.get('email') ?? '';
  const code = searchParams.get('code') ?? '';
  const hasLink = userId !== '' && email !== '' && code !== '';
  const confirm = useConfirmOnOpen(['confirm-email-change', userId, email, code], hasLink, async () => {
    const result = await api.confirmEmailChange(userId, email, code);
    // The signed-in name shown in the header has changed.
    await queryClient.invalidateQueries({ queryKey: ['auth', 'me'] });
    return result;
  });

  if (!hasLink || confirm.error) {
    return (
      <AuthCard title="Couldn't change your email">
        <div className="space-y-4 text-sm">
          <p className="text-destructive">{confirm.error ? errorMessage(confirm.error) : 'This link is incomplete.'}</p>
          <p>You can ask for a new link from your account page.</p>
          <Link to="/account" className="block text-center text-muted-foreground hover:underline">
            Go to your account
          </Link>
        </div>
      </AuthCard>
    );
  }

  if (confirm.isPending) {
    return (
      <AuthCard title="Changing your email">
        <div className="flex justify-center py-4">
          <Loader2 className="h-6 w-6 animate-spin" />
        </div>
      </AuthCard>
    );
  }

  return (
    <AuthCard title="Email changed">
      <div className="space-y-4 text-sm">
        <p>
          You now sign in as <b>{confirm.data.email}</b>.
        </p>
        <Button asChild className="w-full">
          <Link to="/dashboard">Continue</Link>
        </Button>
      </div>
    </AuthCard>
  );
}
