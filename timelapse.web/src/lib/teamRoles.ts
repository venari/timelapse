import type { TeamRole } from '@/types';

// What each role can do - shown wherever a role is picked. Mirrors TeamRole in timelapse.core.
export const ROLE_DESCRIPTIONS: Record<TeamRole, string> = {
  Viewer: 'See the sites, images and events',
  Member: 'See the sites, images and events, and record events',
  Admin: 'Everything a member can, plus manage sites, cameras, viewers and members',
  Owner: 'Everything, including managing admins and owners and the team settings',
};

export const ROLES_LOW_TO_HIGH: TeamRole[] = ['Viewer', 'Member', 'Admin', 'Owner'];
