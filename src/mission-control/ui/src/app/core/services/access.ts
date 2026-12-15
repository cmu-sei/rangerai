import { Me, MembershipRole, Permission, ScenarioType } from '../models/builder.model';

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

/** Owners, and Administrators, rename, archive, hand over decisions, update the scenario type and manage members. */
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

/**
 * Reads the scenario as a participant: the API gives them what participants read and nothing else. It is anyone who is
 * neither one of its designers (canEdit) nor someone who may execute it (canDeploy), which is the API's own rule for
 * who is given what the checks found: in practice a Participant member who is no Range Operator or Administrator.
 * Nobody is taken for one before it is known who they are.
 */
export function readsAsParticipant(me: Me | null | undefined, role: MembershipRole | null | undefined): boolean {
  return !!me && !canEdit(me, role) && !canDeploy(me, role);
}

/** A question or draft participants read: one with no visibility, or "participant". */
export function forParticipants(item: { visibility?: string | null }): boolean {
  return !item.visibility || item.visibility === 'participant';
}

/** A scenario type as a participant reads it: the questions and drafts they may see, and no stage left with nothing. */
export function participantType(scenarioType: ScenarioType): ScenarioType {
  return {
    ...scenarioType,
    stages: scenarioType.stages.map(s => ({ ...s, questions: s.questions.filter(forParticipants) })).filter(s => s.questions.length),
    drafts: scenarioType.drafts.filter(forParticipants)
  };
}

function hasRole(me: Me | null | undefined, role: string): boolean {
  if (!me) return false;
  // An older API has no roles: its admins are its Administrators.
  return me.roles ? me.roles.includes(role) : role === 'Administrator' && me.admin;
}
