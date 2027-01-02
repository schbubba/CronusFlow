import { useCallback, useEffect, useRef, useState } from 'react';
import { useParams } from 'react-router-dom';
import {
  api,
  type ApprovalAuthority,
  type OrganizationalRole,
  type Responsibility,
  type ResponsibilityAssignment,
  type RoleAssignment,
  type RoleAuthority,
  type RoleResponsibility,
  type WorkforceAgent,
  type WorkforceMember,
} from '../api/client';
import { errorState, type ErrorState } from '../components/shared/Feedback';
import { flattenUnitTree } from '../lib/organizationStructure';
import {
  todayDate,
  useOrganizationForPage,
} from '../components/workforce/shared';
import { createGovernanceActions } from './organizationGovernanceActions';
import {
  createGovernanceLabels,
  getAvailableAuthorities,
  getAvailableResponsibilities,
  getResponsibilityTargetOptions,
  getRoleHolderOptions,
  getSelectedRoleAssignments,
  type GovernanceArchiveTarget,
} from './organizationGovernanceModel';
import { useGovernanceRunner } from './useGovernanceRunner';

export function useOrganizationGovernance() {
  const { organizationId = '' } = useParams<{ organizationId: string }>();
  const {
    selected: organization,
    loading: organizationLoading,
    loadError: organizationError,
    has,
  } = useOrganizationForPage(organizationId);
  const canRead = has('organization.structure.read');
  const canManage = has('governance.manage');
  const canReadWorkforce = has('workforce.read');
  const alive = useRef(true);
  const { busy, notice, mutationError, resetMessages, runAction } =
    useGovernanceRunner(alive);

  const [roles, setRoles] = useState<OrganizationalRole[]>([]);
  const [responsibilities, setResponsibilities] = useState<Responsibility[]>(
    [],
  );
  const [authorities, setAuthorities] = useState<ApprovalAuthority[]>([]);
  const [roleAssignments, setRoleAssignments] = useState<RoleAssignment[]>([]);
  const [responsibilityAssignments, setResponsibilityAssignments] = useState<
    ResponsibilityAssignment[]
  >([]);
  const [units, setUnits] = useState<
    { unitId: string; name: string; status: string }[]
  >([]);
  const [members, setMembers] = useState<WorkforceMember[]>([]);
  const [agents, setAgents] = useState<WorkforceAgent[]>([]);
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);

  const [selectedRoleId, setSelectedRoleId] = useState<string | null>(null);
  const [roleAuthorities, setRoleAuthorities] = useState<RoleAuthority[]>([]);
  const [roleResponsibilities, setRoleResponsibilities] = useState<
    RoleResponsibility[]
  >([]);
  const [mappingsLoading, setMappingsLoading] = useState(false);
  const [mappingsError, setMappingsError] = useState<ErrorState | null>(null);
  const [attachAuthorityId, setAttachAuthorityId] = useState('');
  const [attachResponsibilityId, setAttachResponsibilityId] = useState('');

  const [roleCode, setRoleCode] = useState('');
  const [roleName, setRoleName] = useState('');
  const [roleDescription, setRoleDescription] = useState('');
  const [roleScopeKind, setRoleScopeKind] = useState('organization');
  const [responsibilityCode, setResponsibilityCode] = useState('');
  const [responsibilityTitle, setResponsibilityTitle] = useState('');
  const [responsibilityCategory, setResponsibilityCategory] =
    useState('operational');
  const [responsibilityDescription, setResponsibilityDescription] = useState('');
  const [authorityCode, setAuthorityCode] = useState('');
  const [authorityTitle, setAuthorityTitle] = useState('');
  const [authorityActionScope, setAuthorityActionScope] = useState('');
  const [authorityDescription, setAuthorityDescription] = useState('');
  const [authorityRequiresHuman, setAuthorityRequiresHuman] = useState('true');
  const [authorityIncludeAncestors, setAuthorityIncludeAncestors] =
    useState('false');
  const [assignmentHolderKind, setAssignmentHolderKind] = useState('human');
  const [assignmentHolderId, setAssignmentHolderId] = useState('');
  const [assignmentScopeKind, setAssignmentScopeKind] = useState('organization');
  const [assignmentUnitId, setAssignmentUnitId] = useState('');
  const [assignmentEffectiveFrom, setAssignmentEffectiveFrom] = useState(
    todayDate(),
  );
  const [assignmentNotes, setAssignmentNotes] = useState('');
  const [respAssignmentResponsibilityId, setRespAssignmentResponsibilityId] =
    useState('');
  const [respAssignmentTargetKind, setRespAssignmentTargetKind] =
    useState('org_role');
  const [respAssignmentTargetId, setRespAssignmentTargetId] = useState('');
  const [respAssignmentEffectiveFrom, setRespAssignmentEffectiveFrom] =
    useState(todayDate());
  const [archiveTarget, setArchiveTarget] =
    useState<GovernanceArchiveTarget | null>(null);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    setRoles([]);
    setResponsibilities([]);
    setAuthorities([]);
    setRoleAssignments([]);
    setResponsibilityAssignments([]);
    setSelectedRoleId(null);
    setRoleAuthorities([]);
    setRoleResponsibilities([]);
    resetMessages();
    setMappingsError(null);
    setArchiveTarget(null);
  }, [organizationId, resetMessages]);

  const loadAll = useCallback(async () => {
    if (!canRead) {
      return;
    }
    setLoading(true);
    setLoadError(null);
    try {
      const [
        roleResult,
        responsibilityResult,
        roleAssignmentResult,
        responsibilityAssignmentResult,
        authorityResult,
        treeResult,
        memberResult,
        agentResult,
      ] = await Promise.all([
        api.organizationalRoles(organizationId, true),
        api.responsibilities(organizationId, true),
        api.roleAssignments(organizationId, { includeEnded: true }),
        api.responsibilityAssignments(organizationId, true),
        canManage
          ? api.approvalAuthorities(organizationId, true)
          : Promise.resolve({ organizationId, authorities: [] as ApprovalAuthority[] }),
        canRead
          ? api.organizationUnitTree(organizationId, { includeArchived: true })
          : Promise.resolve(null),
        canReadWorkforce
          ? api.workforceMembers(organizationId, true)
          : Promise.resolve({ organizationId, members: [] as WorkforceMember[] }),
        canReadWorkforce
          ? api.workforceAgents(organizationId)
          : Promise.resolve({ organizationId, agents: [] as WorkforceAgent[] }),
      ]);
      if (!alive.current) {
        return;
      }
      setRoles(roleResult.organizationalRoles);
      setResponsibilities(responsibilityResult.responsibilities);
      setRoleAssignments(roleAssignmentResult.assignments);
      setResponsibilityAssignments(responsibilityAssignmentResult.assignments);
      setAuthorities(authorityResult.authorities);
      setUnits(treeResult ? flattenUnitTree(treeResult.tree) : []);
      setMembers(memberResult.members);
      setAgents(agentResult.agents);
      setSelectedRoleId((current) => {
        if (
          current &&
          roleResult.organizationalRoles.some(
            (role) => role.orgRoleId === current,
          )
        ) {
          return current;
        }
        return (
          roleResult.organizationalRoles.find(
            (role) => role.status === 'active',
          )?.orgRoleId ??
          roleResult.organizationalRoles[0]?.orgRoleId ??
          null
        );
      });
    } catch (cause) {
      if (alive.current) {
        setLoadError(errorState(cause));
      }
    } finally {
      if (alive.current) {
        setLoading(false);
      }
    }
  }, [canManage, canRead, canReadWorkforce, organizationId]);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  const selectedRole =
    roles.find((role) => role.orgRoleId === selectedRoleId) ?? null;

  const loadRoleMappings = useCallback(
    async (roleId: string) => {
      if (!roleId) {
        return;
      }
      setMappingsLoading(true);
      setMappingsError(null);
      try {
        const [authorityResult, responsibilityResult] = await Promise.all([
          api.roleAuthorities(organizationId, roleId),
          api.roleResponsibilities(organizationId, roleId),
        ]);
        if (alive.current) {
          setRoleAuthorities(authorityResult.authorities);
          setRoleResponsibilities(responsibilityResult.responsibilities);
        }
      } catch (cause) {
        if (alive.current) {
          setMappingsError(errorState(cause));
        }
      } finally {
        if (alive.current) {
          setMappingsLoading(false);
        }
      }
    },
    [organizationId],
  );

  useEffect(() => {
    if (selectedRoleId) {
      setAttachAuthorityId('');
      setAttachResponsibilityId('');
      void loadRoleMappings(selectedRoleId);
    } else {
      setRoleAuthorities([]);
      setRoleResponsibilities([]);
    }
  }, [loadRoleMappings, selectedRoleId]);

  const actions = createGovernanceActions({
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
    setRoleScopeKind,
    responsibilityCode,
    setResponsibilityCode,
    responsibilityTitle,
    setResponsibilityTitle,
    responsibilityCategory,
    setResponsibilityCategory,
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
    setAuthorityRequiresHuman,
    authorityIncludeAncestors,
    setAuthorityIncludeAncestors,
    assignmentHolderKind,
    setAssignmentHolderKind,
    assignmentHolderId,
    setAssignmentHolderId,
    assignmentScopeKind,
    setAssignmentScopeKind,
    assignmentUnitId,
    setAssignmentUnitId,
    assignmentEffectiveFrom,
    setAssignmentEffectiveFrom,
    assignmentNotes,
    setAssignmentNotes,
    respAssignmentResponsibilityId,
    setRespAssignmentResponsibilityId,
    respAssignmentTargetKind,
    setRespAssignmentTargetKind,
    respAssignmentTargetId,
    setRespAssignmentTargetId,
    respAssignmentEffectiveFrom,
    setRespAssignmentEffectiveFrom,
    archiveTarget,
    setArchiveTarget,
  });

  const labels = createGovernanceLabels({
    roles,
    responsibilities,
    authorities,
    units,
    members,
    agents,
  });
  const availableAuthorities = getAvailableAuthorities(
    authorities,
    roleAuthorities,
  );
  const availableResponsibilities = getAvailableResponsibilities(
    responsibilities,
    roleResponsibilities,
  );
  const roleHolderOptions = getRoleHolderOptions(
    assignmentHolderKind,
    members,
    agents,
  );
  const selectedRoleAssignments = getSelectedRoleAssignments(
    selectedRole,
    roleAssignments,
  );
  const targetOptions = getResponsibilityTargetOptions(
    respAssignmentTargetKind,
    roles,
    units,
    members,
    agents,
  );

  return {
    organizationId,
    organization,
    organizationLoading,
    organizationError,
    canRead,
    canManage,
    canReadWorkforce,
    roles,
    responsibilities,
    authorities,
    roleAssignments,
    responsibilityAssignments,
    units,
    members,
    agents,
    loading,
    loadError,
    notice,
    mutationError,
    busy,
    selectedRoleId,
    setSelectedRoleId,
    selectedRole,
    roleAuthorities,
    roleResponsibilities,
    mappingsLoading,
    mappingsError,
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
    setRoleScopeKind,
    responsibilityCode,
    setResponsibilityCode,
    responsibilityTitle,
    setResponsibilityTitle,
    responsibilityCategory,
    setResponsibilityCategory,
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
    setAuthorityRequiresHuman,
    authorityIncludeAncestors,
    setAuthorityIncludeAncestors,
    assignmentHolderKind,
    setAssignmentHolderKind,
    assignmentHolderId,
    setAssignmentHolderId,
    assignmentScopeKind,
    setAssignmentScopeKind,
    assignmentUnitId,
    setAssignmentUnitId,
    assignmentEffectiveFrom,
    setAssignmentEffectiveFrom,
    assignmentNotes,
    setAssignmentNotes,
    respAssignmentResponsibilityId,
    setRespAssignmentResponsibilityId,
    respAssignmentTargetKind,
    setRespAssignmentTargetKind,
    respAssignmentTargetId,
    setRespAssignmentTargetId,
    respAssignmentEffectiveFrom,
    setRespAssignmentEffectiveFrom,
    archiveTarget,
    setArchiveTarget,
    loadAll,
    ...actions,
    ...labels,
    availableAuthorities,
    availableResponsibilities,
    roleHolderOptions,
    selectedRoleAssignments,
    targetOptions,
  };
}

export type OrganizationGovernanceState = ReturnType<
  typeof useOrganizationGovernance
>;
