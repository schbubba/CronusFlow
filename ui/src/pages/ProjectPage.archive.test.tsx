import { describe, expect, it, vi } from 'vitest';
import { act, fireEvent, screen, waitFor } from '@testing-library/react';
import { reply } from '../test/reply';
import { detail, renderPage, stubFetch } from './projectPageTestSupport';

describe('ProjectPage', () => {
  it('names the runs that block an archive', async () => {
    stubFetch({
      '/api/projects/project_1/archive': new Response(
        JSON.stringify({
          error: 'Project has active runs, so it cannot be archived.',
          blockingRunIds: ['run_a', 'run_b'],
        }),
        { status: 409, headers: { 'Content-Type': 'application/json' } },
      ),
    });

    renderPage();

    fireEvent.click(await screen.findByText('Archive project'));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'cannot be archived',
    );
    expect(screen.getByRole('link', { name: 'run_a' })).toHaveAttribute(
      'href',
      '/runs/run_a',
    );
    expect(screen.getByRole('link', { name: 'run_b' })).toHaveAttribute(
      'href',
      '/runs/run_b',
    );
    fireEvent.click(screen.getByRole('button', { name: 'Reload project' }));
    await waitFor(() =>
      expect(screen.queryByRole('alert')).not.toBeInTheDocument(),
    );
  });

  it('hides archive from a session without admin scope', async () => {
    const fetchMock = stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'tablet',
        scopes: ['read', 'run'],
        kind: 'device',
      },
    });

    renderPage();

    expect(await screen.findByText('First project')).toBeInTheDocument();
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith('/api/auth/me', expect.anything()),
    );
    expect(
      screen.queryByRole('button', { name: 'Archive project' }),
    ).not.toBeInTheDocument();
  });

  it('hides restore from a session without admin scope', async () => {
    const fetchMock = stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'tablet',
        scopes: ['read', 'run'],
        kind: 'device',
      },
      '/api/projects/project_1': { ...detail, status: 'archived' },
    });

    renderPage();

    expect(await screen.findByText('First project')).toBeInTheDocument();
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith('/api/auth/me', expect.anything()),
    );
    expect(
      screen.queryByRole('button', { name: 'Restore project' }),
    ).not.toBeInTheDocument();
  });

  it('lets an admin archive an active project', async () => {
    const fetchMock = stubFetch({
      '/api/projects/project_1/archive': { ...detail, status: 'archived' },
    });

    renderPage();

    fireEvent.click(await screen.findByRole('button', { name: 'Archive project' }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/projects/project_1/archive',
        expect.objectContaining({ method: 'POST' }),
      ),
    );
    expect(
      await screen.findByRole('button', { name: 'Restore project' }),
    ).toBeInTheDocument();
  });

  it('lets an admin restore an archived project', async () => {
    const fetchMock = stubFetch({
      '/api/projects/project_1': { ...detail, status: 'archived' },
      '/api/projects/project_1/restore': { ...detail, status: 'active' },
    });

    renderPage();

    fireEvent.click(await screen.findByRole('button', { name: 'Restore project' }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/projects/project_1/restore',
        expect.objectContaining({ method: 'POST' }),
      ),
    );
    expect(
      await screen.findByRole('button', { name: 'Archive project' }),
    ).toBeInTheDocument();
  });

  it('lets a read/run paired device export but not archive or restore', async () => {
    stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'tablet',
        scopes: ['read', 'run'],
        kind: 'device',
      },
    });

    renderPage();

    expect(await screen.findByRole('button', { name: 'Export project' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Archive project' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Restore project' })).not.toBeInTheDocument();
    expect(screen.getByText(/Archiving and restoring need admin access/)).toBeInTheDocument();
  });

  it('uses project permissions instead of the derived admin scope for archive controls', async () => {
    stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'contributor',
        scopes: ['read', 'run', 'admin'],
        permissions: [
          'project.read',
          'project.export',
          'artifact.read',
          'workflow.read',
          'project.connections.manage',
        ],
        kind: 'human',
      },
    });

    renderPage();

    expect(await screen.findByRole('button', { name: 'Export project' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Archive project' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Restore project' })).not.toBeInTheDocument();
    expect(
      screen.getByText(
        'Archiving and restoring needs the project.archive permission.',
      ),
    ).toBeInTheDocument();
  });

  it('hides archive controls when the credential lacks the admin scope', async () => {
    stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'readonly',
        scopes: ['read'],
        permissions: ['project.read', 'project.archive'],
        kind: 'token',
      },
    });

    renderPage();

    expect(
      await screen.findByRole('heading', { name: 'First project' }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Archive project' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Restore project' })).not.toBeInTheDocument();
    expect(screen.getByText(/Archiving and restoring need admin access/)).toBeInTheDocument();
  });

  it('retries an archive error that has no blocking runs', async () => {
    const base = stubFetch();
    let fail = true;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === '/api/projects/project_1/archive' && init?.method === 'POST') {
        if (fail) {
          fail = false;
          return Promise.resolve(
            reply({ error: 'Archive failed.' }, 500, { 'X-Request-Id': 'req_archive' }),
          );
        }
        return Promise.resolve(reply({ ...detail, status: 'archived' }));
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Archive project' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Archive failed.');
    expect(alert).toHaveTextContent('req_archive');
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(
      await screen.findByRole('button', { name: 'Restore project' }),
    ).toBeInTheDocument();
  });

  it('sends If-Match for archive and guards duplicate clicks', async () => {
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

    const archive = await screen.findByRole('button', { name: 'Archive project' });
    fireEvent.click(archive);
    expect(await screen.findByRole('button', { name: 'Archiving…' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Archiving…' }));

    const archiveCalls = fetchMock.mock.calls.filter(
      ([url, init]) =>
        String(url) === '/api/projects/project_1/archive' &&
        init?.method === 'POST',
    );
    expect(archiveCalls).toHaveLength(1);
    expect(archiveCalls[0][1]?.headers).toEqual(
      expect.objectContaining({ 'If-Match': '"project_1-a"' }),
    );

    await act(async () => {
      resolveArchive?.(
        reply({ ...detail, status: 'archived' }, 200, {
          ETag: '"project_1-b"',
        }),
      );
    });
    expect(
      await screen.findByRole('button', { name: 'Restore project' }),
    ).toBeInTheDocument();
  });

  it('sends If-Match for restore and guards duplicate clicks', async () => {
    let resolveRestore: ((value: Response) => void) | undefined;
    const base = stubFetch();
    const archived = { ...detail, status: 'archived' };
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1' && (!init || !init.method)) {
          return Promise.resolve(
            reply(archived, 200, { ETag: '"project_1-a"' }),
          );
        }
        if (url === '/api/projects/project_1/restore') {
          return new Promise<Response>((resolve) => {
            resolveRestore = resolve;
          });
        }
        return base(input);
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const restore = await screen.findByRole('button', { name: 'Restore project' });
    fireEvent.click(restore);
    expect(await screen.findByRole('button', { name: 'Restoring…' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Restoring…' }));

    const restoreCalls = fetchMock.mock.calls.filter(
      ([url, init]) =>
        String(url) === '/api/projects/project_1/restore' &&
        init?.method === 'POST',
    );
    expect(restoreCalls).toHaveLength(1);
    expect(restoreCalls[0][1]?.headers).toEqual(
      expect.objectContaining({ 'If-Match': '"project_1-a"' }),
    );

    await act(async () => {
      resolveRestore?.(
        reply(detail, 200, { ETag: '"project_1-b"' }),
      );
    });
    expect(
      await screen.findByRole('button', { name: 'Archive project' }),
    ).toBeInTheDocument();
  });

  it('shows a stale archive conflict with a reload action', async () => {
    let reads = 0;
    const base = stubFetch();
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1' && (!init || !init.method)) {
          reads += 1;
          return Promise.resolve(
            reply(reads === 1 ? detail : { ...detail, name: 'Server project' }, 200, {
              ETag: reads === 1 ? '"project_1-a"' : '"project_1-b"',
            }),
          );
        }
        if (url === '/api/projects/project_1/archive') {
          return Promise.resolve(
            reply({ error: 'The project changed since you read it.' }, 412, {
              'X-Request-Id': 'req_stale_archive',
            }),
          );
        }
        return base(input);
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();
    fireEvent.click(
      await screen.findByRole('button', { name: 'Archive project' }),
    );

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('changed since you opened it');
    fireEvent.click(screen.getByRole('button', { name: 'Reload project' }));
    expect(
      await screen.findByRole('heading', { name: 'Server project' }),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.queryByRole('alert')).not.toBeInTheDocument(),
    );
  });
});
