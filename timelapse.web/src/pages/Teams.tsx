import { useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Loader2, Plus, Users } from 'lucide-react';

// The user's teams (staff: every team). Staff can create teams here.
export function Teams() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [creating, setCreating] = useState(false);
  const [name, setName] = useState('');
  const [showArchived, setShowArchived] = useState(false);

  const { data: user } = useQuery({ queryKey: ['auth', 'me'], queryFn: api.getCurrentUser });
  const { data: teams, isLoading, error } = useQuery({
    queryKey: ['teams', showArchived],
    queryFn: () => api.getTeams(showArchived),
  });

  const create = useMutation({
    mutationFn: () => api.createTeam(name.trim()),
    onSuccess: (team) => {
      queryClient.invalidateQueries({ queryKey: ['teams'] });
      navigate(`/team/${team.id}`);
    },
  });

  if (isLoading) {
    return (
      <div className="flex items-center justify-center min-h-[400px]">
        <Loader2 className="h-8 w-8 animate-spin text-primary" />
      </div>
    );
  }

  return (
    <div className="container mx-auto py-8 px-4 max-w-4xl">
      <div className="mb-8 flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="text-4xl font-bold mb-2">Teams</h1>
          <p className="text-muted-foreground">
            {user?.isStaff ? 'Every team - as Venari staff you can manage all of them.' : 'The teams you belong to and the people in them.'}
          </p>
        </div>
        {user?.isStaff && (
          <div className="flex items-center gap-3">
            <label className="flex items-center gap-2 text-sm text-muted-foreground">
              <input type="checkbox" checked={showArchived} onChange={(e) => setShowArchived(e.target.checked)} />
              Show archived
            </label>
            {!creating && (
              <Button onClick={() => setCreating(true)}>
                <Plus className="h-4 w-4 mr-2" />
                New team
              </Button>
            )}
          </div>
        )}
      </div>

      {creating && (
        <Card className="mb-6">
          <CardHeader>
            <CardTitle>New team</CardTitle>
            <CardDescription>Then invite its first owner from the team page.</CardDescription>
          </CardHeader>
          <CardContent>
            <form
              className="flex flex-wrap gap-2"
              onSubmit={(e) => {
                e.preventDefault();
                if (name.trim()) create.mutate();
              }}
            >
              <Input className="max-w-sm" value={name} onChange={(e) => setName(e.target.value)} placeholder="e.g. Auckland Transport" />
              <Button type="submit" disabled={!name.trim() || create.isPending}>
                {create.isPending && <Loader2 className="h-4 w-4 mr-2 animate-spin" />}
                Create
              </Button>
              <Button type="button" variant="outline" onClick={() => setCreating(false)}>
                Cancel
              </Button>
            </form>
            {create.isError && <p className="text-sm text-destructive mt-2">{errorMessage(create.error)}</p>}
          </CardContent>
        </Card>
      )}

      {error && <p className="text-destructive">{errorMessage(error)}</p>}
      {teams && teams.length === 0 && (
        <p className="text-muted-foreground text-center py-12">You're not in a team yet - ask whoever set up your account to add you.</p>
      )}
      <div className="space-y-3">
        {teams?.map((team) => (
          <Link key={team.id} to={`/team/${team.id}`} className="block">
            <Card className="hover:shadow-md transition-shadow">
              <CardContent className="flex flex-wrap items-center justify-between gap-4 py-4">
                <div className="flex items-center gap-3">
                  <Users className="h-5 w-5 text-muted-foreground" />
                  <div>
                    <p className="font-semibold text-lg">{team.name}</p>
                    <p className="text-sm text-muted-foreground">
                      {team.memberCount} {team.memberCount === 1 ? 'person' : 'people'} · {team.siteCount}{' '}
                      {team.siteCount === 1 ? 'site' : 'sites'} · {team.deviceCount} {team.deviceCount === 1 ? 'camera' : 'cameras'}
                    </p>
                  </div>
                </div>
                <div className="flex gap-2">
                  {team.archived && <Badge variant="outline">Archived</Badge>}
                  {team.myRole && <Badge variant="secondary">{team.myRole}</Badge>}
                </div>
              </CardContent>
            </Card>
          </Link>
        ))}
      </div>
    </div>
  );
}
