import { useCallback, useEffect, useRef, useState } from 'react';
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
} from '../../api/client';
import { errorState, type ErrorState } from '../../components/shared/Feedback';
import { flattenUnitTree } from '../../lib/organizationStructure';
import {
  beginRequest,
  cancelRequest,
  isRequestCurrent,
  settleRelations,
} from '../../lib/relationLoad';
import { todayDate } from '../../components/workforce/shared';

export function useWorkforcePositionsData(
  organizationId: string,
  canRead: boolean,
  canManage: boolean,
  has: (permission: string) => boolean,
) {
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
    cancelRequest(detailRequestId);
    cancelRequest(loadRequestId);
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
    const requestId = beginRequest(loadRequestId);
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
      if (!isRequestCurrent(alive, loadRequestId, requestId)) {
        return;
      }
      const reportingLoad = await settleRelations(
        positionResult.positions,
        async (position) => {
          const result = await api.positionReportingRelationships(
            organizationId,
            position.positionId,
          );
          return result.reportingRelationships.map((relationship) => ({
            positionId: position.positionId,
            relationship,
          }));
        },
        (position) => position.positionId,
      );
      if (!isRequestCurrent(alive, loadRequestId, requestId)) {
        return;
      }
      const positionReportingEntries: {
        positionId: string;
        relationship: PositionReportingRelationship;
      }[] = reportingLoad.entries.flatMap(({ value }) => value);
      setJobDefinitions(jobResult.jobDefinitions);
      setPositions(positionResult.positions);
      setPositionReportingChart(positionReportingEntries);
      setReportingChartError(
        reportingLoad.hasErrors ? errorState(reportingLoad.firstError) : null,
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
      if (isRequestCurrent(alive, loadRequestId, requestId)) {
        setLoadError(errorState(cause));
      }
    } finally {
      if (isRequestCurrent(alive, loadRequestId, requestId)) {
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
      const requestId = beginRequest(detailRequestId);
      setDetailsLoading(true);
      setDetailsError(null);
      setAssignments([]);
      setPositionReporting([]);
      try {
        const [assignmentResult, reportingResult] = await Promise.all([
          api.positionAssignments(organizationId, positionId, true),
          api.positionReportingRelationships(organizationId, positionId),
        ]);
        if (isRequestCurrent(alive, detailRequestId, requestId)) {
          setAssignments(assignmentResult.assignments);
          setPositionReporting(reportingResult.reportingRelationships);
        }
      } catch (cause) {
        if (isRequestCurrent(alive, detailRequestId, requestId)) {
          setDetailsError(errorState(cause));
        }
      } finally {
        if (isRequestCurrent(alive, detailRequestId, requestId)) {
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
      cancelRequest(detailRequestId);
      setDetailsLoading(false);
      setDetailsError(null);
      setAssignments([]);
      setPositionReporting([]);
    }
  }, [loadPositionDetails, selectedPositionId]);

  return {
    organizationId,
    canManage,
    alive,
    jobDefinitions,
    setJobDefinitions,
    positions,
    setPositions,
    vacancies,
    setVacancies,
    reportingLines,
    setReportingLines,
    members,
    setMembers,
    agents,
    setAgents,
    units,
    setUnits,
    loading,
    setLoading,
    loadError,
    setLoadError,
    mutationError,
    setMutationError,
    notice,
    setNotice,
    busy,
    setBusy,
    selectedJobDefinitionId,
    setSelectedJobDefinitionId,
    versions,
    setVersions,
    versionsLoading,
    setVersionsLoading,
    selectedJobVersionId,
    setSelectedJobVersionId,
    jobCode,
    setJobCode,
    jobFamily,
    setJobFamily,
    versionNo,
    setVersionNo,
    versionTitle,
    setVersionTitle,
    versionLevel,
    setVersionLevel,
    versionEffectiveFrom,
    setVersionEffectiveFrom,
    versionSummary,
    setVersionSummary,
    versionDuties,
    setVersionDuties,
    positionUnitId,
    setPositionUnitId,
    positionCode,
    setPositionCode,
    positionTitleOverride,
    setPositionTitleOverride,
    positionHeadcount,
    setPositionHeadcount,
    positionEffectiveFrom,
    setPositionEffectiveFrom,
    vacancyAsOf,
    setVacancyAsOf,
    selectedPositionId,
    setSelectedPositionId,
    assignments,
    setAssignments,
    positionReporting,
    setPositionReporting,
    positionReportingChart,
    setPositionReportingChart,
    reportingChartError,
    setReportingChartError,
    closingPosition,
    setClosingPosition,
    detailsLoading,
    setDetailsLoading,
    detailsError,
    setDetailsError,
    holderKind,
    setHolderKind,
    holderId,
    setHolderId,
    assignmentType,
    setAssignmentType,
    assignmentStartDate,
    setAssignmentStartDate,
    assignmentNotes,
    setAssignmentNotes,
    reportsToPositionId,
    setReportsToPositionId,
    relationshipType,
    setRelationshipType,
    relationshipEffectiveFrom,
    setRelationshipEffectiveFrom,
    loadAll,
    loadVersions,
    loadPositionDetails,
    selectedPosition,
  };
}

export type WorkforcePositionsData = ReturnType<
  typeof useWorkforcePositionsData
>;
