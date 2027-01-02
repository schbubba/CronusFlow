import { request } from './http';
import { orgPath, query, type FailureFree } from './workforceApi.helpers';
import type {
  JobDefinition,
  JobVersion,
  Position,
  PositionAssignment,
  PositionReportingRelationship,
  PositionVacancy,
  ReportingLine,
} from './workforceApi.types';

export const workforceJobsPositionsApi = {
  jobDefinitions: (organizationId: string) =>
    request<FailureFree & { jobDefinitions: JobDefinition[] }>(
      `${orgPath(organizationId)}/workforce/job-definitions`,
    ),

  createJobDefinition: (
    organizationId: string,
    body: { code: string; jobFamily?: string | null },
  ) =>
    request<JobDefinition>(
      `${orgPath(organizationId)}/workforce/job-definitions`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  jobDefinitionVersions: (organizationId: string, jobDefinitionId: string) =>
    request<FailureFree & { jobDefinitionId?: string; versions: JobVersion[] }>(
      `${orgPath(organizationId)}/workforce/job-definitions/${encodeURIComponent(jobDefinitionId)}/versions`,
    ),

  createJobVersion: (
    organizationId: string,
    jobDefinitionId: string,
    body: {
      versionNo: number;
      title: string;
      level?: string | null;
      summary?: string | null;
      qualifications?: string | null;
      effectiveFrom: string;
      effectiveTo?: string | null;
      duties?: string[];
    },
  ) =>
    request<JobVersion>(
      `${orgPath(organizationId)}/workforce/job-definitions/${encodeURIComponent(jobDefinitionId)}/versions`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  publishJobVersion: (
    organizationId: string,
    jobDefinitionId: string,
    jobVersionId: string,
    body: { expectedRowVersion: number },
  ) =>
    request<JobVersion>(
      `${orgPath(organizationId)}/workforce/job-definitions/${encodeURIComponent(jobDefinitionId)}/versions/${encodeURIComponent(jobVersionId)}/publish`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  positions: (
    organizationId: string,
    params: { asOf?: string; includeClosed?: boolean; unitId?: string } = {},
  ) =>
    request<FailureFree & { positions: Position[] }>(
      `${orgPath(organizationId)}/workforce/positions${query(params)}`,
    ),

  createPosition: (
    organizationId: string,
    body: {
      unitId: string;
      jobDefinitionId: string;
      jobVersionId: string;
      code: string;
      titleOverride?: string | null;
      levelOverride?: string | null;
      headcount: number;
      engagementTypesAllowed?: string | null;
      status?: string;
      effectiveFrom: string;
      effectiveTo?: string | null;
    },
  ) =>
    request<Position>(`${orgPath(organizationId)}/workforce/positions`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  closePosition: (
    organizationId: string,
    positionId: string,
    body: { effectiveTo: string; expectedRowVersion: number; reason?: string | null },
  ) =>
    request<Position>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/close`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  positionAssignments: (
    organizationId: string,
    positionId: string,
    includeEnded = true,
  ) =>
    request<FailureFree & { positionId?: string; assignments: PositionAssignment[] }>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/assignments${query({ includeEnded })}`,
    ),

  createPositionAssignment: (
    organizationId: string,
    positionId: string,
    body: {
      holderKind: string;
      humanMemberId?: string | null;
      agentId?: string | null;
      assignmentType: string;
      startDate: string;
      endDate?: string | null;
      notes?: string | null;
      status?: string;
    },
  ) =>
    request<PositionAssignment>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/assignments`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  endPositionAssignment: (
    organizationId: string,
    positionId: string,
    assignmentId: string,
    body: { endDate: string; expectedRowVersion: number },
  ) =>
    request<PositionAssignment>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/assignments/${encodeURIComponent(assignmentId)}/end`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  transitionPositionAssignment: (
    organizationId: string,
    assignmentId: string,
    action: 'activate' | 'cancel',
    body: { expectedRowVersion: number; reason?: string | null },
  ) =>
    request<PositionAssignment>(
      `${orgPath(organizationId)}/workforce/assignments/${encodeURIComponent(assignmentId)}/${action}`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  positionVacancies: (organizationId: string, asOf?: string) =>
    request<FailureFree & { asOf?: string; vacancies: PositionVacancy[] }>(
      `${orgPath(organizationId)}/workforce/positions/vacancies${query({ asOf })}`,
    ),

  positionReportingRelationships: (
    organizationId: string,
    positionId: string,
  ) =>
    request<FailureFree & { positionId?: string; reportingRelationships: PositionReportingRelationship[] }>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/reporting-relationships`,
    ),

  createPositionReportingRelationship: (
    organizationId: string,
    positionId: string,
    body: {
      reportsToPositionId: string;
      relationshipType: string;
      effectiveFrom: string;
      effectiveTo?: string | null;
    },
  ) =>
    request<PositionReportingRelationship>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/reporting-relationships`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  reportingLines: (organizationId: string, includeEnded = true) =>
    request<FailureFree & { reportingLines: ReportingLine[] }>(
      `${orgPath(organizationId)}/workforce/reporting-lines${query({ includeEnded })}`,
    ),
};
