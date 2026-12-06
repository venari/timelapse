import type { CurrentUser, TeamRole } from '@/types';

const ORDER: TeamRole[] = ['Viewer', 'Member', 'Admin', 'Owner'];

// UI-side mirror of AccessService - only decides what to offer; the API re-checks everything.
export function hasRole(user: CurrentUser | null | undefined, teamId: number, atLeast: TeamRole): boolean {
  if (!user) return false;
  if (user.isStaff) return true;
  const team = user.teams.find((t) => t.id === teamId);
  return !!team && ORDER.indexOf(team.role) >= ORDER.indexOf(atLeast);
}

// Teams the user can create sites in (Admin+), or every team for staff (needs the team list).
export function manageableTeamIds(user: CurrentUser | null | undefined): number[] {
  if (!user) return [];
  return user.teams.filter((t) => ORDER.indexOf(t.role) >= ORDER.indexOf('Admin')).map((t) => t.id);
}
