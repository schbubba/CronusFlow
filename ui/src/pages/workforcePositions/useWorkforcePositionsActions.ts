import type { FormEvent } from 'react';
import {
  api,
  type JobVersion,
  type Position,
  type PositionAssignment,
  type ReportingLine,
} from '../../api/client';
import { errorState } from '../../components/shared/Feedback';
import { memberName, todayDate } from '../../components/workforce/shared';
import type { WorkforcePositionsData } from './useWorkforcePositionsData';

const assignmentTypes = ['primary', 'temporary', 'acting', 'concurrent', 'deputy'];
const relationshipTypes = ['administrative', 'functional', 'dotted'];

export function useWorkforcePositionsActions(
  organizationId: string,
  data: WorkforcePositionsData,
) {
  const {
    alive,
    jobDefinitions,
    positions,
    selectedPosition,
    selectedJobDefinitionId,
    setSelectedJobDefinitionId,
    versions,
    selectedJobVersionId,
    jobCode,
    setJobCode,
    jobFamily,
    setJobFamily,
    versionNo,
    versionTitle,
    setVersionTitle,
    versionLevel,
    setVersionLevel,
    versionEffectiveFrom,
    versionSummary,
    setVersionSummary,
    versionDuties,
    setVersionDuties,
    positionUnitId,
    positionCode,
    setPositionCode,
    positionTitleOverride,
    setPositionTitleOverride,
    positionHeadcount,
    positionEffectiveFrom,
    holderKind,
    holderId,
    setHolderId,
    assignmentType,
    assignmentStartDate,
    assignmentNotes,
    setAssignmentNotes,
    reportsToPositionId,
    setReportsToPositionId,
    relationshipType,
    relationshipEffectiveFrom,
    members,
    agents,
    units,
    vacancies,
    setBusy,
    setMutationError,
    setNotice,
    loadAll,
    loadVersions,
    loadPositionDetails,
    setSelectedPositionId,
  } = data;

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

  return {
    assignmentTypes,
    relationshipTypes,
    createJobDefinition,
    createJobVersion,
    publishVersion,
    createPosition,
    closePosition,
    createAssignment,
    endAssignment,
    transitionAssignment,
    createReportingRelationship,
    applyVacancyDate,
    capacityPositions,
    activeVersions,
    unitName,
    positionLabel,
    positionByCode,
    describeReportee,
    describeManager,
    holderOptions,
    selectedVacancy,
  };
}

export type WorkforcePositionsActions = ReturnType<
  typeof useWorkforcePositionsActions
>;

export type WorkforcePositionsModel = WorkforcePositionsData &
  WorkforcePositionsActions;
