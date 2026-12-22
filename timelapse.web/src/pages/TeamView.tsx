import { useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { format, formatDistanceToNow } from 'date-fns';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Loader2, Mail, Pencil, RefreshCw, UserMinus, X } from 'lucide-react';
import { selectClass } from '@/lib/siteUi';
import { DeviceClaimCard } from '@/components/DeviceClaimCard';
import { ExternalFeedsCard } from '@/components/ExternalFeedsCard';
import { TeamStorageCard } from '@/components/TeamStorageCard';
import { ROLE_DESCRIPTIONS, ROLES_LOW_TO_HIGH } from '@/lib/teamRoles';
import type { TeamDetail, TeamRole } from '@/types';

// One team: its people and invitations. What you can change depends on your role - the API
// decides; the page only offers what it says is allowed.
export function TeamView() {
  const { teamId } = useParams<{ teamId: string }>();
  const id = Number(teamId);
  const { data: team, isLoading, error } = useQuery({
    queryKey: ['team', id],
    queryFn: () => api.getTeam(id),
    enabled: !!teamId,
  });

  if (isLoading) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <Loader2 className="h-8 w-8 animate-spin text-primary" />
      </div>
    );
  }
  if (error || !team) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <div className="text-center">
          <h2 className="text-2xl font-bold text-destructive mb-2">Error Loading Team</h2>
          <p className="text-muted-foreground">{errorMessage(error)}</p>
        </div>
      </div>
    );
  }

  return (
    <div className="container mx-auto py-8 px-4 max-w-4xl space-y-6">
      <TeamHeader team={team} />
      {team.canAddCameras && (
        <DeviceClaimCard
          teamId={team.id}
          description="A new camera, or one this team already owns, joins the team in maintenance. To put it straight onto a site, get the code from that site's page instead."
        />
      )}
      <ExternalFeedsCard teamId={team.id} canAdd={team.canAddCameras} />
      {team.canManageStorage && <TeamStorageCard teamId={team.id} />}
      {team.canManageMembers && <InviteForm team={team} />}
      <Members team={team} />
      {team.canManageMembers && team.invites.length > 0 && <Invites team={team} />}
      <Card>
        <CardHeader>
          <CardTitle>Roles</CardTitle>
        </CardHeader>
        <CardContent>
          <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-1 text-sm">
            {ROLES_LOW_TO_HIGH.map((r) => (
              <div key={r} className="contents">
                <dt className="font-medium">{r}</dt>
                <dd className="text-muted-foreground">{ROLE_DESCRIPTIONS[r]}</dd>
              </div>
            ))}
          </dl>
        </CardContent>
      </Card>
    </div>
  );
}

function useTeamInvalidation(id: number) {
  const queryClient = useQueryClient();
  return () => {
    queryClient.invalidateQueries({ queryKey: ['team', id] });
    queryClient.invalidateQueries({ queryKey: ['teams'] });
    queryClient.invalidateQueries({ queryKey: ['auth', 'me'] });
  };
}

function TeamHeader({ team }: { team: TeamDetail }) {
  const invalidate = useTeamInvalidation(team.id);
  const [editing, setEditing] = useState(false);
  const [name, setName] = useState(team.name);
  const [archived, setArchived] = useState(team.archived);
  const save = useMutation({
    mutationFn: () => api.updateTeam(team.id, name.trim(), archived),
    onSuccess: () => {
      invalidate();
      setEditing(false);
    },
  });

  if (editing) {
    return (
      <Card>
        <CardHeader>
          <CardTitle>Team settings</CardTitle>
        </CardHeader>
        <CardContent>
          <form
            className="space-y-4"
            onSubmit={(e) => {
              e.preventDefault();
              if (name.trim()) save.mutate();
            }}
          >
            <div className="space-y-2 max-w-sm">
              <Label htmlFor="team-name">Name</Label>
              <Input id="team-name" value={name} onChange={(e) => setName(e.target.value)} />
            </div>
            <label className="flex items-center gap-2 text-sm">
              <input type="checkbox" checked={archived} onChange={(e) => setArchived(e.target.checked)} />
              Archived - members lose access to the team's sites and cameras until it's restored
            </label>
            {save.isError && <p className="text-sm text-destructive">{errorMessage(save.error)}</p>}
            <div className="flex gap-2">
              <Button type="submit" disabled={!name.trim() || save.isPending}>
                {save.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
                Save
              </Button>
              <Button type="button" variant="outline" onClick={() => setEditing(false)}>
                Cancel
              </Button>
            </div>
          </form>
        </CardContent>
      </Card>
    );
  }

  return (
    <div className="flex flex-wrap items-start justify-between gap-4">
      <div>
        <h1 className="text-4xl font-bold mb-2 flex items-center gap-3">
          {team.name}
          {team.archived && <Badge variant="outline">Archived</Badge>}
        </h1>
        <p className="text-muted-foreground">
          {team.myRole ? <>You're {team.myRole === 'Admin' || team.myRole === 'Owner' ? 'an' : 'a'} {team.myRole.toLowerCase()}</> : 'Venari staff'}
          {' · '}
          {team.siteCount} {team.siteCount === 1 ? 'site' : 'sites'} · {team.deviceCount} {team.deviceCount === 1 ? 'camera' : 'cameras'}
        </p>
      </div>
      {team.canRename && (
        <Button variant="outline" onClick={() => setEditing(true)}>
          <Pencil className="h-4 w-4 mr-2" />
          Team settings
        </Button>
      )}
    </div>
  );
}

function RoleSelect({ value, roles, onChange, id }: { value: TeamRole; roles: TeamRole[]; onChange: (r: TeamRole) => void; id?: string }) {
  return (
    <select id={id} className={selectClass} value={value} onChange={(e) => onChange(e.target.value as TeamRole)}>
      {roles.map((r) => (
        <option key={r} value={r}>
          {r}
        </option>
      ))}
    </select>
  );
}

function InviteForm({ team }: { team: TeamDetail }) {
  const invalidate = useTeamInvalidation(team.id);
  const roles = team.assignableRoles;
  const [email, setEmail] = useState('');
  const [role, setRole] = useState<TeamRole>(roles.includes('Member') ? 'Member' : roles[0]);
  const [result, setResult] = useState<string | null>(null);

  const invite = useMutation({
    mutationFn: () => api.inviteToTeam(team.id, email.trim(), role),
    onSuccess: (r) => {
      const who = email.trim();
      setResult(
        r.added
          ? `${who} already had an account and is now in the team${r.emailSent ? " - we've emailed to let them know." : ' (the notification email failed to send).'}`
          : r.emailSent
            ? `Invitation emailed to ${who}. The link expires in 14 days.`
            : `Invitation created for ${who}, but the email failed to send - try "Resend" below in a while.`
      );
      setEmail('');
      invalidate();
    },
    onError: () => setResult(null),
  });

  return (
    <Card>
      <CardHeader>
        <CardTitle>Invite someone</CardTitle>
        <CardDescription>
          They'll get an email with a link to set a password. Anyone who already has an EnviroEyes account is added straight
          away.
        </CardDescription>
      </CardHeader>
      <CardContent>
        <form
          className="grid grid-cols-1 md:grid-cols-[1fr_12rem_auto] gap-3 items-end"
          onSubmit={(e) => {
            e.preventDefault();
            if (email.trim()) invite.mutate();
          }}
        >
          <div className="space-y-2">
            <Label htmlFor="invite-email">Email</Label>
            <Input id="invite-email" type="email" value={email} onChange={(e) => setEmail(e.target.value)} placeholder="name@example.com" />
          </div>
          <div className="space-y-2">
            <Label htmlFor="invite-role">Role</Label>
            <RoleSelect id="invite-role" value={role} roles={roles} onChange={setRole} />
          </div>
          <Button type="submit" disabled={!email.trim() || invite.isPending}>
            {invite.isPending ? <Loader2 className="h-4 w-4 mr-2 animate-spin" /> : <Mail className="h-4 w-4 mr-2" />}
            Invite
          </Button>
        </form>
        <p className="text-xs text-muted-foreground mt-2">{ROLE_DESCRIPTIONS[role]}</p>
        {invite.isError && <p className="text-sm text-destructive mt-2">{errorMessage(invite.error)}</p>}
        {result && <p className="text-sm text-green-700 mt-2">{result}</p>}
      </CardContent>
    </Card>
  );
}

function Members({ team }: { team: TeamDetail }) {
  const invalidate = useTeamInvalidation(team.id);
  const navigate = useNavigate();
  const [error, setError] = useState<string | null>(null);

  const changeRole = useMutation({
    mutationFn: ({ userId, role }: { userId: string; role: TeamRole }) => api.changeMemberRole(team.id, userId, role),
    onSuccess: () => {
      setError(null);
      invalidate();
    },
    onError: (e) => setError(errorMessage(e)),
  });
  const remove = useMutation({
    mutationFn: ({ userId }: { userId: string; self: boolean }) => api.removeMember(team.id, userId),
    onSuccess: (_, { self }) => {
      setError(null);
      invalidate();
      if (self) navigate('/teams');
    },
    onError: (e) => setError(errorMessage(e)),
  });

  return (
    <Card>
      <CardHeader>
        <CardTitle>People</CardTitle>
      </CardHeader>
      <CardContent>
        {error && <p className="text-sm text-destructive mb-3">{error}</p>}
        <div className="overflow-x-auto">
          <table className="w-full text-sm">
            <thead>
              <tr className="text-left text-muted-foreground border-b">
                <th className="py-2 pr-4 font-medium">Email</th>
                <th className="py-2 pr-4 font-medium w-44">Role</th>
                <th className="py-2 pr-4 font-medium">Joined</th>
                <th className="py-2" />
              </tr>
            </thead>
            <tbody>
              {team.members.map((m) => {
                // Roles this member could be moved between: theirs plus whatever I may hand out.
                const roles = ROLES_LOW_TO_HIGH.filter((r) => r === m.role || team.assignableRoles.includes(r));
                return (
                  <tr key={m.userId} className="border-b last:border-0">
                    <td className="py-2 pr-4">
                      {m.email}
                      {m.isMe && <span className="text-muted-foreground"> (you)</span>}
                    </td>
                    <td className="py-2 pr-4">
                      {m.canManage ? (
                        <RoleSelect value={m.role} roles={roles} onChange={(role) => changeRole.mutate({ userId: m.userId, role })} />
                      ) : (
                        m.role
                      )}
                    </td>
                    <td className="py-2 pr-4 whitespace-nowrap text-muted-foreground">{format(new Date(m.createdAt), 'PP')}</td>
                    <td className="py-2 text-right whitespace-nowrap">
                      {m.isMe ? (
                        <Button
                          variant="ghost"
                          size="sm"
                          onClick={() =>
                            window.confirm(`Leave ${team.name}? You'll lose access to its sites and cameras.`) &&
                            remove.mutate({ userId: m.userId, self: true })
                          }
                        >
                          Leave team
                        </Button>
                      ) : (
                        m.canManage && (
                          <Button
                            variant="ghost"
                            size="icon"
                            aria-label={`Remove ${m.email}`}
                            onClick={() =>
                              window.confirm(`Remove ${m.email} from ${team.name}?`) && remove.mutate({ userId: m.userId, self: false })
                            }
                          >
                            <UserMinus className="h-4 w-4" />
                          </Button>
                        )
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
        {team.members.length === 0 && <p className="text-sm text-muted-foreground">Nobody yet - invite the team's first owner above.</p>}
      </CardContent>
    </Card>
  );
}

function Invites({ team }: { team: TeamDetail }) {
  const invalidate = useTeamInvalidation(team.id);
  const [message, setMessage] = useState<{ text: string; error: boolean } | null>(null);

  const resend = useMutation({
    mutationFn: ({ id }: { id: number; email: string }) => api.resendInvite(id),
    onSuccess: (r, { email }) => {
      setMessage(r.emailSent ? { text: `Sent a new link to ${email}.`, error: false } : { text: `The email to ${email} failed to send.`, error: true });
      invalidate();
    },
    onError: (e) => setMessage({ text: errorMessage(e), error: true }),
  });
  const revoke = useMutation({
    mutationFn: (inviteId: number) => api.revokeInvite(inviteId),
    onSuccess: () => {
      setMessage(null);
      invalidate();
    },
    onError: (e) => setMessage({ text: errorMessage(e), error: true }),
  });

  return (
    <Card>
      <CardHeader>
        <CardTitle>Invitations</CardTitle>
        <CardDescription>Waiting for these people to accept.</CardDescription>
      </CardHeader>
      <CardContent>
        {message && <p className={`text-sm mb-3 ${message.error ? 'text-destructive' : 'text-green-700'}`}>{message.text}</p>}
        <table className="w-full text-sm">
          <tbody>
            {team.invites.map((i) => (
              <tr key={i.id} className="border-b last:border-0">
                <td className="py-2 pr-4">{i.email}</td>
                <td className="py-2 pr-4">{i.role}</td>
                <td className="py-2 pr-4 text-muted-foreground whitespace-nowrap">
                  {i.expired ? (
                    <span className="text-amber-700">Expired</span>
                  ) : (
                    <>Sent {formatDistanceToNow(new Date(i.createdAt), { addSuffix: true })}</>
                  )}
                </td>
                <td className="py-2 text-right whitespace-nowrap">
                  {i.canManage && (
                    <>
                      <Button variant="ghost" size="sm" disabled={resend.isPending} onClick={() => resend.mutate({ id: i.id, email: i.email })}>
                        <RefreshCw className="h-4 w-4 mr-1" />
                        Resend
                      </Button>
                      <Button
                        variant="ghost"
                        size="icon"
                        aria-label={`Cancel invitation for ${i.email}`}
                        onClick={() => window.confirm(`Cancel the invitation for ${i.email}?`) && revoke.mutate(i.id)}
                      >
                        <X className="h-4 w-4" />
                      </Button>
                    </>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </CardContent>
    </Card>
  );
}
