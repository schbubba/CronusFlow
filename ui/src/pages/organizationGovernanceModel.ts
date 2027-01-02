import type {
  ApprovalAuthority,
  OrganizationalRole,
  Responsibility,
  ResponsibilityAssignment,
  RoleAssignment,
  RoleAuthority,
  RoleResponsibility,
  WorkforceAgent,
  WorkforceMember,
} from '../api/client';
import { memberName } from '../components/workforce/shared';

export const responsibilityCategories = [
  'operational',
  'managerial',
  'financial',
  'compliance',
  'people',
  'technical',
  'other',
];

export const responsibilityTargetKinds = [
  'org_role',
  'unit',
  'position',
  'human_member',
  'agent',
];

export type GovernanceArchiveTarget =
  | { kind: 'role'; role: OrganizationalRole }
  | { kind: 'responsibility'; responsibility: Responsibility }
  | { kind: 'authority'; authority: ApprovalAuthority };

type GovernanceUnit = { unitId: string; name: string; status: string };

export function createGovernanceLabels(input: {
  roles: OrganizationalRole[];
  responsibilities: Responsibility[];
  authorities: ApprovalAuthority[];
  units: GovernanceUnit[];
  members: WorkforceMember[];
  agents: WorkforceAgent[];
}) {
  const { roles, responsibilities, authorities, units, members, agents } =
    input;
  const authorityLabel = (authorityId: string) => {
    const authority = authorities.find(
      (item) => item.authorityId === authorityId,
    );
    return authority
      ? `${authority.authorityCode} — ${authority.title}`
      : authorityId;
  };
  const responsibilityLabel = (responsibilityId: string) => {
    const responsibility = responsibilities.find(
      (item) => item.responsibilityId === responsibilityId,
    );
    return responsibility
      ? `${responsibility.code} — ${responsibility.title}`
      : responsibilityId;
  };
  const roleLabel = (roleId: string) => {
    const role = roles.find((item) => item.orgRoleId === roleId);
    return role ? `${role.code} — ${role.name}` : roleId;
  };
  const unitLabel = (unitId: string) => {
    const unit = units.find((item) => item.unitId === unitId);
    return unit ? unit.name : unitId;
  };
  const holderLabel = (
    kind: string,
    humanMemberId: string | null,
    agentId: string | null,
  ) => {
    if (kind === 'human' || humanMemberId) {
      const member = members.find(
        (item) => item.memberId === humanMemberId,
      );
      return member
        ? memberName(member)
        : (humanMemberId ?? 'Unknown member');
    }
    const agent = agents.find((item) => item.agentId === agentId);
    return agent ? agent.displayName : (agentId ?? 'Unknown agent');
  };
  const responsibilityTargetLabel = (
    assignment: ResponsibilityAssignment,
  ) => {
    switch (assignment.targetKind) {
      case 'org_role':
        return assignment.orgRoleId
          ? roleLabel(assignment.orgRoleId)
          : 'Unknown role';
      case 'unit':
        return assignment.scopeUnitId
          ? unitLabel(assignment.scopeUnitId)
          : 'Unknown unit';
      case 'position':
        return assignment.positionId ?? 'Unknown position';
      case 'human_member':
        return assignment.humanMemberId
          ? holderLabel('human', assignment.humanMemberId, null)
          : 'Unknown member';
      case 'agent':
        return assignment.agentId
          ? holderLabel('agent', null, assignment.agentId)
          : 'Unknown agent';
      default:
        return assignment.targetKind;
    }
  };
  return {
    authorityLabel,
    responsibilityLabel,
    roleLabel,
    unitLabel,
    holderLabel,
    responsibilityTargetLabel,
  };
}

export function getAvailableAuthorities(
  authorities: ApprovalAuthority[],
  roleAuthorities: RoleAuthority[],
) {
  return authorities.filter(
    (authority) =>
      !roleAuthorities.some(
        (binding) => binding.authorityId === authority.authorityId,
      ),
  );
}

export function getAvailableResponsibilities(
  responsibilities: Responsibility[],
  roleResponsibilities: RoleResponsibility[],
) {
  return responsibilities.filter(
    (responsibility) =>
      !roleResponsibilities.some(
        (binding) =>
          binding.responsibilityId === responsibility.responsibilityId,
      ),
  );
}

export function getRoleHolderOptions(
  assignmentHolderKind: string,
  members: WorkforceMember[],
  agents: WorkforceAgent[],
) {
  return assignmentHolderKind === 'human'
    ? members.map((member) => ({
        id: member.memberId,
        label: memberName(member),
      }))
    : agents.map((agent) => ({
        id: agent.agentId,
        label: agent.displayName,
      }));
}

export function getSelectedRoleAssignments(
  selectedRole: OrganizationalRole | null,
  roleAssignments: RoleAssignment[],
) {
  return selectedRole
    ? roleAssignments.filter(
        (assignment) => assignment.orgRoleId === selectedRole.orgRoleId,
      )
    : [];
}

type Option = { id: string; label: string };

export function getResponsibilityTargetOptions(
  targetKind: string,
  roles: OrganizationalRole[],
  units: GovernanceUnit[],
  members: WorkforceMember[],
  agents: WorkforceAgent[],
): Option[] {
  return targetKind === 'org_role'
    ? roles.map((role) => ({
        id: role.orgRoleId,
        label: `${role.code} — ${role.name}`,
      }))
    : targetKind === 'unit'
      ? units.map((unit) => ({ id: unit.unitId, label: unit.name }))
      : targetKind === 'human_member'
        ? members.map((member) => ({
            id: member.memberId,
            label: memberName(member),
          }))
        : targetKind === 'agent'
          ? agents.map((agent) => ({
              id: agent.agentId,
              label: agent.displayName,
            }))
          : [];
}
