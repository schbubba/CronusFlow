import { afterEach, vi } from 'vitest';
import { render } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useNavigate } from 'react-router-dom';
import { reply } from '../test/reply';
import { ProjectPage } from './ProjectPage';

export const detail = {
  projectId: 'project_1',
  name: 'First project',
  description: 'One body of work.',
  status: 'active',
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
};

export const run = {
  runId: 'run_inside',
  workflowId: 'short-drama-episode',
  workflowVersion: '1.0.0',
  status: 'succeeded',
  error: null,
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
  projectId: 'project_1',
};

export const versionOne = {
  artifactId: 'outline',
  version: 1,
  artifactType: 'step-output',
  status: 'draft',
  contentHash: 'a'.repeat(64),
  runId: 'run_inside',
  stepId: 'outline',
  attempt: 1,
  mediaType: 'application/json',
  byteLength: 24,
  createdAt: '2026-12-13T00:00:00Z',
};

export const versionTwo = { ...versionOne, version: 2, contentHash: 'b'.repeat(64) };

export const contentLink =
  '/api/artifacts/outline/versions/2/content?projectId=project_1';

export const versionDetail = {
  ...versionTwo,
  parents: [{ artifactId: 'outline', version: 1, role: 'primary' }],
  children: [],
  contentLink,
  diffLink: '/api/artifacts/outline/versions/2/diff?projectId=project_1',
};

export const artifactsUrl = '/api/projects/project_1/artifacts?limit=200&offset=0';

export function page(families: unknown[], hasMore = false, total?: number) {
  const items = families as { versions: unknown[] }[];
  return {
    families,
    offset: 0,
    limit: 200,
    total: total ?? items.reduce((sum, family) => sum + family.versions.length, 0),
    hasMore,
  };
}

export function renderPage() {
  render(
    <MemoryRouter initialEntries={['/projects/project_1']}>
      <Routes>
        <Route path="/projects/:projectId" element={<ProjectPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

export function ProjectSwitcher() {
  const navigate = useNavigate();
  return (
    <>
      <button type="button" onClick={() => navigate('/projects/project_2')}>
        Next project
      </button>
      <ProjectPage />
    </>
  );
}

export function stubFetch(extra: Record<string, unknown> = {}) {
  const fetchMock = vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url in extra) {
      const value = extra[url];
      const resolved =
        typeof value === 'function'
          ? (value as () => unknown)()
          : value;
      return Promise.resolve(
        resolved instanceof Response ? resolved : reply(resolved),
      );
    }
    if (url === '/api/auth/me') {
      return Promise.resolve(
        reply({
          mode: 'Network',
          actor: 'owner',
          scopes: ['read', 'run', 'approve', 'admin'],
          kind: 'owner',
        }),
      );
    }
    if (url === '/api/projects/project_1') {
      return Promise.resolve(reply(detail));
    }
    if (url === '/api/projects/project_1/approvals') {
      return Promise.resolve(reply([]));
    }
    if (/^\/api\/projects\/project_[12]\/milestones\?limit=500$/.test(url)) {
      return Promise.resolve(reply([]));
    }
    if (/^\/api\/projects\/project_[12]\/deliverable-targets\?limit=500$/.test(url)) {
      return Promise.resolve(reply([]));
    }
    if (/^\/api\/projects\/project_[12]\/connections$/.test(url)) {
      return Promise.resolve(reply({ grants: [] }));
    }
    if (/^\/api\/projects\/project_[12]\/reporting\/catalog$/.test(url)) {
      return Promise.resolve(
        reply({
          catalog: {
            datasets: [],
            supportedBlocks: [
              'heading',
              'paragraph',
              'key_value',
              'metrics',
              'table',
              'image',
              'page_break',
              'lineage',
              'chart',
            ],
          },
          formats: ['xlsx', 'docx'],
        }),
      );
    }
    if (/^\/api\/projects\/project_[12]\/reporting\/definitions$/.test(url)) {
      return Promise.resolve(reply([]));
    }
    if (
      /^\/api\/projects\/project_[12]\/reporting\/generations\?limit=50$/.test(
        url,
      )
    ) {
      return Promise.resolve(reply([]));
    }
    if (
      /^\/api\/projects\/project_[12]\/reporting\/triggers\?limit=50$/.test(
        url,
      )
    ) {
      return Promise.resolve(reply([]));
    }
    if (url === '/api/connections') {
      return Promise.resolve(reply({ connections: [] }));
    }
    if (url === '/api/projects/project_1/runs?limit=200&offset=0') {
      return Promise.resolve(reply([run]));
    }
    if (url === artifactsUrl) {
      return Promise.resolve(reply(page([])));
    }
    if (/^\/api\/projects\/project_[12]\/qa\/status$/.test(url)) {
      const projectId = url.includes('project_2') ? 'project_2' : 'project_1';
      return Promise.resolve(
        reply({
          projectId,
          gate: { ready: true, blockers: [] },
          summary: {
            artifactFamilies: 1,
            approved: 1,
            rejected: 0,
            pending: 0,
            blockers: [],
          },
          reports: [],
        }),
      );
    }
    if (url === '/api/workflows/short-drama-episode/1.0.0') {
      return Promise.resolve(
        reply({
          id: 'short-drama-episode',
          name: 'Short-drama episode',
          version: '1.0.0',
          outputs: [],
        }),
      );
    }
    if (url.includes('/ratings?projectId=')) {
      return Promise.resolve(
        reply({ ratings: [], count: 0, average: null }),
      );
    }
    if (/^\/api\/projects\/[^/]+\/revisions$/.test(url)) {
      return Promise.resolve(reply({ revisions: [], count: 0 }));
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

