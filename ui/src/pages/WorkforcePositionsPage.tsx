import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { useParams } from 'react-router-dom';
import {
  api,
  type JobDefinition,
  type JobVersion,
  type Position,
  type PositionAssignment,
  type PositionReportingRelationship,
  type PositionVacancy,
  type ReportingLine,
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
} from '../components/Feedback';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { PageHeader } from '../components/PageHeader';
import { flattenUnitTree } from '../lib/organizationStructure';
import {
  humanLabel,
  memberName,
  todayDate,
  useOrganizationForPage,
  WorkforceSectionNav,
} from './workforce/shared';

const assignmentTypes = ['primary', 'temporary', 'acting', 'concurrent', 'deputy'];
const relationshipTypes = ['administrative', 'functional', 'dotted'];

export function WorkforcePositionsPage() {
  const { organizationId = '' } = useParams<{ organizationId: string }>();
  const {
    selected: organization,
    loading: organizationLoading,
    loadError: organizationError,
    has,
  } = useOrganizationForPage(organizationId);
  const canRead = has('workforce.read');
  const canManage = has('workforce.manage');
  const alive = useRef(true);
  const detailRequestId = useRef(0);
  const loadRequestId = useRef(0);

  const [jobDefinitions, setJobDefinitions] = useState<JobDefinition[]>([]);
  const [positions, setPositions] = useState<Position[]>([]);
  const [vacancies, setVacancies] = useState<PositionVacancy[]>([]);
  const [reportingLines, setReportingLines] = useState<ReportingLine[]>([]);
  const [members, setMembers] = useState<WorkforceMember[]>([]);
  const [agents, setAgents] = useState<WorkforceAgent[]>([]);
  const [units, setUnits] = useState<
    { unitId: string; name: string; status: string }[]
  >([]);
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [mutationError, setMutationError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const [selectedJobDefinitionId, setSelectedJobDefinitionId] = useState('');
  const [versions, setVersions] = useState<JobVersion[]>([]);
  const [versionsLoading, setVersionsLoading] = useState(false);
  const [selectedJobVersionId, setSelectedJobVersionId] = useState('');

  const [jobCode, setJobCode] = useState('');
  const [jobFamily, setJobFamily] = useState('');
  const [versionNo, setVersionNo] = useState('1');
  const [versionTitle, setVersionTitle] = useState('');
  const [versionLevel, setVersionLevel] = useState('');
  const [versionEffectiveFrom, setVersionEffectiveFrom] = useState(todayDate());
  const [versionSummary, setVersionSummary] = useState('');
  const [versionDuties, setVersionDuties] = useState('');

  const [positionUnitId, setPositionUnitId] = useState('');
  const [positionCode, setPositionCode] = useState('');
  const [positionTitleOverride, setPositionTitleOverride] = useState('');
  const [positionHeadcount, setPositionHeadcount] = useState('1');
  const [positionEffectiveFrom, setPositionEffectiveFrom] = useState(todayDate());

  const [vacancyAsOf, setVacancyAsOf] = useState('');
  const [selectedPositionId, setSelectedPositionId] = useState<string | null>(
    null,
  );
  const [assignments, setAssignments] = useState<PositionAssignment[]>([]);
  const [positionReporting, setPositionReporting] = useState<
    PositionReportingRelationship[]
  >([]);
  const [positionReportingChart, setPositionReportingChart] = useState<
    { positionId: string; relationship: PositionReportingRelationship }[]
  >([]);
  const [reportingChartError, setReportingChartError] =
    useState<ErrorState | null>(null);
  const [closingPosition, setClosingPosition] = useState<Position | null>(null);
  const [detailsLoading, setDetailsLoading] = useState(false);
  const [detailsError, setDetailsError] = useState<ErrorState | null>(null);
  const [holderKind, setHolderKind] = useState('human');
  const [holderId, setHolderId] = useState('');
  const [assignmentType, setAssignmentType] = useState('primary');
  const [assignmentStartDate, setAssignmentStartDate] = useState(todayDate());
  const [assignmentNotes, setAssignmentNotes] = useState('');
  const [reportsToPositionId, setReportsToPositionId] = useState('');
  const [relationshipType, setRelationshipType] = useState('administrative');
  const [relationshipEffectiveFrom, setRelationshipEffectiveFrom] =
    useState(todayDate());

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    detailRequestId.current += 1;
    loadRequestId.current += 1;
    setLoading(false);
    setPositions([]);
    setJobDefinitions([]);
    setVersions([]);
    setVacancies([]);
    setReportingLines([]);
    setSelectedPositionId(null);
    setAssignments([]);
    setPositionReporting([]);
    setPositionReportingChart([]);
    setReportingChartError(null);
    setClosingPosition(null);
    setMutationError(null);
    setNotice(null);
    setDetailsError(null);
  }, [organizationId]);

  const loadAll = useCallback(async () => {
    if (!canRead) {
      return;
    }
    const requestId = loadRequestId.current + 1;
    loadRequestId.current = requestId;
    setLoading(true);
    setLoadError(null);
    try {
      const treePromise = has('organization.structure.read')
        ? api.organizationUnitTree(organizationId, { includeArchived: true })
        : Promise.resolve(null);
      const [jobResult, positionResult, vacancyResult, reportingResult, memberResult, agentResult, treeResult] =
        await Promise.all([
          api.jobDefinitions(organizationId),
          api.positions(organizationId, {
            includeClosed: true,
            asOf: vacancyAsOf || undefined,
          }),
          api.positionVacancies(organizationId, vacancyAsOf || undefined),
          api.reportingLines(organizationId),
          api.workforceMembers(organizationId, true),
          api.workforceAgents(organizationId),
          treePromise,
        ]);
      if (!alive.current || loadRequestId.current !== requestId) {
        return;
      }
      const positionReportingResults = await Promise.allSettled(
        positionResult.positions.map(async (position) => {
          const result = await api.positionReportingRelationships(
            organizationId,
            position.positionId,
          );
          return result.reportingRelationships.map((relationship) => ({
            positionId: position.positionId,
            relationship,
          }));
        }),
      );
      if (!alive.current || loadRequestId.current !== requestId) {
        return;
      }
      const positionReportingEntries: {
        positionId: string;
        relationship: PositionReportingRelationship;
      }[] = [];
      let reportingLoadFailed = false;
      let firstReportingError: unknown = null;
      for (const result of positionReportingResults) {
        if (result.status === 'fulfilled') {
          positionReportingEntries.push(...result.value);
        } else {
          reportingLoadFailed = true;
          if (firstReportingError === null) {
            firstReportingError = result.reason;
          }
        }
      }
      setJobDefinitions(jobResult.jobDefinitions);
      setPositions(positionResult.positions);
      setPositionReportingChart(positionReportingEntries);
      setReportingChartError(
        reportingLoadFailed ? errorState(firstReportingError) : null,
      );
      setVacancies(vacancyResult.vacancies);
      setReportingLines(reportingResult.reportingLines);
      setMembers(memberResult.members);
      setAgents(agentResult.agents);
      setUnits(treeResult ? flattenUnitTree(treeResult.tree) : []);
      setSelectedJobDefinitionId((current) => {
        if (
          current &&
          jobResult.jobDefinitions.some(
            (definition) => definition.jobDefinitionId === current,
          )
        ) {
          return current;
        }
        return (
          jobResult.jobDefinitions.find(
            (definition) => definition.status === 'active',
          )?.jobDefinitionId ??
          jobResult.jobDefinitions[0]?.jobDefinitionId ??
          ''
        );
      });
      setPositionUnitId((current) => {
        if (current) {
          return current;
        }
        return treeResult
          ? (flattenUnitTree(treeResult.tree).find(
              (unit) => unit.status === 'active',
            )?.unitId ?? '')
          : '';
      });
    } catch (cause) {
      if (alive.current && loadRequestId.current === requestId) {
        setLoadError(errorState(cause));
      }
    } finally {
      if (alive.current && loadRequestId.current === requestId) {
        setLoading(false);
      }
    }
  }, [canRead, has, organizationId, vacancyAsOf]);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  const loadVersions = useCallback(async () => {
    if (!selectedJobDefinitionId || !canRead) {
      setVersions([]);
      return;
    }
    setVersionsLoading(true);
    try {
      const result = await api.jobDefinitionVersions(
        organizationId,
        selectedJobDefinitionId,
      );
      if (alive.current) {
        setVersions(result.versions);
        setSelectedJobVersionId((current) => {
          if (
            current &&
            result.versions.some(
              (version) =>
                version.jobVersionId === current && version.status === 'active',
            )
          ) {
            return current;
          }
          return (
            result.versions.find((version) => version.status === 'active')
              ?.jobVersionId ?? ''
          );
        });
      }
    } catch (cause) {
      if (alive.current) {
        setLoadError(errorState(cause));
      }
    } finally {
      if (alive.current) {
        setVersionsLoading(false);
      }
    }
  }, [canRead, organizationId, selectedJobDefinitionId]);

  useEffect(() => {
    void loadVersions();
  }, [loadVersions]);

  const selectedPosition =
    positions.find((position) => position.positionId === selectedPositionId) ??
    null;

  const loadPositionDetails = useCallback(
    async (positionId: string) => {
      if (!positionId) {
        return;
      }
      const requestId = detailRequestId.current + 1;
      detailRequestId.current = requestId;
      setDetailsLoading(true);
      setDetailsError(null);
      setAssignments([]);
      setPositionReporting([]);
      try {
        const [assignmentResult, reportingResult] = await Promise.all([
          api.positionAssignments(organizationId, positionId, true),
          api.positionReportingRelationships(organizationId, positionId),
        ]);
        if (alive.current && detailRequestId.current === requestId) {
          setAssignments(assignmentResult.assignments);
          setPositionReporting(reportingResult.reportingRelationships);
        }
      } catch (cause) {
        if (alive.current && detailRequestId.current === requestId) {
          setDetailsError(errorState(cause));
        }
      } finally {
        if (alive.current && detailRequestId.current === requestId) {
          setDetailsLoading(false);
        }
      }
    },
    [organizationId],
  );

  useEffect(() => {
    if (selectedPositionId) {
      setHolderId('');
      setReportsToPositionId('');
      setAssignmentNotes('');
      void loadPositionDetails(selectedPositionId);
    } else {
      detailRequestId.current += 1;
      setDetailsLoading(false);
      setDetailsError(null);
      setAssignments([]);
      setPositionReporting([]);
    }
  }, [loadPositionDetails, selectedPositionId]);

  const runAction = async (
    action: () => Promise<void>,
    successNotice: string,
  ) => {
    setBusy(true);
    setMutationError(null);
    setNotice(null);
    try {
      await action();
      if (alive.current) {
        setNotice(successNotice);
      }
    } catch (cause) {
      if (alive.current) {
        setMutationError(errorState(cause));
      }
    } finally {
      if (alive.current) {
        setBusy(false);
      }
    }
  };

  const createJobDefinition = async (event: FormEvent) => {
    event.preventDefault();
    await runAction(async () => {
      const created = await api.createJobDefinition(organizationId, {
        code: jobCode.trim(),
        jobFamily: jobFamily.trim() || null,
      });
      setJobCode('');
      setJobFamily('');
      await loadAll();
      if (alive.current) {
        setSelectedJobDefinitionId(created.jobDefinitionId);
      }
    }, 'Job definition created.');
  };

  const createJobVersion = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedJobDefinitionId) {
      return;
    }
    await runAction(async () => {
      await api.createJobVersion(organizationId, selectedJobDefinitionId, {
        versionNo: Number(versionNo),
        title: versionTitle.trim(),
        level: versionLevel.trim() || null,
        summary: versionSummary.trim() || null,
        effectiveFrom: versionEffectiveFrom,
        duties: versionDuties
          .split('\n')
          .map((line) => line.trim())
          .filter(Boolean),
      });
      setVersionTitle('');
      setVersionLevel('');
      setVersionSummary('');
      setVersionDuties('');
      await loadVersions();
    }, 'Job version created.');
  };

  const publishVersion = async (version: JobVersion) => {
    await runAction(async () => {
      await api.publishJobVersion(
        organizationId,
        version.jobDefinitionId,
        version.jobVersionId,
        { expectedRowVersion: version.rowVersion },
      );
      await loadVersions();
      await loadAll();
    }, 'Job version published.');
  };

  const createPosition = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedJobDefinitionId || !selectedJobVersionId) {
      return;
    }
    await runAction(async () => {
      const created = await api.createPosition(organizationId, {
        unitId: positionUnitId.trim(),
        jobDefinitionId: selectedJobDefinitionId,
        jobVersionId: selectedJobVersionId,
        code: positionCode.trim(),
        titleOverride: positionTitleOverride.trim() || null,
        headcount: Number(positionHeadcount),
        effectiveFrom: positionEffectiveFrom,
      });
      setPositionCode('');
      setPositionTitleOverride('');
      await loadAll();
      if (alive.current) {
        setSelectedPositionId(created.positionId);
      }
    }, 'Position created.');
  };

  const closePosition = async (position: Position) => {
    await runAction(async () => {
      await api.closePosition(organizationId, position.positionId, {
        effectiveTo: todayDate(),
        expectedRowVersion: position.rowVersion,
        reason: 'Closed from positions view',
      });
      await loadAll();
      await loadPositionDetails(position.positionId);
    }, 'Position closed.');
  };

  const createAssignment = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedPosition) {
      return;
    }
    await runAction(async () => {
      await api.createPositionAssignment(
        organizationId,
        selectedPosition.positionId,
        {
          holderKind,
          humanMemberId: holderKind === 'human' ? holderId.trim() : null,
          agentId: holderKind === 'agent' ? holderId.trim() : null,
          assignmentType,
          startDate: assignmentStartDate,
          notes: assignmentNotes.trim() || null,
        },
      );
      setHolderId('');
      setAssignmentNotes('');
      await loadPositionDetails(selectedPosition.positionId);
      await loadAll();
    }, 'Position assignment added.');
  };

  const endAssignment = async (assignment: PositionAssignment) => {
    if (!selectedPosition) {
      return;
    }
    await runAction(async () => {
      await api.endPositionAssignment(
        organizationId,
        selectedPosition.positionId,
        assignment.assignmentId,
        { endDate: todayDate(), expectedRowVersion: assignment.rowVersion },
      );
      await loadPositionDetails(selectedPosition.positionId);
      await loadAll();
    }, 'Position assignment ended.');
  };

  const transitionAssignment = async (
    assignment: PositionAssignment,
    action: 'activate' | 'cancel',
  ) => {
    if (!selectedPosition) {
      return;
    }
    await runAction(async () => {
      await api.transitionPositionAssignment(
        organizationId,
        assignment.assignmentId,
        action,
        { expectedRowVersion: assignment.rowVersion },
      );
      await loadPositionDetails(selectedPosition.positionId);
      await loadAll();
    }, `Assignment ${action}d.`);
  };

  const createReportingRelationship = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedPosition) {
      return;
    }
    await runAction(async () => {
      await api.createPositionReportingRelationship(
        organizationId,
        selectedPosition.positionId,
        {
          reportsToPositionId,
          relationshipType,
          effectiveFrom: relationshipEffectiveFrom,
        },
      );
      setReportsToPositionId('');
      await loadPositionDetails(selectedPosition.positionId);
      await loadAll();
    }, 'Reporting relationship added.');
  };

  const applyVacancyDate = async (event: FormEvent) => {
    event.preventDefault();
    await loadAll();
  };

  const capacityPositions = jobDefinitions.filter(
    (definition) => definition.status !== 'archived',
  );
  const activeVersions = versions.filter(
    (version) => version.status === 'active',
  );
  const unitName = (unitId: string) =>
    units.find((unit) => unit.unitId === unitId)?.name ?? unitId;
  const positionLabel = (position: Position) =>
    `${position.code}${position.titleOverride ? ` — ${position.titleOverride}` : ''}`;
  const positionByCode = (positionId: string) => {
    const found = positions.find(
      (position) => position.positionId === positionId,
    );
    return found ? positionLabel(found) : positionId;
  };
  const describeReportee = (line: ReportingLine) => {
    if (line.reportsKind === 'human') {
      const member = members.find(
        (item) => item.memberId === line.reportsHumanMemberId,
      );
      return member ? memberName(member) : (line.reportsHumanMemberId ?? 'Unknown member');
    }
    const agent = agents.find((item) => item.agentId === line.reportsAgentId);
    return agent ? agent.displayName : (line.reportsAgentId ?? 'Unknown agent');
  };
  const describeManager = (line: ReportingLine) => {
    if (line.managerKind === 'position') {
      return positionByCode(line.managerPositionId ?? 'Unknown position');
    }
    if (line.managerKind === 'human') {
      const member = members.find(
        (item) => item.memberId === line.managerHumanMemberId,
      );
      return member ? memberName(member) : (line.managerHumanMemberId ?? 'Unknown member');
    }
    const agent = agents.find((item) => item.agentId === line.managerAgentId);
    return agent ? agent.displayName : (line.managerAgentId ?? 'Unknown agent');
  };
  const holderOptions =
    holderKind === 'human'
      ? members
          .filter((member) => member.status !== 'ended')
          .map((member) => ({ id: member.memberId, label: memberName(member) }))
      : agents
          .filter((agent) => agent.lifecycle !== 'retired')
          .map((agent) => ({ id: agent.agentId, label: agent.displayName }));

  const selectedVacancy = selectedPosition
    ? vacancies.find(
        (vacancy) => vacancy.positionId === selectedPosition.positionId,
      )
    : null;

  return (
    <section className="page">
      <PageHeader
        title="Positions"
        description={
          organization
            ? `Job definitions, positions, assignments and reporting chart for ${organization.name}.`
            : 'Job definitions, positions, assignments and reporting chart.'
        }
        back={{ to: '/organizations', label: 'Back to organizations' }}
      />

      {organizationLoading && <LoadingState label="Loading positions…" />}
      {!organizationLoading && organizationError && (
        <ErrorNotice error={organizationError} />
      )}
      {!organizationLoading && !organizationError && organization && !canRead && (
        <PermissionDenied>
          Viewing positions needs workforce.read in this organization.
        </PermissionDenied>
      )}

      {!organizationLoading && !organizationError && organization && canRead && (
        <>
          <WorkforceSectionNav
            organizationId={organizationId}
            current="positions"
          />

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
              retryLabel="Reload positions"
            />
          )}

          {loading ? (
            <LoadingState label="Loading positions…" />
          ) : (
            <>
              <section
                className="card"
                aria-labelledby="job-definitions-heading"
              >
                <h2 id="job-definitions-heading">Job definitions</h2>
                <p className="muted">
                  Job definitions and versions describe the work. Publish an
                  active version before creating a position.
                </p>
                {canManage && (
                  <form
                    className="form-grid"
                    aria-label="Create job definition"
                    onSubmit={(event) => void createJobDefinition(event)}
                  >
                    <label className="field">
                      <span>Job code</span>
                      <input
                        required
                        value={jobCode}
                        onChange={(event) => setJobCode(event.target.value)}
                      />
                    </label>
                    <label className="field">
                      <span>Job family</span>
                      <input
                        value={jobFamily}
                        onChange={(event) => setJobFamily(event.target.value)}
                      />
                    </label>
                    <div className="actions">
                      <BusyButton busy={busy} type="submit">
                        Create job definition
                      </BusyButton>
                    </div>
                  </form>
                )}

                {jobDefinitions.length === 0 ? (
                  <EmptyState>No job definitions are recorded.</EmptyState>
                ) : (
                  <div className="table-wrap">
                    <table className="table">
                      <thead>
                        <tr>
                          <th scope="col">Code</th>
                          <th scope="col">Family</th>
                          <th scope="col">Status</th>
                          <th scope="col">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        {jobDefinitions.map((definition) => (
                          <tr key={definition.jobDefinitionId}>
                            <th scope="row">
                              <code>{definition.code}</code>
                            </th>
                            <td>{definition.jobFamily ?? '—'}</td>
                            <td>
                              <span className="badge">
                                {humanLabel(definition.status)}
                              </span>
                            </td>
                            <td>
                              <button
                                type="button"
                                aria-pressed={
                                  definition.jobDefinitionId ===
                                  selectedJobDefinitionId
                                }
                                aria-label={`View versions for ${definition.code}`}
                                onClick={() =>
                                  setSelectedJobDefinitionId(
                                    definition.jobDefinitionId,
                                  )
                                }
                              >
                                Versions
                              </button>
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}

                {selectedJobDefinitionId && (
                  <section aria-labelledby="job-versions-heading">
                    <h3 id="job-versions-heading">Versions</h3>
                    {versionsLoading ? (
                      <LoadingState label="Loading job versions…" />
                    ) : versions.length === 0 ? (
                      <EmptyState>No versions for this definition.</EmptyState>
                    ) : (
                      <div className="table-wrap">
                        <table className="table">
                          <thead>
                            <tr>
                              <th scope="col">Version</th>
                              <th scope="col">Title</th>
                              <th scope="col">Effective</th>
                              <th scope="col">Status</th>
                              <th scope="col">Actions</th>
                            </tr>
                          </thead>
                          <tbody>
                            {versions.map((version) => (
                              <tr key={version.jobVersionId}>
                                <td>{version.versionNo}</td>
                                <th scope="row">{version.title}</th>
                                <td>
                                  {version.effectiveFrom} to{' '}
                                  {version.effectiveTo ?? 'open-ended'}
                                </td>
                                <td>
                                  <span className="badge">
                                    {humanLabel(version.status)}
                                  </span>
                                </td>
                                <td>
                                  {canManage && version.status === 'draft' && (
                                    <button
                                      type="button"
                                      disabled={busy}
                                      aria-label={`Publish version ${version.versionNo} of ${version.title}`}
                                      onClick={() =>
                                        void publishVersion(version)
                                      }
                                    >
                                      Publish
                                    </button>
                                  )}
                                </td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </div>
                    )}
                    {canManage && (
                      <form
                        className="form-grid"
                        aria-label="Create job version"
                        onSubmit={(event) => void createJobVersion(event)}
                      >
                        <label className="field">
                          <span>Version number</span>
                          <input
                            required
                            type="number"
                            min="1"
                            value={versionNo}
                            onChange={(event) =>
                              setVersionNo(event.target.value)
                            }
                          />
                        </label>
                        <label className="field">
                          <span>Version title</span>
                          <input
                            required
                            value={versionTitle}
                            onChange={(event) =>
                              setVersionTitle(event.target.value)
                            }
                          />
                        </label>
                        <label className="field">
                          <span>Version level</span>
                          <input
                            value={versionLevel}
                            onChange={(event) =>
                              setVersionLevel(event.target.value)
                            }
                          />
                        </label>
                        <label className="field">
                          <span>Version effective from</span>
                          <input
                            required
                            type="date"
                            value={versionEffectiveFrom}
                            onChange={(event) =>
                              setVersionEffectiveFrom(event.target.value)
                            }
                          />
                        </label>
                        <label className="field">
                          <span>Summary</span>
                          <input
                            value={versionSummary}
                            onChange={(event) =>
                              setVersionSummary(event.target.value)
                            }
                          />
                        </label>
                        <label className="field">
                          <span>Duties (one per line)</span>
                          <textarea
                            rows={2}
                            value={versionDuties}
                            onChange={(event) =>
                              setVersionDuties(event.target.value)
                            }
                          />
                        </label>
                        <div className="actions">
                          <BusyButton busy={busy} type="submit">
                            Create version
                          </BusyButton>
                        </div>
                      </form>
                    )}
                  </section>
                )}
              </section>

              <section className="card" aria-labelledby="positions-heading">
                <h2 id="positions-heading">Positions</h2>
                <p className="muted">
                  Staffed positions are assigned to organizational units with
                  effective-dated assignments.
                </p>
                {canManage && (
                  <form
                    className="form-grid"
                    aria-label="Create position"
                    onSubmit={(event) => void createPosition(event)}
                  >
                    {units.length > 0 ? (
                      <label className="field">
                        <span>Unit</span>
                        <select
                          required
                          value={positionUnitId}
                          onChange={(event) =>
                            setPositionUnitId(event.target.value)
                          }
                        >
                          <option value="">Select a unit</option>
                          {units
                            .filter((unit) => unit.status === 'active')
                            .map((unit) => (
                              <option key={unit.unitId} value={unit.unitId}>
                                {unit.name}
                              </option>
                            ))}
                        </select>
                      </label>
                    ) : (
                      <label className="field">
                        <span>Unit ID</span>
                        <input
                          required
                          value={positionUnitId}
                          onChange={(event) =>
                            setPositionUnitId(event.target.value)
                          }
                        />
                      </label>
                    )}
                    <label className="field">
                      <span>Position job definition</span>
                      <select
                        required
                        value={selectedJobDefinitionId}
                        onChange={(event) =>
                          setSelectedJobDefinitionId(event.target.value)
                        }
                      >
                        <option value="">Select a job definition</option>
                        {capacityPositions.map((definition) => (
                          <option
                            key={definition.jobDefinitionId}
                            value={definition.jobDefinitionId}
                          >
                            {definition.code}
                          </option>
                        ))}
                      </select>
                    </label>
                    <label className="field">
                      <span>Position job version</span>
                      <select
                        required
                        value={selectedJobVersionId}
                        onChange={(event) =>
                          setSelectedJobVersionId(event.target.value)
                        }
                      >
                        <option value="">Select an active version</option>
                        {activeVersions.map((version) => (
                          <option
                            key={version.jobVersionId}
                            value={version.jobVersionId}
                          >
                            v{version.versionNo} — {version.title}
                          </option>
                        ))}
                      </select>
                    </label>
                    <label className="field">
                      <span>Position code</span>
                      <input
                        required
                        value={positionCode}
                        onChange={(event) =>
                          setPositionCode(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Position title override</span>
                      <input
                        value={positionTitleOverride}
                        onChange={(event) =>
                          setPositionTitleOverride(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Headcount</span>
                      <input
                        required
                        type="number"
                        min="1"
                        value={positionHeadcount}
                        onChange={(event) =>
                          setPositionHeadcount(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Position effective from</span>
                      <input
                        required
                        type="date"
                        value={positionEffectiveFrom}
                        onChange={(event) =>
                          setPositionEffectiveFrom(event.target.value)
                        }
                      />
                    </label>
                    <div className="actions">
                      <BusyButton busy={busy} type="submit">
                        Create position
                      </BusyButton>
                    </div>
                  </form>
                )}

                {positions.length === 0 ? (
                  <EmptyState>No positions are recorded.</EmptyState>
                ) : (
                  <div className="table-wrap">
                    <table className="table">
                      <thead>
                        <tr>
                          <th scope="col">Code</th>
                          <th scope="col">Title</th>
                          <th scope="col">Unit</th>
                          <th scope="col">Headcount</th>
                          <th scope="col">Status</th>
                          <th scope="col">Effective</th>
                          <th scope="col">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        {positions.map((position) => (
                          <tr key={position.positionId}>
                            <th scope="row">
                              <code>{position.code}</code>
                            </th>
                            <td>{position.titleOverride ?? '—'}</td>
                            <td>{unitName(position.unitId)}</td>
                            <td>{position.headcount}</td>
                            <td>
                              <span className="badge">
                                {humanLabel(position.status)}
                              </span>
                            </td>
                            <td>
                              {position.effectiveFrom} to{' '}
                              {position.effectiveTo ?? 'open-ended'}
                            </td>
                            <td>
                              <button
                                type="button"
                                aria-label={`Details for position ${position.code}`}
                                aria-pressed={
                                  position.positionId === selectedPositionId
                                }
                                onClick={() =>
                                  setSelectedPositionId(position.positionId)
                                }
                              >
                                Details
                              </button>
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </section>

              <section className="card" aria-labelledby="vacancies-heading">
                <div className="organization-row">
                  <div>
                    <h2 id="vacancies-heading">Vacancies</h2>
                    <p className="muted">
                      Effective-dated headcount coverage for each position.
                    </p>
                  </div>
                  <form
                    className="actions"
                    aria-label="Filter vacancies by date"
                    onSubmit={(event) => void applyVacancyDate(event)}
                  >
                    <label className="field inline">
                      <span>Vacancy as-of date</span>
                      <input
                        type="date"
                        value={vacancyAsOf}
                        onChange={(event) =>
                          setVacancyAsOf(event.target.value)
                        }
                      />
                    </label>
                    <BusyButton busy={loading} type="submit">
                      Check vacancies
                    </BusyButton>
                  </form>
                </div>
                {vacancies.length === 0 ? (
                  <EmptyState>No vacancy records for this date.</EmptyState>
                ) : (
                  <div className="table-wrap">
                    <table className="table">
                      <thead>
                        <tr>
                          <th scope="col">Position</th>
                          <th scope="col">As of</th>
                          <th scope="col">Headcount</th>
                          <th scope="col">Covering</th>
                          <th scope="col">Vacant</th>
                        </tr>
                      </thead>
                      <tbody>
                        {vacancies.map((vacancy) => (
                          <tr key={vacancy.positionId}>
                            <th scope="row">
                              {positionByCode(vacancy.positionId)}
                            </th>
                            <td>{vacancy.asOfDate}</td>
                            <td>{vacancy.headcount}</td>
                            <td>{vacancy.coveringCount}</td>
                            <td>
                              <span className="badge">
                                {vacancy.vacant ? 'Yes' : 'No'}
                              </span>
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </section>

              {selectedPosition && (
                <section
                  className="card"
                  aria-labelledby="position-detail-heading"
                >
                  <div className="organization-row">
                    <div>
                      <h2 id="position-detail-heading">
                        Position: {positionLabel(selectedPosition)}
                      </h2>
                      <p className="muted">
                        Unit {unitName(selectedPosition.unitId)} · Headcount{' '}
                        {selectedPosition.headcount}
                        {selectedVacancy
                          ? ` · Vacant: ${selectedVacancy.vacant ? 'Yes' : 'No'} (${selectedVacancy.coveringCount}/${selectedVacancy.headcount} covered)`
                          : ''}
                      </p>
                    </div>
                    <div className="actions">
                      {canManage && selectedPosition.status !== 'closed' && (
                        <BusyButton
                          busy={busy}
                          onClick={() => setClosingPosition(selectedPosition)}
                        >
                          Close position
                        </BusyButton>
                      )}
                      <button
                        type="button"
                        onClick={() => setSelectedPositionId(null)}
                      >
                        Close details
                      </button>
                    </div>
                  </div>

                  {detailsError && <ErrorNotice error={detailsError} />}
                  {detailsLoading && (
                    <LoadingState label="Loading position details…" />
                  )}

                  <section aria-labelledby="position-assignments-heading">
                    <h3 id="position-assignments-heading">Assignments</h3>
                    {detailsLoading || detailsError ? null : assignments.length === 0 ? (
                      <EmptyState>No assignments are recorded.</EmptyState>
                    ) : (
                      <div className="table-wrap">
                        <table className="table">
                          <thead>
                            <tr>
                              <th scope="col">Holder</th>
                              <th scope="col">Type</th>
                              <th scope="col">Start</th>
                              <th scope="col">End</th>
                              <th scope="col">Status</th>
                              <th scope="col">Actions</th>
                            </tr>
                          </thead>
                          <tbody>
                            {assignments.map((assignment) => {
                              const human =
                                assignment.humanMemberId !== null
                                  ? members.find(
                                      (member) =>
                                        member.memberId ===
                                        assignment.humanMemberId,
                                    )
                                  : null;
                              const agent =
                                assignment.agentId !== null
                                  ? agents.find(
                                      (item) =>
                                        item.agentId === assignment.agentId,
                                    )
                                  : null;
                              const holder = human
                                ? memberName(human)
                                : agent
                                  ? agent.displayName
                                  : (assignment.humanMemberId ??
                                    assignment.agentId ??
                                    'Unknown holder');
                              return (
                                <tr key={assignment.assignmentId}>
                                  <th scope="row">
                                    {holder}{' '}
                                    <span className="muted small">
                                      ({humanLabel(assignment.holderKind)})
                                    </span>
                                  </th>
                                  <td>{humanLabel(assignment.assignmentType)}</td>
                                  <td>{assignment.startDate}</td>
                                  <td>{assignment.endDate ?? '—'}</td>
                                  <td>
                                    <span className="badge">
                                      {humanLabel(assignment.status)}
                                    </span>
                                  </td>
                                  <td>
                                    {canManage &&
                                      assignment.status === 'planned' && (
                                        <>
                                          <button
                                            type="button"
                                            disabled={busy}
                                            aria-label={`Activate assignment for ${holder}`}
                                            onClick={() =>
                                              void transitionAssignment(
                                                assignment,
                                                'activate',
                                              )
                                            }
                                          >
                                            Activate
                                          </button>{' '}
                                          <button
                                            type="button"
                                            disabled={busy}
                                            aria-label={`Cancel assignment for ${holder}`}
                                            onClick={() =>
                                              void transitionAssignment(
                                                assignment,
                                                'cancel',
                                              )
                                            }
                                          >
                                            Cancel
                                          </button>
                                        </>
                                      )}
                                    {canManage &&
                                      (assignment.status === 'active' ||
                                        assignment.status === 'planned') && (
                                        <button
                                          type="button"
                                          disabled={busy}
                                          aria-label={`End assignment for ${holder}`}
                                          onClick={() =>
                                            void endAssignment(assignment)
                                          }
                                        >
                                          End
                                        </button>
                                      )}
                                  </td>
                                </tr>
                              );
                            })}
                          </tbody>
                        </table>
                      </div>
                    )}

                    {canManage && selectedPosition.status !== 'closed' && (
                      <form
                        className="form-grid"
                        aria-label="Add position assignment"
                        onSubmit={(event) => void createAssignment(event)}
                      >
                        <label className="field">
                          <span>Holder kind</span>
                          <select
                            value={holderKind}
                            onChange={(event) => {
                              setHolderKind(event.target.value);
                              setHolderId('');
                            }}
                          >
                            <option value="human">Human</option>
                            <option value="agent">Agent</option>
                          </select>
                        </label>
                        {holderOptions.length > 0 ? (
                          <label className="field">
                            <span>
                              {holderKind === 'human' ? 'Member' : 'Agent'}
                            </span>
                            <select
                              required
                              value={holderId}
                              onChange={(event) =>
                                setHolderId(event.target.value)
                              }
                            >
                              <option value="">
                                Select {holderKind === 'human' ? 'a member' : 'an agent'}
                              </option>
                              {holderOptions.map((option) => (
                                <option key={option.id} value={option.id}>
                                  {option.label}
                                </option>
                              ))}
                            </select>
                          </label>
                        ) : (
                          <label className="field">
                            <span>
                              {holderKind === 'human' ? 'Member ID' : 'Agent ID'}
                            </span>
                            <input
                              required
                              value={holderId}
                              onChange={(event) =>
                                setHolderId(event.target.value)
                              }
                            />
                          </label>
                        )}
                        <label className="field">
                          <span>Assignment type</span>
                          <select
                            value={assignmentType}
                            onChange={(event) =>
                              setAssignmentType(event.target.value)
                            }
                          >
                            {assignmentTypes.map((type) => (
                              <option key={type} value={type}>
                                {humanLabel(type)}
                              </option>
                            ))}
                          </select>
                        </label>
                        <label className="field">
                          <span>Assignment start date</span>
                          <input
                            required
                            type="date"
                            value={assignmentStartDate}
                            onChange={(event) =>
                              setAssignmentStartDate(event.target.value)
                            }
                          />
                        </label>
                        <label className="field">
                          <span>Assignment notes</span>
                          <input
                            value={assignmentNotes}
                            onChange={(event) =>
                              setAssignmentNotes(event.target.value)
                            }
                          />
                        </label>
                        <div className="actions">
                          <BusyButton busy={busy} type="submit">
                            Add assignment
                          </BusyButton>
                        </div>
                      </form>
                    )}
                  </section>

                  <section aria-labelledby="position-reporting-heading">
                    <h3 id="position-reporting-heading">
                      Position reporting relationships
                    </h3>
                    {detailsLoading || detailsError ? null : positionReporting.length === 0 ? (
                      <EmptyState>
                        No reporting relationships for this position.
                      </EmptyState>
                    ) : (
                      <ul
                        className="list"
                        aria-label="Position reporting relationships"
                      >
                        {positionReporting.map((relationship) => (
                          <li
                            key={relationship.positionReportingId}
                            className="list-item"
                          >
                            <strong>
                              Reports to{' '}
                              {positionByCode(
                                relationship.reportsToPositionId,
                              )}
                            </strong>
                            <p className="muted small">
                              {humanLabel(relationship.relationshipType)} ·{' '}
                              {relationship.effectiveFrom} to{' '}
                              {relationship.effectiveTo ?? 'open-ended'}
                            </p>
                          </li>
                        ))}
                      </ul>
                    )}
                    {canManage &&
                      selectedPosition.status !== 'closed' &&
                      positions.length > 1 && (
                        <form
                          className="form-grid"
                          aria-label="Add position reporting relationship"
                          onSubmit={(event) =>
                            void createReportingRelationship(event)
                          }
                        >
                          <label className="field">
                            <span>Reports to position</span>
                            <select
                              required
                              value={reportsToPositionId}
                              onChange={(event) =>
                                setReportsToPositionId(event.target.value)
                              }
                            >
                              <option value="">Select a position</option>
                              {positions
                                .filter(
                                  (position) =>
                                    position.positionId !==
                                    selectedPosition.positionId,
                                )
                                .map((position) => (
                                  <option
                                    key={position.positionId}
                                    value={position.positionId}
                                  >
                                    {positionLabel(position)}
                                  </option>
                                ))}
                            </select>
                          </label>
                          <label className="field">
                            <span>Relationship type</span>
                            <select
                              value={relationshipType}
                              onChange={(event) =>
                                setRelationshipType(event.target.value)
                              }
                            >
                              {relationshipTypes.map((type) => (
                                <option key={type} value={type}>
                                  {humanLabel(type)}
                                </option>
                              ))}
                            </select>
                          </label>
                          <label className="field">
                            <span>Relationship effective from</span>
                            <input
                              required
                              type="date"
                              value={relationshipEffectiveFrom}
                              onChange={(event) =>
                                setRelationshipEffectiveFrom(event.target.value)
                              }
                            />
                          </label>
                          <div className="actions">
                            <BusyButton busy={busy} type="submit">
                              Add reporting relationship
                            </BusyButton>
                          </div>
                        </form>
                      )}
                  </section>
                </section>
              )}

              <section className="card" aria-labelledby="reporting-chart-heading">
                <h2 id="reporting-chart-heading">Reporting chart</h2>
                <p className="muted">
                  Effective-dated reporting lines for members and agents.
                </p>
                {reportingChartError ? (
                  <ErrorNotice
                    error={reportingChartError}
                    title="Could not load position reporting"
                    onRetry={() => void loadAll()}
                    retryLabel="Reload reporting chart"
                  />
                ) : reportingLines.length === 0 &&
                  positionReportingChart.length === 0 ? (
                  <EmptyState>No reporting lines are recorded.</EmptyState>
                ) : (
                  <ul className="reporting-chart" aria-label="Reporting chart">
                    {reportingLines.map((line) => (
                      <li key={line.reportingLineId}>
                        <strong>{describeReportee(line)}</strong> reports to{' '}
                        <strong>{describeManager(line)}</strong>
                        <p className="muted small">
                          {humanLabel(line.relationshipType)} ·{' '}
                          {line.effectiveFrom} to{' '}
                          {line.effectiveTo ?? 'open-ended'}
                        </p>
                      </li>
                    ))}
                    {positionReportingChart.map(
                      ({ positionId, relationship }) => (
                        <li
                          key={`${relationship.positionReportingId}-${positionId}`}
                        >
                          <strong>{positionByCode(positionId)}</strong> reports
                          to{' '}
                          <strong>
                            {positionByCode(relationship.reportsToPositionId)}
                          </strong>
                          <p className="muted small">
                            Position reporting ·{' '}
                            {humanLabel(relationship.relationshipType)} ·{' '}
                            {relationship.effectiveFrom} to{' '}
                            {relationship.effectiveTo ?? 'open-ended'}
                          </p>
                        </li>
                      ),
                    )}
                  </ul>
                )}
              </section>
            </>
          )}

          {closingPosition && (
            <ConfirmDialog
              open
              title={`Close ${positionLabel(closingPosition)}?`}
              confirmLabel="Close position"
              danger
              busy={busy}
              onCancel={() => {
                if (!busy) {
                  setClosingPosition(null);
                }
              }}
              onConfirm={() => {
                const target = closingPosition;
                setClosingPosition(null);
                void closePosition(target);
              }}
            >
              <p>
                Closing {positionLabel(closingPosition)} ends the position
                effective today. Existing assignments and reporting history stay
                available.
              </p>
            </ConfirmDialog>
          )}
        </>
      )}
    </section>
  );
}

export default WorkforcePositionsPage;
