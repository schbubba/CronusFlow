import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { reply } from '../../test/reply';
import { SessionPermissionsProvider } from '../../lib/sessionPermissions';
import { ProjectMilestonesSection } from './ProjectMilestonesSection';
import { ProjectDeliverables } from './ProjectDeliverables';

const workflow = {
  id: 'statement-of-work',
  name: 'Statement of work',
  version: '1.0.0',
  outputs: [{ name: 'draft', model: 'models/draft.yaml', from: 'draft.text' }],
  models: [],
  steps: [],
};

const milestone = {
  milestoneId: 'ms_1',
  projectId: 'project_1',
  title: 'Kickoff',
  description: 'Launch detail',
  dueDate: '2026-12-31',
  timeZone: 'America/New_York',
  status: 'open',
  completedAt: null,
  version: 1,
  createdAt: '2026-12-20T00:00:00Z',
  updatedAt: '2026-12-20T00:00:00Z',
};

const target = {
  deliverableTargetId: 'pdt_1',
  projectId: 'project_1',
  workflowId: 'statement-of-work',
  workflowVersion: '1.0.0',
  outputName: 'draft',
  targetDate: '2026-12-31',
  timeZone: 'UTC',
  version: 1,
  createdAt: '2026-12-20T00:00:00Z',
  updatedAt: '2026-12-20T00:00:00Z',
};

function identity(canWrite: boolean) {
  return {
    mode: 'Network',
    actor: 'owner',
    scopes: canWrite ? ['read', 'run', 'approve', 'admin'] : ['read'],
    permissions: canWrite
      ? ['project.read', 'project.update']
      : ['project.read'],
    principalType: 'human',
  };
}

function renderWithPermissions(node: React.ReactNode, canWrite = true) {
  return render(
    <SessionPermissionsProvider identity={identity(canWrite)}>
      <MemoryRouter>{node}</MemoryRouter>
    </SessionPermissionsProvider>,
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('project dated record owner UI', () => {
  it('creates, completes and deletes a milestone with idempotency and ETag', async () => {
    let records = [milestone];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/projects/project_1/milestones?limit=500' && method === 'GET') {
        return Promise.resolve(reply(records));
      }
      if (url === '/api/projects/project_1/milestones' && method === 'POST') {
        const body = JSON.parse(String(init?.body));
        expect((init?.headers as Record<string, string>)['Idempotency-Key']).toBeTruthy();
        const created = {
          ...milestone,
          milestoneId: 'ms_2',
          title: body.title,
          dueDate: body.dueDate,
          timeZone: 'UTC',
        };
        records = [...records, created];
        return Promise.resolve(reply(created, 201, { ETag: '"ms_2-v1"' }));
      }
      if (url === '/api/projects/project_1/milestones/ms_1' && method === 'PATCH') {
        const body = JSON.parse(String(init?.body));
        const headers = init?.headers as Record<string, string>;
        expect(headers['If-Match']).toBe('"ms_1-v1"');
        expect(headers['Idempotency-Key']).toBeTruthy();
        const updated = { ...milestone, ...body, status: 'completed', version: 2 };
        records = records.map((item) =>
          item.milestoneId === 'ms_1' ? updated : item,
        );
        return Promise.resolve(reply(updated, 200, { ETag: '"ms_1-v2"' }));
      }
      if (url === '/api/projects/project_1/milestones/ms_1' && method === 'DELETE') {
        records = records.filter((item) => item.milestoneId !== 'ms_1');
        return Promise.resolve(reply(null, 204));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderWithPermissions(
      <ProjectMilestonesSection
        projectId="project_1"
        projectStatus="active"
      />,
    );

    expect(await screen.findByText('Kickoff')).toBeInTheDocument();
    expect(screen.getByText(/Due 2026-12-31 \(America\/New_York\)/)).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Milestone title'), {
      target: { value: 'Review' },
    });
    fireEvent.change(screen.getByLabelText('Milestone due date'), {
      target: { value: '2027-01-05' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Add milestone' }));
    expect(await screen.findByText('Review')).toBeInTheDocument();

    fireEvent.click(
      screen.getAllByRole('button', { name: 'Complete milestone' })[0],
    );
    await waitFor(() =>
      expect(screen.getByText(/completed · Due 2026-12-31/)).toBeInTheDocument(),
    );

    fireEvent.click(
      screen.getAllByRole('button', { name: 'Delete milestone' })[0],
    );
    fireEvent.click(screen.getByRole('button', { name: 'Confirm delete' }));
    await waitFor(() => expect(screen.queryByText('Kickoff')).not.toBeInTheDocument());
  });

  it('hides milestone write controls for a read-only session and archived project', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url.endsWith('/milestones?limit=500')) {
          return Promise.resolve(reply([milestone]));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );

    const { rerender } = renderWithPermissions(
      <ProjectMilestonesSection projectId="project_1" projectStatus="active" />,
      false,
    );
    expect(await screen.findByText('Kickoff')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add milestone' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete milestone' })).not.toBeInTheDocument();

    rerender(
      <SessionPermissionsProvider identity={identity(true)}>
        <MemoryRouter>
          <ProjectMilestonesSection projectId="project_1" projectStatus="archived" />
        </MemoryRouter>
      </SessionPermissionsProvider>,
    );
    expect(await screen.findByText('Kickoff')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add milestone' })).not.toBeInTheDocument();
  });

  it('edits and clears an existing deliverable target with ETag and idempotency', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/projects/project_1/deliverable-targets?limit=500') {
        return Promise.resolve(reply([target]));
      }
      if (url === '/api/workflows/statement-of-work/1.0.0') {
        return Promise.resolve(reply(workflow));
      }
      if (
        url === '/api/projects/project_1/deliverable-targets/pdt_1' &&
        method === 'PATCH'
      ) {
        const headers = init?.headers as Record<string, string>;
        expect(headers['If-Match']).toBe('"pdt_1-v1"');
        expect(headers['Idempotency-Key']).toBeTruthy();
        const body = JSON.parse(String(init?.body));
        return Promise.resolve(
          reply(
            { ...target, targetDate: body.targetDate, version: 2 },
            200,
            { ETag: '"pdt_1-v2"' },
          ),
        );
      }
      if (
        url === '/api/projects/project_1/deliverable-targets/pdt_1' &&
        method === 'DELETE'
      ) {
        return Promise.resolve(reply(null, 204));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderWithPermissions(
      <ProjectDeliverables
        projectId="project_1"
        projectStatus="active"
        runs={[]}
        artifacts={[]}
      />,
    );

    expect(await screen.findByText('Statement of work statement-of-work@1.0.0')).toBeInTheDocument();
    const date = await screen.findByLabelText('Target date for draft');
    expect(date).toHaveValue('2026-12-31');
    fireEvent.change(date, { target: { value: '2027-01-10' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save target for draft' }));
    await waitFor(() =>
      expect(screen.getByLabelText('Target date for draft')).toHaveValue('2027-01-10'),
    );

    fireEvent.click(screen.getByRole('button', { name: 'Clear target for draft' }));
    await waitFor(() =>
      expect(screen.getByRole('button', { name: 'Set target for draft' })).toBeInTheDocument(),
    );
  });

  it('adds a pre-run target from visible workflow catalog outputs', async () => {
    let targets: unknown[] = [];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/projects/project_1/deliverable-targets?limit=500') {
        return Promise.resolve(reply(targets));
      }
      if (url === '/api/workflows') {
        return Promise.resolve(
          reply({ packages: [{ id: 'statement-of-work', name: 'Statement of work', version: '1.0.0' }], diagnostics: [] }),
        );
      }
      if (url === '/api/workflows/statement-of-work/1.0.0') {
        return Promise.resolve(reply(workflow));
      }
      if (url === '/api/projects/project_1/deliverable-targets' && method === 'POST') {
        const body = JSON.parse(String(init?.body));
        expect((init?.headers as Record<string, string>)['Idempotency-Key']).toBeTruthy();
        expect(body.workflowId).toBe('statement-of-work');
        expect(body.outputName).toBe('draft');
        targets = [{ ...target, deliverableTargetId: 'pdt_new' }];
        return Promise.resolve(reply(targets[0], 201, { ETag: '"pdt_new-v1"' }));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderWithPermissions(
      <ProjectDeliverables
        projectId="project_1"
        projectStatus="active"
        runs={[]}
        artifacts={[]}
      />,
    );

    fireEvent.click(await screen.findByRole('button', { name: 'Add target' }));
    expect(await screen.findByLabelText('Workflow output')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('New target date'), {
      target: { value: '2027-01-20' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Save new target' }));
    expect(
      await screen.findByLabelText('Target date for draft'),
    ).toHaveValue('2026-12-31');
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/projects/project_1/deliverable-targets',
      expect.objectContaining({ method: 'POST' }),
    );
  });
});
