import { useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { AuthCard } from '@/components/AuthCard';
import { ResendForm } from '@/pages/ConfirmEmail';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Switch } from '@/components/ui/switch';
import { Button } from '@/components/ui/button';
import { Loader2 } from 'lucide-react';
import { api } from '@/api/client';
import axios from 'axios';

export function Login() {
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const [email, setEmail] = useState(searchParams.get('email') ?? '');
  const [password, setPassword] = useState('');
  const [rememberMe, setRememberMe] = useState(false);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // Right password, but the email address was never confirmed.
  const [needsConfirmation, setNeedsConfirmation] = useState(false);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setIsSubmitting(true);
    setError(null);
    setNeedsConfirmation(false);

    try {
      await api.login(email, password, rememberMe);
      const returnUrl = searchParams.get('returnUrl');
      navigate(returnUrl && returnUrl.startsWith('/') ? returnUrl : '/dashboard', { replace: true });
    } catch (err) {
      if (axios.isAxiosError(err) && err.response?.data?.error) {
        setError(err.response.data.error);
        setNeedsConfirmation(!!err.response.data.needsConfirmation);
      } else {
        setError('Something went wrong. Please try again.');
      }
    } finally {
      setIsSubmitting(false);
    }
  };

  return (
    <AuthCard title="Sign in" description="Sign in to access the Envirocam dashboard">
      <form onSubmit={handleSubmit} className="space-y-4">
        <div className="space-y-2">
          <Label htmlFor="email">Email</Label>
          <Input
            id="email"
            type="email"
            autoComplete="username"
            required
            value={email}
            onChange={(e) => setEmail(e.target.value)}
          />
        </div>
        <div className="space-y-2">
          <Label htmlFor="password">Password</Label>
          <Input
            id="password"
            type="password"
            autoComplete="current-password"
            required
            value={password}
            onChange={(e) => setPassword(e.target.value)}
          />
        </div>
        <div className="flex items-center justify-between">
          <Label htmlFor="rememberMe">Remember me</Label>
          <Switch id="rememberMe" checked={rememberMe} onCheckedChange={setRememberMe} />
        </div>

        {error && <p className="text-sm text-destructive">{error}</p>}

        <Button type="submit" className="w-full" disabled={isSubmitting}>
          {isSubmitting && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
          Sign in
        </Button>
        <p className="text-center text-sm">
          <Link to={`/forgot-password?email=${encodeURIComponent(email.trim())}`} className="text-muted-foreground hover:underline">
            Forgot your password?
          </Link>
        </p>
      </form>
      {needsConfirmation && (
        <div className="mt-6 border-t pt-4">
          <ResendForm key={email} initialEmail={email.trim()} />
        </div>
      )}
    </AuthCard>
  );
}
