import type {
  Dispatch,
  FormEvent,
  MutableRefObject,
  SetStateAction,
} from 'react';
import {
  api,
  type ApprovalAuthority,
  type OrganizationalRole,
  type Responsibility,
  type ResponsibilityAssignment,
  type RoleAssignment,
  type RoleAuthority,
  type RoleResponsibility,
} from '../api/client';
import { todayDate } from '../components/workforce/shared';
import type { GovernanceArchiveTarget } from './organizationGovernanceModel';

type Setter<T> = Dispatch<SetStateAction<T>>;

export interface OrganizationGovernanceActionDeps {
  organizationId: string;
  alive: MutableRefObject<boolean>;
  runAction: (
    action: () => Promise<void>,
    successNotice: string,
  ) => Promise<boolean>;
  loadAll: () => Promise<void>;
  selectedRole: OrganizationalRole | null;
  setSelectedRoleId: Setter<string | null>;
  roleAuthorities: RoleAuthority[];
  setRoleAuthorities: Setter<RoleAuthority[]>;
  roleResponsibilities: RoleResponsibility[];
  setRoleResponsibilities: Setter<RoleResponsibility[]>;
  attachAuthorityId: string;
  setAttachAuthorityId: Setter<string>;
  attachResponsibilityId: string;
  setAttachResponsibilityId: Setter<string>;
  roleCode: string;
  setRoleCode: Setter<string>;
  roleName: string;
  setRoleName: Setter<string>;
  roleDescription: string;
  setRoleDescription: Setter<string>;
  roleScopeKind: string;
  setRoleScopeKind: Setter<string>;
  responsibilityCode: string;
  setResponsibilityCode: Setter<string>;
  responsibilityTitle: string;
  setResponsibilityTitle: Setter<string>;
  responsibilityCategory: string;
  setResponsibilityCategory: Setter<string>;
  responsibilityDescription: string;
  setResponsibilityDescription: Setter<string>;
  authorityCode: string;
  setAuthorityCode: Setter<string>;
  authorityTitle: string;
  setAuthorityTitle: Setter<string>;
  authorityActionScope: string;
  setAuthorityActionScope: Setter<string>;
  authorityDescription: string;
  setAuthorityDescription: Setter<string>;
  authorityRequiresHuman: string;
  setAuthorityRequiresHuman: Setter<string>;
  authorityIncludeAncestors: string;
  setAuthorityIncludeAncestors: Setter<string>;
  assignmentHolderKind: string;
  setAssignmentHolderKind: Setter<string>;
  assignmentHolderId: string;
  setAssignmentHolderId: Setter<string>;
  assignmentScopeKind: string;
  setAssignmentScopeKind: Setter<string>;
  assignmentUnitId: string;
  setAssignmentUnitId: Setter<string>;
  assignmentEffectiveFrom: string;
  setAssignmentEffectiveFrom: Setter<string>;
  assignmentNotes: string;
  setAssignmentNotes: Setter<string>;
  respAssignmentResponsibilityId: string;
  setRespAssignmentResponsibilityId: Setter<string>;
  respAssignmentTargetKind: string;
  setRespAssignmentTargetKind: Setter<string>;
  respAssignmentTargetId: string;
  setRespAssignmentTargetId: Setter<string>;
  respAssignmentEffectiveFrom: string;
  setRespAssignmentEffectiveFrom: Setter<string>;
  archiveTarget: GovernanceArchiveTarget | null;
  setArchiveTarget: Setter<GovernanceArchiveTarget | null>;
}

export function createGovernanceActions(
  deps: OrganizationGovernanceActionDeps,
) {
  const {
    organizationId,
    alive,
    runAction,
    loadAll,
    selectedRole,
    setSelectedRoleId,
    roleAuthorities,
    setRoleAuthorities,
    roleResponsibilities,
    setRoleResponsibilities,
    attachAuthorityId,
    setAttachAuthorityId,
    attachResponsibilityId,
    setAttachResponsibilityId,
    roleCode,
    setRoleCode,
    roleName,
    setRoleName,
    roleDescription,
    setRoleDescription,
    roleScopeKind,
    responsibilityCode,
    setResponsibilityCode,
    responsibilityTitle,
    setResponsibilityTitle,
    responsibilityCategory,
    responsibilityDescription,
    setResponsibilityDescription,
    authorityCode,
    setAuthorityCode,
    authorityTitle,
    setAuthorityTitle,
    authorityActionScope,
    setAuthorityActionScope,
    authorityDescription,
    setAuthorityDescription,
    authorityRequiresHuman,
    authorityIncludeAncestors,
    assignmentHolderKind,
    assignmentHolderId,
    setAssignmentHolderId,
    assignmentScopeKind,
    assignmentUnitId,
    assignmentEffectiveFrom,
    assignmentNotes,
    setAssignmentNotes,
    respAssignmentResponsibilityId,
    respAssignmentTargetKind,
    respAssignmentTargetId,
    setRespAssignmentTargetId,
    respAssignmentEffectiveFrom,
    archiveTarget,
    setArchiveTarget,
  } = deps;

  const createRole = async (event: FormEvent) => {
    event.preventDefault();
    await runAction(async () => {
      const created = await api.createOrganizationalRole(organizationId, {
        code: roleCode.trim(),
        name: roleName.trim(),
        description: roleDescription.trim() || null,
        scopeKind: roleScopeKind,
      });
      setRoleCode('');
      setRoleName('');
      setRoleDescription('');
      await loadAll();
      if (alive.current) {
        setSelectedRoleId(created.orgRoleId);
      }
    }, 'Organizational role created.');
  };

  const archiveRole = (role: OrganizationalRole) =>
    runAction(async () => {
      await api.archiveOrganizationalRole(
        organizationId,
        role.orgRoleId,
        role.rowVersion,
      );
      await loadAll();
    }, 'Organizational role archived.');

  const attachAuthority = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedRole || !attachAuthorityId) {
      return;
    }
    await runAction(async () => {
      const result = await api.replaceRoleAuthorities(
        organizationId,
        selectedRole.orgRoleId,
        [
          ...roleAuthorities.map((binding) => ({
            authorityId: binding.authorityId,
            constraintJson: binding.constraintJson,
          })),
          { authorityId: attachAuthorityId, constraintJson: null },
        ],
      );
      setRoleAuthorities(result.authorities);
      setAttachAuthorityId('');
    }, 'Authority attached to role.');
  };

  const detachAuthority = async (binding: RoleAuthority) => {
    if (!selectedRole) {
      return;
    }
    await runAction(async () => {
      const result = await api.replaceRoleAuthorities(
        organizationId,
        selectedRole.orgRoleId,
        roleAuthorities
          .filter((item) => item.authorityId !== binding.authorityId)
          .map((item) => ({
            authorityId: item.authorityId,
            constraintJson: item.constraintJson,
          })),
      );
      setRoleAuthorities(result.authorities);
    }, 'Authority detached from role.');
  };

  const attachResponsibility = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedRole || !attachResponsibilityId) {
      return;
    }
    await runAction(async () => {
      const result = await api.replaceRoleResponsibilities(
        organizationId,
        selectedRole.orgRoleId,
        [
          ...roleResponsibilities.map((binding) => binding.responsibilityId),
          attachResponsibilityId,
        ],
      );
      setRoleResponsibilities(result.responsibilities);
      setAttachResponsibilityId('');
    }, 'Responsibility attached to role.');
  };

  const detachResponsibility = async (binding: RoleResponsibility) => {
    if (!selectedRole) {
      return;
    }
    await runAction(async () => {
      const result = await api.replaceRoleResponsibilities(
        organizationId,
        selectedRole.orgRoleId,
        roleResponsibilities
          .filter(
            (item) => item.responsibilityId !== binding.responsibilityId,
          )
          .map((item) => item.responsibilityId),
      );
      setRoleResponsibilities(result.responsibilities);
    }, 'Responsibility detached from role.');
  };

  const createResponsibility = async (event: FormEvent) => {
    event.preventDefault();
    await runAction(async () => {
      await api.createResponsibility(organizationId, {
        code: responsibilityCode.trim(),
        title: responsibilityTitle.trim(),
        category: responsibilityCategory,
        description: responsibilityDescription.trim() || null,
      });
      setResponsibilityCode('');
      setResponsibilityTitle('');
      setResponsibilityDescription('');
      await loadAll();
    }, 'Responsibility created.');
  };

  const archiveResponsibility = (responsibility: Responsibility) =>
    runAction(async () => {
      await api.archiveResponsibility(
        organizationId,
        responsibility.responsibilityId,
        responsibility.rowVersion,
      );
      await loadAll();
    }, 'Responsibility archived.');

  const createAuthority = async (event: FormEvent) => {
    event.preventDefault();
    await runAction(async () => {
      await api.createApprovalAuthority(organizationId, {
        authorityCode: authorityCode.trim(),
        title: authorityTitle.trim(),
        actionScope: authorityActionScope.trim(),
        description: authorityDescription.trim() || null,
        requiresHuman: authorityRequiresHuman === 'true',
        includeAncestorUnitScopes: authorityIncludeAncestors === 'true',
      });
      setAuthorityCode('');
      setAuthorityTitle('');
      setAuthorityActionScope('');
      setAuthorityDescription('');
      await loadAll();
    }, 'Approval authority created.');
  };

  const archiveAuthority = (authority: ApprovalAuthority) =>
    runAction(async () => {
      await api.archiveApprovalAuthority(
        organizationId,
        authority.authorityId,
        authority.rowVersion,
      );
      await loadAll();
    }, 'Approval authority archived.');

  const confirmArchive = async () => {
    const target = archiveTarget;
    if (!target) {
      return;
    }
    const archived =
      target.kind === 'role'
        ? await archiveRole(target.role)
        : target.kind === 'responsibility'
          ? await archiveResponsibility(target.responsibility)
          : await archiveAuthority(target.authority);
    if (archived && alive.current) {
      setArchiveTarget(null);
    }
  };

  const createRoleAssignment = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedRole) {
      return;
    }
    await runAction(async () => {
      await api.createRoleAssignment(organizationId, {
        orgRoleId: selectedRole.orgRoleId,
        holderKind: assignmentHolderKind,
        humanMemberId:
          assignmentHolderKind === 'human' ? assignmentHolderId.trim() : null,
        agentId:
          assignmentHolderKind === 'agent' ? assignmentHolderId.trim() : null,
        scopeKind: assignmentScopeKind,
        scopeUnitId:
          assignmentScopeKind === 'unit' ? assignmentUnitId.trim() : null,
        effectiveFrom: assignmentEffectiveFrom,
        notes: assignmentNotes.trim() || null,
      });
      setAssignmentHolderId('');
      setAssignmentNotes('');
      await loadAll();
    }, 'Role assignment created.');
  };

  const endRoleAssignment = async (assignment: RoleAssignment) => {
    await runAction(async () => {
      await api.endRoleAssignment(organizationId, assignment.assignmentId, {
        effectiveTo: todayDate(),
        expectedRowVersion: assignment.rowVersion,
        reason: 'Ended from governance view',
      });
      await loadAll();
    }, 'Role assignment ended.');
  };

  const createResponsibilityAssignment = async (event: FormEvent) => {
    event.preventDefault();
    const targetId = respAssignmentTargetId.trim();
    await runAction(async () => {
      await api.createResponsibilityAssignment(organizationId, {
        responsibilityId: respAssignmentResponsibilityId,
        targetKind: respAssignmentTargetKind,
        orgRoleId:
          respAssignmentTargetKind === 'org_role' ? targetId : null,
        scopeUnitId:
          respAssignmentTargetKind === 'unit' ? targetId : null,
        positionId:
          respAssignmentTargetKind === 'position' ? targetId : null,
        humanMemberId:
          respAssignmentTargetKind === 'human_member' ? targetId : null,
        agentId:
          respAssignmentTargetKind === 'agent' ? targetId : null,
        effectiveFrom: respAssignmentEffectiveFrom,
      });
      setRespAssignmentTargetId('');
      await loadAll();
    }, 'Responsibility assignment created.');
  };

  const endResponsibilityAssignment = async (
    assignment: ResponsibilityAssignment,
  ) => {
    await runAction(async () => {
      await api.endResponsibilityAssignment(
        organizationId,
        assignment.assignmentId,
        {
          effectiveTo: todayDate(),
          expectedRowVersion: assignment.rowVersion,
        },
      );
      await loadAll();
    }, 'Responsibility assignment ended.');
  };

  return {
    createRole,
    attachAuthority,
    detachAuthority,
    attachResponsibility,
    detachResponsibility,
    createResponsibility,
    createAuthority,
    confirmArchive,
    createRoleAssignment,
    endRoleAssignment,
    createResponsibilityAssignment,
    endResponsibilityAssignment,
  };
}
