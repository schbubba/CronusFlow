import { describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { detail, page, renderPage, ProjectSwitcher, stubFetch } from './projectPageTestSupport';

describe('ProjectPage', () => {
  it('uses the project run route', async () => {
    const fetchMock = stubFetch();

    renderPage();

    expect(await screen.findByText('First project')).toBeInTheDocument();
    expect(await screen.findByText('run_inside')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/projects/project_1/runs?limit=200&offset=0',
      expect.anything(),
    );
  });

  it('shows project approval deadlines and server overdue state', async () => {
    stubFetch({
      '/api/projects/project_1/approvals': [
        {
          runId: 'run_due',
          stepId: 'review',
          attempt: 1,
          ageSeconds: 3600,
          runLink: '/runs/run_due#step-review',
          approvalRoundId: 'apr_due',
          dueAt: '2026-12-14T03:00:00Z',
          timeZone: 'America/New_York',
          isOverdue: true,
        },
        {
          runId: 'run_later',
          stepId: 'review',
          attempt: 1,
          ageSeconds: 60,
          runLink: '/runs/run_later#step-review',
          approvalRoundId: 'apr_later',
          dueAt: '2026-12-15T03:00:00Z',
          timeZone: 'UTC',
          isOverdue: false,
        },
        {
          runId: 'run_none',
          stepId: 'review',
          attempt: 1,
          ageSeconds: 30,
          runLink: '/runs/run_none#step-review',
        },
      ],
    });

    renderPage();

    expect(
      await screen.findByText('3 pending approvals, oldest first.'),
    ).toBeInTheDocument();
    const section = screen.getByRole('region', { name: 'Approvals' });
    expect(within(section).getByText('Overdue')).toBeInTheDocument();
    expect(within(section).getAllByText(/Due /)).toHaveLength(2);
  });

  it('clears project state when navigating to a project whose load fails', async () => {
    const base = stubFetch();
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input).startsWith('/api/projects/project_2')) {
        return Promise.resolve(
          new Response(JSON.stringify({ error: 'Second project failed.' }), {
            status: 500,
            headers: {
              'Content-Type': 'application/json',
              'X-Request-Id': 'req_second',
            },
          }),
        );
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects/project_1']}>
        <Routes>
          <Route path="/projects/:projectId" element={<ProjectSwitcher />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText('First project')).toBeInTheDocument();
    expect(await screen.findByText('run_inside')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Next project' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Second project failed.');
    expect(alert).toHaveTextContent('req_second');
    expect(screen.queryByText('First project')).not.toBeInTheDocument();
    expect(screen.queryByText('run_inside')).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Approvals' })).not.toBeInTheDocument();
  });

  it('clears an old project action error when navigating to another project', async () => {
    stubFetch({
      '/api/projects/project_1/archive': new Response(
        JSON.stringify({ error: 'Archive failed.' }),
        {
          status: 500,
          headers: {
            'Content-Type': 'application/json',
            'X-Request-Id': 'req_archive',
          },
        },
      ),
      '/api/projects/project_2': {
        ...detail,
        projectId: 'project_2',
        name: 'Second project',
      },
      '/api/projects/project_2/runs?limit=200&offset=0': [],
      '/api/projects/project_2/approvals': [],
      '/api/projects/project_2/artifacts?limit=200&offset=0': page([]),
    });

    render(
      <MemoryRouter initialEntries={['/projects/project_1']}>
        <Routes>
          <Route path="/projects/:projectId" element={<ProjectSwitcher />} />
        </Routes>
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByRole('button', { name: 'Archive project' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Archive failed.');
    expect(alert).toHaveTextContent('req_archive');

    fireEvent.click(screen.getByRole('button', { name: 'Next project' }));
    expect(await screen.findByRole('heading', { name: 'Second project' })).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.queryByText('First project')).not.toBeInTheDocument();
  });

  it('keeps new project controls usable when navigating during an archive request', async () => {
    let resolveArchive: ((value: Response) => void) | undefined;
    const base = stubFetch({
      '/api/projects/project_2': {
        ...detail,
        projectId: 'project_2',
        name: 'Second project',
      },
      '/api/projects/project_2/runs?limit=200&offset=0': [],
      '/api/projects/project_2/approvals': [],
      '/api/projects/project_2/artifacts?limit=200&offset=0': page([]),
    });
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === '/api/projects/project_1/archive' && init?.method === 'POST') {
        return new Promise<Response>((resolve) => {
          resolveArchive = resolve;
        });
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects/project_1']}>
        <Routes>
          <Route path="/projects/:projectId" element={<ProjectSwitcher />} />
        </Routes>
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByRole('button', { name: 'Archive project' }));
    expect(await screen.findByRole('button', { name: 'Archiving…' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Next project' }));

    expect(
      await screen.findByRole('heading', { name: 'Second project' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Archive project' })).toBeEnabled();
    expect(
      await screen.findByRole('button', { name: 'Export project' }),
    ).toBeEnabled();

    await act(async () => {
      resolveArchive?.(reply({ ...detail, status: 'archived' }));
    });
    expect(screen.getByRole('button', { name: 'Archive project' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Restore project' })).not.toBeInTheDocument();
  });

  it('hides empty project sections when the project load fails', async () => {
    stubFetch({
      '/api/projects/project_1': new Response(
        JSON.stringify({ error: 'Project failed.' }),
        {
          status: 500,
          headers: {
            'Content-Type': 'application/json',
            'X-Request-Id': 'req_project',
          },
        },
      ),
    });

    renderPage();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Project failed.');
    expect(alert).toHaveTextContent('req_project');
    expect(screen.queryByText('No approvals are waiting.')).not.toBeInTheDocument();
    expect(screen.queryByText(/No runs in this project yet/)).not.toBeInTheDocument();
    expect(screen.queryByText(/No artifacts yet/)).not.toBeInTheDocument();
  });

  it('shows the project sections in order with empty uploads', async () => {
    stubFetch();

    renderPage();

    expect(await screen.findByRole('heading', { name: 'Overview' })).toBeInTheDocument();
    expect(await screen.findByText('Export gate: Ready')).toBeInTheDocument();
    const headings = screen
      .getAllByRole('heading', { level: 2 })
      .map((heading) => heading.textContent);
    expect(headings).toEqual([
      'Overview',
      'Connections',
      'Uploads',
      'Runs',
      'Approvals',
      'Milestones',
      'Deliverables',
      'Export',
      'QA review',
      'Reports',
      'Artifacts',
    ]);
    expect(
      screen.getByRole('link', { name: 'Open project reports' }),
    ).toHaveAttribute(
      'href',
      `/projects/${encodeURIComponent('project_1')}#project-reports`,
    );
    expect(await screen.findByText('No files uploaded yet.')).toBeInTheDocument();
  });

  it('edits the project name and description with its ETag', async () => {
    const updated = {
      ...detail,
      name: 'Renamed project',
      description: 'A new description.',
      updatedAt: '2026-12-14T00:00:00Z',
    };
    let reads = 0;
    const base = stubFetch();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/projects/project_1' && (!init || !init.method)) {
        reads += 1;
        return Promise.resolve(reply(detail, 200, { ETag: '"project_1-a"' }));
      }
      if (url === '/api/projects/project_1' && init?.method === 'PATCH') {
        return Promise.resolve(
          reply(updated, 200, { ETag: '"project_1-b"' }),
        );
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const name = (await screen.findByLabelText('Name')) as HTMLInputElement;
    expect(name.value).toBe('First project');
    fireEvent.change(name, { target: { value: '  Renamed project  ' } });
    fireEvent.change(screen.getByLabelText('Description'), {
      target: { value: '  A new description.  ' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    expect(await screen.findByText('Project saved.')).toBeInTheDocument();
    expect(
      await screen.findByRole('heading', { name: 'Renamed project' }),
    ).toBeInTheDocument();
    const patch = fetchMock.mock.calls.find(
      ([url, init]) =>
        String(url) === '/api/projects/project_1' && init?.method === 'PATCH',
    );
    expect(patch?.[1]?.headers).toEqual(
      expect.objectContaining({ 'If-Match': '"project_1-a"' }),
    );
    expect(patch?.[1]?.body).toContain('"name":"Renamed project"');
    expect(patch?.[1]?.body).toContain('"description":"A new description."');
    expect(reads).toBe(1);
  });

  it('shows a stale edit conflict and reloads the project', async () => {
    const serverProject = {
      ...detail,
      name: 'Changed elsewhere',
      updatedAt: '2026-12-14T00:00:00Z',
    };
    let reads = 0;
    let patches = 0;
    const base = stubFetch();
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1' && (!init || !init.method)) {
          reads += 1;
          return Promise.resolve(
            reply(reads === 1 ? detail : serverProject, 200, {
              ETag: reads === 1 ? '"project_1-old"' : '"project_1-new"',
            }),
          );
        }
        if (url === '/api/projects/project_1' && init?.method === 'PATCH') {
          patches += 1;
          return Promise.resolve(
            reply(
              {
                error: 'The project changed since you read it. Reload and try again.',
              },
              412,
              { 'X-Request-Id': 'req_conflict' },
            ),
          );
        }
        return base(input);
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const name = (await screen.findByLabelText('Name')) as HTMLInputElement;
    fireEvent.change(name, { target: { value: 'Local name' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('changed since you opened it');
    expect(alert).toHaveTextContent('req_conflict');
    expect(patches).toBe(1);
    fireEvent.click(screen.getByRole('button', { name: 'Reload project' }));

    expect(
      await screen.findByRole('heading', { name: 'Changed elsewhere' }),
    ).toBeInTheDocument();
    await waitFor(() => expect(reads).toBe(2));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect((screen.getByLabelText('Name') as HTMLInputElement).value).toBe(
      'Changed elsewhere',
    );
  });

  it('keeps an unsaved edit draft when the project reloads', async () => {
    let resolveArchive: ((value: Response) => void) | undefined;
    const base = stubFetch();
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1' && (!init || !init.method)) {
          return Promise.resolve(
            reply(detail, 200, { ETag: '"project_1-a"' }),
          );
        }
        if (url === '/api/projects/project_1/archive') {
          return new Promise<Response>((resolve) => {
            resolveArchive = resolve;
          });
        }
        return base(input);
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const description = (await screen.findByLabelText(
      'Description',
    )) as HTMLTextAreaElement;
    fireEvent.change(description, { target: { value: 'My unsaved draft.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Archive project' }));
    await act(async () => {
      resolveArchive?.(
        reply(
          { ...detail, status: 'archived', updatedAt: '2026-12-14T00:00:00Z' },
          200,
          { ETag: '"project_1-b"' },
        ),
      );
    });

    expect(
      await screen.findByRole('button', { name: 'Restore project' }),
    ).toBeInTheDocument();
    expect(
      (screen.getByLabelText('Description') as HTMLTextAreaElement).value,
    ).toBe('My unsaved draft.');
  });

  it('hides edit and upload controls without run scope', async () => {
    stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'reader',
        scopes: ['read'],
        kind: 'device',
      },
    });
    renderPage();

    expect(await screen.findByRole('heading', { name: 'Overview' })).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getByText(/Uploading files needs run access/)).toBeInTheDocument(),
    );
    expect(screen.queryByLabelText('Name')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Choose file')).not.toBeInTheDocument();
  });

  it('provides section links for every project section and focuses the target heading', async () => {
    vi.stubGlobal('fetch', stubFetch());
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches: true })),
    );
    const scrollIntoView = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrollIntoView;
    try {
      renderPage();

      const nav = await screen.findByRole('navigation', {
        name: 'Project sections',
      });
      const sections = [
        ['Overview', 'project-overview'],
        ['Connections', 'project-connections'],
        ['Uploads', 'project-uploads'],
        ['Runs', 'project-runs'],
        ['Approvals', 'project-approvals'],
        ['Milestones', 'project-milestones'],
        ['Deliverables', 'project-deliverables'],
        ['Export', 'project-export-heading'],
        ['QA review', 'project-qa'],
        ['Reports', 'project-reports'],
        ['Artifacts', 'project-artifacts'],
      ] as const;
      expect(within(nav).getAllByRole('link')).toHaveLength(sections.length);
      for (const [label, id] of sections) {
        expect(within(nav).getByRole('link', { name: label })).toHaveAttribute(
          'href',
          `#${id}`,
        );
        expect(document.getElementById(id)).toHaveAttribute('tabindex', '-1');
      }

      await userEvent.click(
        within(nav).getByRole('link', { name: 'Artifacts' }),
      );
      expect(screen.getByRole('heading', { name: 'Artifacts' })).toHaveFocus();
      expect(scrollIntoView).toHaveBeenCalledWith({
        block: 'start',
        behavior: 'auto',
      });
    } finally {
      if (original) {
        Element.prototype.scrollIntoView = original;
      } else {
        Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
      }
    }
  });
});
