import { Me, MembershipRole, Permission } from '../models/builder.model';

/**
 * What the person may do, from /api/me and their membership of a scenario. It only decides what the UI shows: the API
 * decides everything, and refuses what this lets through by mistake.
 */
export function can(me: Me | null | undefined, permission: Permission): boolean {
  if (!me) return false;
  // An older API says only whether the person is an admin.
  if (!me.permissions) return permission === 'Administer' && me.admin;
  return me.permissions.includes(permission);
}

/** Owners, and Administrators, rename, archive, hand over decisions, update the scenario type, publish and manage members. */
export function canOwn(me: Me | null | undefined, role: MembershipRole | null | undefined): boolean {
  return role === 'Owner' || hasRole(me, 'Administrator');
}

/** Owners and Editors (and Administrators) change the scenario: answers, drafts, context, proposals, topology. */
export function canEdit(me: Me | null | undefined, role: MembershipRole | null | undefined): boolean {
  return role === 'Owner' || role === 'Editor' || hasRole(me, 'Administrator');
}

/** Owners and Deployers deploy the scenario's range; so does a Range Operator (or Administrator), on any scenario. */
export function canDeploy(me: Me | null | undefined, role: MembershipRole | null | undefined): boolean {
  return role === 'Owner' || role === 'Deployer' || can(me, 'DeployAny');
}

function hasRole(me: Me | null | undefined, role: string): boolean {
  if (!me) return false;
  // An older API has no roles: its admins are its Administrators.
  return me.roles ? me.roles.includes(role) : role === 'Administrator' && me.admin;
}
