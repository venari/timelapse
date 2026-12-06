import { useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Camera, Loader2 } from 'lucide-react';
import { ROLE_DESCRIPTIONS } from '@/lib/teamRoles';

// The page an invitation email links to (no login needed - the link is the credential). New
// people choose a password and are signed in; people who already have an account just join, then
// sign in as usual.
export function AcceptInvite() {
  const { token = '' } = useParams<{ token: string }>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');

  const { data: invite, isLoading, error } = useQuery({
    queryKey: ['invite', token],
    queryFn: () => api.getInvite(token),
    retry: false,
  });

  const accept = useMutation({
    mutationFn: () => api.acceptInvite(token, invite?.hasAccount ? null : password),
    onSuccess: (r) => {
      if (r.signedIn) {
        // A different session may have been cached (e.g. someone else signed in on this browser).
        queryClient.clear();
        navigate('/dashboard', { replace: true });
      }
    },
  });

  const mismatch = confirm !== '' && password !== confirm;

  return (
    <div className="min-h-screen flex items-center justify-center bg-background px-4">
      <Card className="w-full max-w-md">
        <CardHeader className="items-center text-center space-y-2">
          <Camera className="h-8 w-8" />
          <CardTitle>{invite ? `Join ${invite.teamName}` : 'Team invitation'}</CardTitle>
          {invite && (
            <CardDescription>
              You've been invited to EnviroEyes as {invite.role === 'Admin' || invite.role === 'Owner' ? 'an' : 'a'}{' '}
              {invite.role.toLowerCase()} - you'll be able to {ROLE_DESCRIPTIONS[invite.role].replace(/^./, (c) => c.toLowerCase())}.
            </CardDescription>
          )}
        </CardHeader>
        <CardContent>
          {isLoading && (
            <div className="flex justify-center py-6">
              <Loader2 className="h-6 w-6 animate-spin" />
            </div>
          )}

          {error && (
            <div className="text-center space-y-3">
              <p className="text-destructive">{errorMessage(error)}</p>
              <p className="text-sm text-muted-foreground">Ask whoever invited you to send a new invitation.</p>
              <Link to="/login" className="text-sm text-primary hover:underline">
                Go to sign in
              </Link>
            </div>
          )}

          {invite && accept.isSuccess && !accept.data.signedIn && (
            <div className="text-center space-y-3">
              <p>You're now in {accept.data.teamName}.</p>
              <Button asChild>
                <Link to={`/login?returnUrl=${encodeURIComponent(`/team/${accept.data.teamId}`)}`}>Sign in</Link>
              </Button>
            </div>
          )}

          {invite && !accept.isSuccess && (
            <form
              className="space-y-4"
              onSubmit={(e) => {
                e.preventDefault();
                if (invite.hasAccount || (password && !mismatch)) accept.mutate();
              }}
            >
              <div className="space-y-2">
                <Label>Email</Label>
                <Input value={invite.email} disabled />
              </div>
              {invite.hasAccount ? (
                <p className="text-sm text-muted-foreground">
                  You already have an account with this email. Accept to join the team, then sign in with your usual password.
                </p>
              ) : (
                <>
                  <div className="space-y-2">
                    <Label htmlFor="password">Choose a password</Label>
                    <Input
                      id="password"
                      type="password"
                      autoComplete="new-password"
                      value={password}
                      onChange={(e) => setPassword(e.target.value)}
                    />
                    <p className="text-xs text-muted-foreground">
                      At least 6 characters, with upper and lower case letters, a number and a symbol.
                    </p>
                  </div>
                  <div className="space-y-2">
                    <Label htmlFor="confirm">Confirm password</Label>
                    <Input
                      id="confirm"
                      type="password"
                      autoComplete="new-password"
                      value={confirm}
                      onChange={(e) => setConfirm(e.target.value)}
                    />
                    {mismatch && <p className="text-xs text-destructive">The passwords don't match.</p>}
                  </div>
                </>
              )}
              {accept.isError && <p className="text-sm text-destructive">{errorMessage(accept.error)}</p>}
              <Button
                type="submit"
                className="w-full"
                disabled={accept.isPending || (!invite.hasAccount && (!password || mismatch))}
              >
                {accept.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
                {invite.hasAccount ? 'Join the team' : 'Create account and join'}
              </Button>
            </form>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
