import { ifMatch, projectWithEtag, request, requestDetailed } from './http';
import { newIdempotencyKey } from './operations/shared';
import type {
  ExportFile,
  ProjectApproval,
  ProjectCreateRequest,
  ProjectDeliverableTarget,
  ProjectDeliverableTargetCreateRequest,
  ProjectDeliverableTargetUpdateRequest,
  ProjectDetail,
  ProjectMilestone,
  ProjectMilestoneCreateRequest,
  ProjectMilestoneUpdateRequest,
  ProjectSummary,
  ProjectUpdateRequest,
  ProjectWithEtag,
  UploadResult,
} from './types';

export type DatedRecordWrite<T> = {
  record: T | null;
  etag: string | null;
};

function writeHeaders(prefix: string, etag: string | null = null) {
  return {
    'Idempotency-Key': newIdempotencyKey(prefix),
    ...ifMatch(etag),
  };
}

async function datedWrite<T>(
  path: string,
  method: string,
  body: unknown,
  prefix: string,
  etag: string | null = null,
): Promise<DatedRecordWrite<T>> {
  const response = await requestDetailed<T | null>(path, {
    method,
    headers: writeHeaders(prefix, etag),
    ...(body === undefined ? {} : { body: JSON.stringify(body) }),
  });
  return {
    record: response.data as T | null,
    etag: response.etag,
  };
}

const enc = encodeURIComponent;
const milestonePath = (projectId: string) =>
  `/api/projects/${enc(projectId)}/milestones`;
const targetPath = (projectId: string) =>
  `/api/projects/${enc(projectId)}/deliverable-targets`;

export const projectsApi = {
  createExport: (projectId: string) =>
    request<ExportFile>(`/api/projects/${enc(projectId)}/exports`, {
      method: 'POST',
    }),

  listProjects: (includeArchived = false, limit = 50, offset = 0) =>
    request<ProjectSummary[]>(
      `/api/projects?includeArchived=${includeArchived}&limit=${limit}` +
        (offset > 0 ? `&offset=${offset}` : ''),
    ),

  getProject: (projectId: string): Promise<ProjectWithEtag> =>
    projectWithEtag(`/api/projects/${enc(projectId)}`),

  listProjectApprovals: (projectId: string) =>
    request<ProjectApproval[]>(
      `/api/projects/${enc(projectId)}/approvals`,
    ),

  listProjectMilestones: (projectId: string) =>
    request<ProjectMilestone[]>(`${milestonePath(projectId)}?limit=500`),

  createProjectMilestone: (
    projectId: string,
    requestBody: ProjectMilestoneCreateRequest,
  ) =>
    datedWrite<ProjectMilestone>(
      milestonePath(projectId),
      'POST',
      requestBody,
      'project-milestone',
    ),

  updateProjectMilestone: (
    projectId: string,
    milestoneId: string,
    requestBody: ProjectMilestoneUpdateRequest,
    etag: string | null,
  ) =>
    datedWrite<ProjectMilestone>(
      `${milestonePath(projectId)}/${enc(milestoneId)}`,
      'PATCH',
      requestBody,
      'project-milestone',
      etag,
    ),

  deleteProjectMilestone: (
    projectId: string,
    milestoneId: string,
    etag: string | null,
  ) =>
    datedWrite<never>(
      `${milestonePath(projectId)}/${enc(milestoneId)}`,
      'DELETE',
      undefined,
      'project-milestone',
      etag,
    ),

  listProjectDeliverableTargets: (projectId: string) =>
    request<ProjectDeliverableTarget[]>(`${targetPath(projectId)}?limit=500`),

  createProjectDeliverableTarget: (
    projectId: string,
    requestBody: ProjectDeliverableTargetCreateRequest,
  ) =>
    datedWrite<ProjectDeliverableTarget>(
      targetPath(projectId),
      'POST',
      requestBody,
      'project-deliverable-target',
    ),

  updateProjectDeliverableTarget: (
    projectId: string,
    targetId: string,
    requestBody: ProjectDeliverableTargetUpdateRequest,
    etag: string | null,
  ) =>
    datedWrite<ProjectDeliverableTarget>(
      `${targetPath(projectId)}/${enc(targetId)}`,
      'PATCH',
      requestBody,
      'project-deliverable-target',
      etag,
    ),

  deleteProjectDeliverableTarget: (
    projectId: string,
    targetId: string,
    etag: string | null,
  ) =>
    datedWrite<never>(
      `${targetPath(projectId)}/${enc(targetId)}`,
      'DELETE',
      undefined,
      'project-deliverable-target',
      etag,
    ),

  createProject: (project: ProjectCreateRequest) =>
    request<ProjectDetail>('/api/projects', {
      method: 'POST',
      body: JSON.stringify(project),
    }),

  updateProject: (
    projectId: string,
    project: ProjectUpdateRequest,
    etag: string | null = null,
  ): Promise<ProjectWithEtag> =>
    projectWithEtag(`/api/projects/${enc(projectId)}`, {
      method: 'PATCH',
      body: JSON.stringify(project),
      headers: ifMatch(etag),
    }),

  archiveProject: (projectId: string, etag: string | null = null) =>
    projectWithEtag(`/api/projects/${enc(projectId)}/archive`, {
      method: 'POST',
      headers: ifMatch(etag),
    }),

  restoreProject: (projectId: string, etag: string | null = null) =>
    projectWithEtag(`/api/projects/${enc(projectId)}/restore`, {
      method: 'POST',
      headers: ifMatch(etag),
    }),

  uploadProjectFile: (projectId: string, file: File | Blob) => {
    const form = new FormData();
    form.append('file', file);
    return request<UploadResult>(
      `/api/projects/${enc(projectId)}/uploads`,
      { method: 'POST', body: form },
    );
  },
};

export function projectDatedRecordEtag(id: string, version: number) {
  return `"${id}-v${version}"`;
}
