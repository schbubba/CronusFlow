import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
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
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/shared/Feedback';
import { ConfirmDialog } from '../components/shared/ConfirmDialog';
import { PageHeader } from '../components/shared/PageHeader';
import { flattenUnitTree } from '../lib/organizationStructure';
import {
  humanLabel,
  memberName,
  todayDate,
  useOrganizationForPage,
  WorkforceSectionNav,
} from '../components/workforce/shared';

const responsibilityCategories = [
  'operational',
  'managerial',
  'financial',
  'compliance',
  'people',
  'technical',
  'other',
];

const responsibilityTargetKinds = [
  'org_role',
  'unit',
  'position',
  'human_member',
  'agent',
];

type GovernanceArchiveTarget =
  | { kind: 'role'; role: OrganizationalRole }
  | { kind: 'responsibility'; responsibility: Responsibility }
  | { kind: 'authority'; authority: ApprovalAuthority };

export function OrganizationGovernancePage() {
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
  const [mutationError, setMutationError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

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
    setMutationError(null);
    setNotice(null);
    setMappingsError(null);
    setArchiveTarget(null);
  }, [organizationId]);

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

  const runAction = async (
    action: () => Promise<void>,
    successNotice: string,
  ): Promise<boolean> => {
    setBusy(true);
    setMutationError(null);
    setNotice(null);
    try {
      await action();
      if (alive.current) {
        setNotice(successNotice);
      }
      return true;
    } catch (cause) {
      if (alive.current) {
        setMutationError(errorState(cause));
      }
      return false;
    } finally {
      if (alive.current) {
        setBusy(false);
      }
    }
  };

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
        agentId: respAssignmentTargetKind === 'agent' ? targetId : null,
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

  const availableAuthorities = authorities.filter(
    (authority) =>
      !roleAuthorities.some(
        (binding) => binding.authorityId === authority.authorityId,
      ),
  );
  const availableResponsibilities = responsibilities.filter(
    (responsibility) =>
      !roleResponsibilities.some(
        (binding) =>
          binding.responsibilityId === responsibility.responsibilityId,
      ),
  );
  const roleHolderOptions =
    assignmentHolderKind === 'human'
      ? members.map((member) => ({
          id: member.memberId,
          label: memberName(member),
        }))
      : agents.map((agent) => ({
          id: agent.agentId,
          label: agent.displayName,
        }));
  const selectedRoleAssignments = selectedRole
    ? roleAssignments.filter(
        (assignment) => assignment.orgRoleId === selectedRole.orgRoleId,
      )
    : [];
  const targetOptions =
    respAssignmentTargetKind === 'org_role'
      ? roles.map((role) => ({
          id: role.orgRoleId,
          label: `${role.code} — ${role.name}`,
        }))
      : respAssignmentTargetKind === 'unit'
        ? units.map((unit) => ({ id: unit.unitId, label: unit.name }))
        : respAssignmentTargetKind === 'human_member'
          ? members.map((member) => ({
              id: member.memberId,
              label: memberName(member),
            }))
          : respAssignmentTargetKind === 'agent'
            ? agents.map((agent) => ({
                id: agent.agentId,
                label: agent.displayName,
              }))
            : [];

  return (
    <section className="page">
      <PageHeader
        title="Governance"
        description={
          organization
            ? `Organizational roles, responsibilities, authorities and assignments for ${organization.name}.`
            : 'Organizational roles, responsibilities, authorities and assignments.'
        }
        back={{ to: '/organizations', label: 'Back to organizations' }}
      />

      {organizationLoading && <LoadingState label="Loading governance…" />}
      {!organizationLoading && organizationError && (
        <ErrorNotice error={organizationError} />
      )}
      {!organizationLoading && !organizationError && organization && !canRead && (
        <PermissionDenied>
          Viewing governance needs organization.structure.read in this
          organization.
        </PermissionDenied>
      )}

      {!organizationLoading && !organizationError && organization && canRead && (
        <>
          <WorkforceSectionNav
            organizationId={organizationId}
            current="governance"
          />

          <p className="notice" role="note">
            Organizational roles describe accountability and do not grant
            CronusFlow permissions. CronusFlow application access stays in the
            organization member role settings.
          </p>

          {notice && (
            <p className="notice" role="status">
              {notice}
            </p>
          )}
          {mutationError && (
            <ErrorNotice error={mutationError} title="Could not save changes" />
          )}
          {loadError && (
            <ErrorNotice
              error={loadError}
              onRetry={() => void loadAll()}
              retryLabel="Reload governance"
            />
          )}

          {loading ? (
            <LoadingState label="Loading governance…" />
          ) : (
            <>
              <section
                className="card"
                aria-labelledby="organizational-roles-heading"
              >
                <h2 id="organizational-roles-heading">
                  Organizational roles
                </h2>
                <p className="muted">
                  Roles group accountability, responsibilities and approval
                  authorities. They are separate from CronusFlow permissions.
                </p>
                {canManage && (
                  <form
                    className="form-grid"
                    aria-label="Create organizational role"
                    onSubmit={(event) => void createRole(event)}
                  >
                    <label className="field">
                      <span>Role code</span>
                      <input
                        required
                        value={roleCode}
                        onChange={(event) => setRoleCode(event.target.value)}
                      />
                    </label>
                    <label className="field">
                      <span>Role name</span>
                      <input
                        required
                        value={roleName}
                        onChange={(event) => setRoleName(event.target.value)}
                      />
                    </label>
                    <label className="field">
                      <span>Role description</span>
                      <input
                        value={roleDescription}
                        onChange={(event) =>
                          setRoleDescription(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Role scope</span>
                      <select
                        value={roleScopeKind}
                        onChange={(event) =>
                          setRoleScopeKind(event.target.value)
                        }
                      >
                        <option value="organization">Organization</option>
                        <option value="unit">Unit</option>
                      </select>
                    </label>
                    <div className="actions">
                      <BusyButton busy={busy} type="submit">
                        Create role
                      </BusyButton>
                    </div>
                  </form>
                )}

                {roles.length === 0 ? (
                  <EmptyState>No organizational roles are recorded.</EmptyState>
                ) : (
                  <div className="table-wrap">
                    <table className="table">
                      <thead>
                        <tr>
                          <th scope="col">Code</th>
                          <th scope="col">Name</th>
                          <th scope="col">Scope</th>
                          <th scope="col">Status</th>
                          <th scope="col">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        {roles.map((role) => (
                          <tr key={role.orgRoleId}>
                            <th scope="row">
                              <code>{role.code}</code>
                            </th>
                            <td>{role.name}</td>
                            <td>{humanLabel(role.scopeKind)}</td>
                            <td>
                              <span className="badge">
                                {humanLabel(role.status)}
                              </span>
                            </td>
                            <td>
                              <button
                                type="button"
                                aria-label={`Details for role ${role.name}`}
                                aria-pressed={
                                  role.orgRoleId === selectedRoleId
                                }
                                onClick={() =>
                                  setSelectedRoleId(role.orgRoleId)
                                }
                              >
                                Details
                              </button>{' '}
                              {canManage && role.status !== 'archived' && (
                                <button
                                  type="button"
                                  disabled={busy}
                                  aria-label={`Archive role ${role.name}`}
                                  onClick={() =>
                                    setArchiveTarget({ kind: 'role', role })
                                  }
                                >
                                  Archive
                                </button>
                              )}
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </section>

              {selectedRole && (
                <section className="card" aria-labelledby="role-detail-heading">
                  <div className="organization-row">
                    <div>
                      <h2 id="role-detail-heading">
                        Role: {selectedRole.name}
                      </h2>
                      <p className="muted">
                        {selectedRole.description ||
                          'Accountability role details.'}{' '}
                        This role does not grant CronusFlow permissions.
                      </p>
                    </div>
                    <button
                      type="button"
                      onClick={() => setSelectedRoleId(null)}
                    >
                      Close role
                    </button>
                  </div>

                  {mappingsError && <ErrorNotice error={mappingsError} />}
                  {mappingsLoading && (
                    <LoadingState label="Loading role mappings…" />
                  )}

                  <section aria-labelledby="role-authorities-heading">
                    <h3 id="role-authorities-heading">
                      Approval authorities
                    </h3>
                    {roleAuthorities.length === 0 ? (
                      <EmptyState>
                        No approval authorities are attached to this role.
                      </EmptyState>
                    ) : (
                      <ul
                        className="list"
                        aria-label="Role approval authorities"
                      >
                        {roleAuthorities.map((binding) => (
                          <li key={binding.authorityId} className="list-item">
                            <strong>
                              {authorityLabel(binding.authorityId)}
                            </strong>
                            {binding.constraintJson && (
                              <p className="muted small">
                                Constraints: {binding.constraintJson}
                              </p>
                            )}
                            {canManage && (
                              <>
                                {' '}
                                <button
                                  type="button"
                                  disabled={busy}
                                  aria-label={`Detach authority ${authorityLabel(binding.authorityId)}`}
                                  onClick={() =>
                                    void detachAuthority(binding)
                                  }
                                >
                                  Detach
                                </button>
                              </>
                            )}
                          </li>
                        ))}
                      </ul>
                    )}
                    {canManage && (
                      <form
                        className="form-grid"
                        aria-label="Attach authority to role"
                        onSubmit={(event) => void attachAuthority(event)}
                      >
                        <label className="field">
                          <span>Authority to attach</span>
                          <select
                            required
                            value={attachAuthorityId}
                            onChange={(event) =>
                              setAttachAuthorityId(event.target.value)
                            }
                          >
                            <option value="">Select an authority</option>
                            {availableAuthorities.map((authority) => (
                              <option
                                key={authority.authorityId}
                                value={authority.authorityId}
                              >
                                {authority.authorityCode} — {authority.title}
                              </option>
                            ))}
                          </select>
                        </label>
                        <div className="actions">
                          <BusyButton
                            busy={busy}
                            type="submit"
                            disabled={!attachAuthorityId}
                          >
                            Attach authority
                          </BusyButton>
                        </div>
                      </form>
                    )}
                    {!canManage && (
                      <p className="muted">
                        Attaching approval authorities needs governance.manage.
                      </p>
                    )}
                  </section>

                  <section aria-labelledby="role-responsibilities-heading">
                    <h3 id="role-responsibilities-heading">Responsibilities</h3>
                    {roleResponsibilities.length === 0 ? (
                      <EmptyState>
                        No responsibilities are attached to this role.
                      </EmptyState>
                    ) : (
                      <ul
                        className="list"
                        aria-label="Role responsibilities"
                      >
                        {roleResponsibilities.map((binding) => (
                          <li
                            key={binding.responsibilityId}
                            className="list-item"
                          >
                            <strong>
                              {responsibilityLabel(binding.responsibilityId)}
                            </strong>
                            {canManage && (
                              <>
                                {' '}
                                <button
                                  type="button"
                                  disabled={busy}
                                  aria-label={`Detach responsibility ${responsibilityLabel(binding.responsibilityId)}`}
                                  onClick={() =>
                                    void detachResponsibility(binding)
                                  }
                                >
                                  Detach
                                </button>
                              </>
                            )}
                          </li>
                        ))}
                      </ul>
                    )}
                    {canManage && (
                      <form
                        className="form-grid"
                        aria-label="Attach responsibility to role"
                        onSubmit={(event) =>
                          void attachResponsibility(event)
                        }
                      >
                        <label className="field">
                          <span>Responsibility to attach</span>
                          <select
                            required
                            value={attachResponsibilityId}
                            onChange={(event) =>
                              setAttachResponsibilityId(event.target.value)
                            }
                          >
                            <option value="">Select a responsibility</option>
                            {availableResponsibilities.map((responsibility) => (
                              <option
                                key={responsibility.responsibilityId}
                                value={responsibility.responsibilityId}
                              >
                                {responsibility.code} — {responsibility.title}
                              </option>
                            ))}
                          </select>
                        </label>
                        <div className="actions">
                          <BusyButton
                            busy={busy}
                            type="submit"
                            disabled={!attachResponsibilityId}
                          >
                            Attach responsibility
                          </BusyButton>
                        </div>
                      </form>
                    )}
                  </section>

                  <section aria-labelledby="role-assignments-heading">
                    <h3 id="role-assignments-heading">
                      Assignments for this role
                    </h3>
                    {selectedRoleAssignments.length === 0 ? (
                      <EmptyState>
                        No assignments for this organizational role.
                      </EmptyState>
                    ) : (
                      <div className="table-wrap">
                        <table className="table">
                          <thead>
                            <tr>
                              <th scope="col">Holder</th>
                              <th scope="col">Scope</th>
                              <th scope="col">Effective</th>
                              <th scope="col">Status</th>
                              <th scope="col">Actions</th>
                            </tr>
                          </thead>
                          <tbody>
                            {selectedRoleAssignments.map((assignment) => (
                              <tr key={assignment.assignmentId}>
                                <th scope="row">
                                  {holderLabel(
                                    assignment.holderKind,
                                    assignment.humanMemberId,
                                    assignment.agentId,
                                  )}
                                </th>
                                <td>
                                  {humanLabel(assignment.scopeKind)}
                                  {assignment.scopeUnitId
                                    ? ` · ${unitLabel(assignment.scopeUnitId)}`
                                    : ''}
                                </td>
                                <td>
                                  {assignment.effectiveFrom} to{' '}
                                  {assignment.effectiveTo ?? 'open-ended'}
                                </td>
                                <td>
                                  <span className="badge">
                                    {humanLabel(assignment.status)}
                                  </span>
                                </td>
                                <td>
                                  {canManage &&
                                    assignment.status === 'active' && (
                                      <button
                                        type="button"
                                        disabled={busy}
                                        aria-label={`End role assignment for ${holderLabel(assignment.holderKind, assignment.humanMemberId, assignment.agentId)}`}
                                        onClick={() =>
                                          void endRoleAssignment(assignment)
                                        }
                                      >
                                        End
                                      </button>
                                    )}
                                </td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </div>
                    )}

                    {canManage && selectedRole.status !== 'archived' && (
                      <form
                        className="form-grid"
                        aria-label="Create role assignment"
                        onSubmit={(event) => void createRoleAssignment(event)}
                      >
                        <label className="field">
                          <span>Role assignment holder kind</span>
                          <select
                            value={assignmentHolderKind}
                            onChange={(event) => {
                              setAssignmentHolderKind(event.target.value);
                              setAssignmentHolderId('');
                            }}
                          >
                            <option value="human">Human</option>
                            <option value="agent">Agent</option>
                          </select>
                        </label>
                        {roleHolderOptions.length > 0 ? (
                          <label className="field">
                            <span>
                              {assignmentHolderKind === 'human'
                                ? 'Role assignment member'
                                : 'Role assignment agent'}
                            </span>
                            <select
                              required
                              value={assignmentHolderId}
                              onChange={(event) =>
                                setAssignmentHolderId(event.target.value)
                              }
                            >
                              <option value="">Select a holder</option>
                              {roleHolderOptions.map((option) => (
                                <option key={option.id} value={option.id}>
                                  {option.label}
                                </option>
                              ))}
                            </select>
                          </label>
                        ) : (
                          <label className="field">
                            <span>
                              {assignmentHolderKind === 'human'
                                ? 'Role assignment member ID'
                                : 'Role assignment agent ID'}
                            </span>
                            <input
                              required
                              value={assignmentHolderId}
                              onChange={(event) =>
                                setAssignmentHolderId(event.target.value)
                              }
                            />
                          </label>
                        )}
                        <label className="field">
                          <span>Role assignment scope</span>
                          <select
                            value={assignmentScopeKind}
                            onChange={(event) =>
                              setAssignmentScopeKind(event.target.value)
                            }
                          >
                            <option value="organization">Organization</option>
                            <option value="unit">Unit</option>
                          </select>
                        </label>
                        {assignmentScopeKind === 'unit' && (
                          units.length > 0 ? (
                            <label className="field">
                              <span>Role assignment unit</span>
                              <select
                                required
                                value={assignmentUnitId}
                                onChange={(event) =>
                                  setAssignmentUnitId(event.target.value)
                                }
                              >
                                <option value="">Select a unit</option>
                                {units.map((unit) => (
                                  <option key={unit.unitId} value={unit.unitId}>
                                    {unit.name}
                                  </option>
                                ))}
                              </select>
                            </label>
                          ) : (
                            <label className="field">
                              <span>Role assignment unit ID</span>
                              <input
                                required
                                value={assignmentUnitId}
                                onChange={(event) =>
                                  setAssignmentUnitId(event.target.value)
                                }
                              />
                            </label>
                          )
                        )}
                        <label className="field">
                          <span>Role assignment effective from</span>
                          <input
                            required
                            type="date"
                            value={assignmentEffectiveFrom}
                            onChange={(event) =>
                              setAssignmentEffectiveFrom(event.target.value)
                            }
                          />
                        </label>
                        <label className="field">
                          <span>Role assignment notes</span>
                          <input
                            value={assignmentNotes}
                            onChange={(event) =>
                              setAssignmentNotes(event.target.value)
                            }
                          />
                        </label>
                        <div className="actions">
                          <BusyButton busy={busy} type="submit">
                            Add role assignment
                          </BusyButton>
                        </div>
                      </form>
                    )}
                  </section>
                </section>
              )}

              <section
                className="card"
                aria-labelledby="responsibilities-heading"
              >
                <h2 id="responsibilities-heading">Responsibilities</h2>
                <p className="muted">
                  Responsibility definitions describe expected outcomes and can
                  be assigned to roles, units, positions, members and agents.
                </p>
                {canManage && (
                  <form
                    className="form-grid"
                    aria-label="Create responsibility"
                    onSubmit={(event) => void createResponsibility(event)}
                  >
                    <label className="field">
                      <span>Responsibility code</span>
                      <input
                        required
                        value={responsibilityCode}
                        onChange={(event) =>
                          setResponsibilityCode(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Responsibility title</span>
                      <input
                        required
                        value={responsibilityTitle}
                        onChange={(event) =>
                          setResponsibilityTitle(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Responsibility category</span>
                      <select
                        value={responsibilityCategory}
                        onChange={(event) =>
                          setResponsibilityCategory(event.target.value)
                        }
                      >
                        {responsibilityCategories.map((category) => (
                          <option key={category} value={category}>
                            {humanLabel(category)}
                          </option>
                        ))}
                      </select>
                    </label>
                    <label className="field">
                      <span>Responsibility description</span>
                      <input
                        value={responsibilityDescription}
                        onChange={(event) =>
                          setResponsibilityDescription(event.target.value)
                        }
                      />
                    </label>
                    <div className="actions">
                      <BusyButton busy={busy} type="submit">
                        Create responsibility
                      </BusyButton>
                    </div>
                  </form>
                )}

                {responsibilities.length === 0 ? (
                  <EmptyState>No responsibilities are recorded.</EmptyState>
                ) : (
                  <div className="table-wrap">
                    <table className="table">
                      <thead>
                        <tr>
                          <th scope="col">Code</th>
                          <th scope="col">Title</th>
                          <th scope="col">Category</th>
                          <th scope="col">Status</th>
                          <th scope="col">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        {responsibilities.map((responsibility) => (
                          <tr key={responsibility.responsibilityId}>
                            <th scope="row">
                              <code>{responsibility.code}</code>
                            </th>
                            <td>{responsibility.title}</td>
                            <td>{humanLabel(responsibility.category)}</td>
                            <td>
                              <span className="badge">
                                {humanLabel(responsibility.status)}
                              </span>
                            </td>
                            <td>
                              {canManage &&
                                responsibility.status !== 'archived' && (
                                  <button
                                    type="button"
                                    disabled={busy}
                                    aria-label={`Archive responsibility ${responsibility.title}`}
                                    onClick={() =>
                                      setArchiveTarget({
                                        kind: 'responsibility',
                                        responsibility,
                                      })
                                    }
                                  >
                                    Archive
                                  </button>
                                )}
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}

                <section aria-labelledby="responsibility-assignments-heading">
                  <h3 id="responsibility-assignments-heading">
                    Responsibility assignments
                  </h3>
                  {responsibilityAssignments.length === 0 ? (
                    <EmptyState>
                      No responsibility assignments are recorded.
                    </EmptyState>
                  ) : (
                    <div className="table-wrap">
                      <table className="table">
                        <thead>
                          <tr>
                            <th scope="col">Responsibility</th>
                            <th scope="col">Target</th>
                            <th scope="col">Effective</th>
                            <th scope="col">Status</th>
                            <th scope="col">Actions</th>
                          </tr>
                        </thead>
                        <tbody>
                          {responsibilityAssignments.map((assignment) => (
                            <tr key={assignment.assignmentId}>
                              <th scope="row">
                                {responsibilityLabel(
                                  assignment.responsibilityId,
                                )}
                              </th>
                              <td>
                                {humanLabel(assignment.targetKind)}:{' '}
                                {responsibilityTargetLabel(assignment)}
                              </td>
                              <td>
                                {assignment.effectiveFrom} to{' '}
                                {assignment.effectiveTo ?? 'open-ended'}
                              </td>
                              <td>
                                <span className="badge">
                                  {humanLabel(assignment.status)}
                                </span>
                              </td>
                              <td>
                                {canManage &&
                                  assignment.status === 'active' && (
                                    <button
                                      type="button"
                                      disabled={busy}
                                      aria-label={`End responsibility assignment for ${responsibilityLabel(assignment.responsibilityId)}`}
                                      onClick={() =>
                                        void endResponsibilityAssignment(
                                          assignment,
                                        )
                                      }
                                    >
                                      End
                                    </button>
                                  )}
                              </td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                  )}

                  {canManage && responsibilities.length > 0 && (
                    <form
                      className="form-grid"
                      aria-label="Create responsibility assignment"
                      onSubmit={(event) =>
                        void createResponsibilityAssignment(event)
                      }
                    >
                      <label className="field">
                        <span>Assignment responsibility</span>
                        <select
                          required
                          value={respAssignmentResponsibilityId}
                          onChange={(event) =>
                            setRespAssignmentResponsibilityId(
                              event.target.value,
                            )
                          }
                        >
                          <option value="">Select a responsibility</option>
                          {responsibilities
                            .filter((item) => item.status !== 'archived')
                            .map((responsibility) => (
                              <option
                                key={responsibility.responsibilityId}
                                value={responsibility.responsibilityId}
                              >
                                {responsibility.code} — {responsibility.title}
                              </option>
                            ))}
                        </select>
                      </label>
                      <label className="field">
                        <span>Responsibility assignment target kind</span>
                        <select
                          value={respAssignmentTargetKind}
                          onChange={(event) => {
                            setRespAssignmentTargetKind(event.target.value);
                            setRespAssignmentTargetId('');
                          }}
                        >
                          {responsibilityTargetKinds.map((kind) => (
                            <option key={kind} value={kind}>
                              {humanLabel(kind)}
                            </option>
                          ))}
                        </select>
                      </label>
                      {targetOptions.length > 0 ? (
                        <label className="field">
                          <span>Responsibility assignment target</span>
                          <select
                            required
                            value={respAssignmentTargetId}
                            onChange={(event) =>
                              setRespAssignmentTargetId(event.target.value)
                            }
                          >
                            <option value="">Select a target</option>
                            {targetOptions.map((option) => (
                              <option key={option.id} value={option.id}>
                                {option.label}
                              </option>
                            ))}
                          </select>
                        </label>
                      ) : (
                        <label className="field">
                          <span>Responsibility assignment target ID</span>
                          <input
                            required
                            value={respAssignmentTargetId}
                            onChange={(event) =>
                              setRespAssignmentTargetId(event.target.value)
                            }
                          />
                        </label>
                      )}
                      <label className="field">
                        <span>Responsibility assignment effective from</span>
                        <input
                          required
                          type="date"
                          value={respAssignmentEffectiveFrom}
                          onChange={(event) =>
                            setRespAssignmentEffectiveFrom(event.target.value)
                          }
                        />
                      </label>
                      <div className="actions">
                        <BusyButton busy={busy} type="submit">
                          Add responsibility assignment
                        </BusyButton>
                      </div>
                    </form>
                  )}
                </section>
              </section>

              <section className="card" aria-labelledby="authorities-heading">
                <h2 id="authorities-heading">Approval authorities</h2>
                <p className="muted">
                  Approval authorities describe who must approve actions.
                  These definitions are not CronusFlow permissions.
                </p>
                {!canManage ? (
                  <p className="muted">
                    Approval authority definitions need governance.manage.
                    Roles, responsibilities and assignments remain visible.
                  </p>
                ) : (
                  <>
                    <form
                      className="form-grid"
                      aria-label="Create approval authority"
                      onSubmit={(event) => void createAuthority(event)}
                    >
                      <label className="field">
                        <span>Authority code</span>
                        <input
                          required
                          value={authorityCode}
                          onChange={(event) =>
                            setAuthorityCode(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Authority title</span>
                        <input
                          required
                          value={authorityTitle}
                          onChange={(event) =>
                            setAuthorityTitle(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Authority action scope</span>
                        <input
                          required
                          value={authorityActionScope}
                          onChange={(event) =>
                            setAuthorityActionScope(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Authority description</span>
                        <input
                          value={authorityDescription}
                          onChange={(event) =>
                            setAuthorityDescription(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Authority requires human</span>
                        <select
                          value={authorityRequiresHuman}
                          onChange={(event) =>
                            setAuthorityRequiresHuman(event.target.value)
                          }
                        >
                          <option value="true">Yes</option>
                          <option value="false">No</option>
                        </select>
                      </label>
                      <label className="field">
                        <span>Authority includes ancestor units</span>
                        <select
                          value={authorityIncludeAncestors}
                          onChange={(event) =>
                            setAuthorityIncludeAncestors(event.target.value)
                          }
                        >
                          <option value="false">No</option>
                          <option value="true">Yes</option>
                        </select>
                      </label>
                      <div className="actions">
                        <BusyButton busy={busy} type="submit">
                          Create authority
                        </BusyButton>
                      </div>
                    </form>

                    {authorities.length === 0 ? (
                      <EmptyState>
                        No approval authorities are recorded.
                      </EmptyState>
                    ) : (
                      <div className="table-wrap">
                        <table className="table">
                          <thead>
                            <tr>
                              <th scope="col">Code</th>
                              <th scope="col">Title</th>
                              <th scope="col">Action scope</th>
                              <th scope="col">Requires human</th>
                              <th scope="col">Status</th>
                              <th scope="col">Actions</th>
                            </tr>
                          </thead>
                          <tbody>
                            {authorities.map((authority) => (
                              <tr key={authority.authorityId}>
                                <th scope="row">
                                  <code>{authority.authorityCode}</code>
                                </th>
                                <td>{authority.title}</td>
                                <td>{authority.actionScope}</td>
                                <td>{authority.requiresHuman ? 'Yes' : 'No'}</td>
                                <td>
                                  <span className="badge">
                                    {humanLabel(authority.status)}
                                  </span>
                                </td>
                                <td>
                                  {authority.status !== 'archived' && (
                                    <button
                                      type="button"
                                      disabled={busy}
                                      aria-label={`Archive authority ${authority.title}`}
                                      onClick={() =>
                                        setArchiveTarget({
                                          kind: 'authority',
                                          authority,
                                        })
                                      }
                                    >
                                      Archive
                                    </button>
                                  )}
                                </td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </div>
                    )}
                  </>
                )}
              </section>

              {roleAssignments.length > 0 && (
                <section
                  className="card"
                  aria-labelledby="all-role-assignments-heading"
                >
                  <h2 id="all-role-assignments-heading">Role assignments</h2>
                  <p className="muted">
                    Effective-dated holders of organizational roles across the
                    organization.
                  </p>
                  <div className="table-wrap">
                    <table className="table">
                      <thead>
                        <tr>
                          <th scope="col">Role</th>
                          <th scope="col">Holder</th>
                          <th scope="col">Scope</th>
                          <th scope="col">Effective</th>
                          <th scope="col">Status</th>
                          <th scope="col">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        {roleAssignments.map((assignment) => (
                          <tr key={assignment.assignmentId}>
                            <th scope="row">
                              {roleLabel(assignment.orgRoleId)}
                            </th>
                            <td>
                              {holderLabel(
                                assignment.holderKind,
                                assignment.humanMemberId,
                                assignment.agentId,
                              )}
                            </td>
                            <td>
                              {humanLabel(assignment.scopeKind)}
                              {assignment.scopeUnitId
                                ? ` · ${unitLabel(assignment.scopeUnitId)}`
                                : ''}
                            </td>
                            <td>
                              {assignment.effectiveFrom} to{' '}
                              {assignment.effectiveTo ?? 'open-ended'}
                            </td>
                            <td>
                              <span className="badge">
                                {humanLabel(assignment.status)}
                              </span>
                            </td>
                            <td>
                              {canManage &&
                                assignment.status === 'active' && (
                                  <button
                                    type="button"
                                    disabled={busy}
                                    aria-label={`End role assignment for ${roleLabel(assignment.orgRoleId)}`}
                                    onClick={() =>
                                      void endRoleAssignment(assignment)
                                    }
                                  >
                                    End
                                  </button>
                                )}
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </section>
              )}
            </>
          )}

          {archiveTarget && (
            <ConfirmDialog
              open
              title={
                archiveTarget.kind === 'role'
                  ? `Archive ${archiveTarget.role.name}?`
                  : archiveTarget.kind === 'responsibility'
                    ? `Archive ${archiveTarget.responsibility.title}?`
                    : `Archive ${archiveTarget.authority.title}?`
              }
              confirmLabel={
                archiveTarget.kind === 'role'
                  ? 'Archive role'
                  : archiveTarget.kind === 'responsibility'
                    ? 'Archive responsibility'
                    : 'Archive authority'
              }
              danger
              busy={busy}
              onCancel={() => {
                if (!busy) {
                  setArchiveTarget(null);
                }
              }}
              onConfirm={() => void confirmArchive()}
            >
              <p>
                Archiving removes this governance definition from active use.
                Existing assignments and history stay available.
              </p>
            </ConfirmDialog>
          )}
        </>
      )}
    </section>
  );
}

export default OrganizationGovernancePage;
