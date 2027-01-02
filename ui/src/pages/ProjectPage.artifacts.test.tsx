import { describe, expect, it, vi } from 'vitest';
import { fireEvent, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { versionOne, versionTwo, contentLink, versionDetail, artifactsUrl, page, renderPage, stubFetch } from './projectPageTestSupport';

describe('ProjectPage', () => {
  it('exports the project, shows completion, lineage and one download action', async () => {
    const fetchMock = stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne],
        },
      ]),
      '/api/projects/project_1/exports': {
        exportId: 'export-1',
        projectId: 'project_1',
        fileName: 'first-project.md',
        mediaType: 'text/markdown; charset=utf-8',
        sizeBytes: 124,
        createdAt: '2026-12-14T00:00:00Z',
        downloadUrl: '/api/exports/export-1',
      },
    });

    renderPage();
    const format = await screen.findByLabelText('Format');
    expect(format).toHaveValue('markdown');
    expect(format).toHaveDisplayValue('Markdown document (.md)');
    fireEvent.click(screen.getByRole('button', { name: 'Export project' }));

    expect(await screen.findByText('Export completed')).toBeInTheDocument();
    const completion = screen.getByText('Export completed').closest('.export-complete');
    expect(completion).toHaveTextContent(/first-project\.md/);
    expect(completion).toHaveTextContent(/Markdown document \(\.md\)/);
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/projects/project_1/exports',
      expect.objectContaining({ method: 'POST' }),
    );
    const downloads = screen.getAllByRole('link', { name: 'Download export' });
    expect(downloads).toHaveLength(1);
    expect(downloads[0]).toHaveAttribute('href', '/api/exports/export-1');
    expect(downloads[0]).toHaveAttribute('download', 'first-project.md');
    expect(
      screen.getByRole('link', { name: 'outline@1' }),
    ).toHaveAttribute(
      'href',
      '/artifacts?project=project_1&artifact=outline&version=1',
    );
    expect(screen.getByRole('link', { name: 'Run run_inside' })).toHaveAttribute(
      'href',
      '/runs/run_inside',
    );
  });

  it('retries a failed export from the error notice', async () => {
    const base = stubFetch();
    let fail = true;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === '/api/projects/project_1/exports' && init?.method === 'POST') {
        if (fail) {
          fail = false;
          return Promise.resolve(
            reply({ error: 'Export failed.' }, 500, { 'X-Request-Id': 'req_export' }),
          );
        }
        return Promise.resolve(
          reply({
            exportId: 'export-1',
            projectId: 'project_1',
            fileName: 'first-project.md',
            mediaType: 'text/markdown',
            sizeBytes: 12,
            createdAt: '2026-12-14T00:00:00Z',
            downloadUrl: '/api/exports/export-1',
          }),
        );
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Export project' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Export failed.');
    expect(alert).toHaveTextContent('req_export');
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByText('Export completed')).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(
        ([url]) => String(url) === '/api/projects/project_1/exports',
      ),
    ).toHaveLength(2);
  });

  it('shows an empty artifact state', async () => {
    stubFetch();

    renderPage();

    expect(await screen.findByText(/No artifacts yet/)).toBeInTheDocument();
  });

  it('groups artifact families by version', async () => {
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne, versionTwo],
        },
        {
          artifactId: 'draft',
          artifactType: 'step-output',
          versions: [{ ...versionOne, artifactId: 'draft' }],
        },
      ]),
    });

    renderPage();

    expect(await screen.findByRole('heading', { name: /outline/ })).toBeInTheDocument();
    expect(await screen.findByRole('heading', { name: /draft/ })).toBeInTheDocument();
    expect(screen.getAllByText('Version 1')).toHaveLength(2);
    expect(screen.getByText('Version 2')).toBeInTheDocument();
    expect(screen.getByText(/Showing 3 of 3 artifact versions/)).toBeInTheDocument();
  });

  it('loads older artifact pages', async () => {
    stubFetch({
      [artifactsUrl]: page(
        [
          {
            artifactId: 'outline',
            artifactType: 'step-output',
            versions: [versionOne],
          },
        ],
        true,
        2,
      ),
      '/api/projects/project_1/artifacts?limit=200&offset=1': page(
        [
          {
            artifactId: 'outline',
            artifactType: 'step-output',
            versions: [versionTwo],
          },
        ],
        false,
        2,
      ),
    });

    renderPage();

    expect(await screen.findByText('Version 1')).toBeInTheDocument();
    expect(screen.getByText(/Showing 1 of 2 artifact versions/)).toBeInTheDocument();
    fireEvent.click(screen.getByText('Load older versions'));

    expect(await screen.findByText('Version 2')).toBeInTheDocument();
    expect(screen.getByText(/Showing 2 of 2 artifact versions/)).toBeInTheDocument();
    expect(screen.queryByText('Load older versions')).not.toBeInTheDocument();
  });

  it('opens a version and compares it with its parent', async () => {
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne, versionTwo],
        },
      ]),
      '/api/artifacts/outline/versions/2?projectId=project_1': versionDetail,
      [contentLink]: () =>
        new Response('{"title":"B"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      '/api/artifacts/outline/versions/1/content?projectId=project_1': () =>
        new Response('{"title":"A"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
    });

    renderPage();

    fireEvent.click(await screen.findByText('Version 2'));
    expect(await screen.findByText('outline@2')).toBeInTheDocument();
    expect(
      await screen.findByText(
        (_, element) =>
          element?.tagName === 'PRE' &&
          Boolean(element.textContent?.includes('"title": "B"')),
      ),
    ).toBeInTheDocument();
    fireEvent.click(screen.getByText('Compare versions'));

    const diff = await screen.findByRole('list', { name: 'Line diff' });
    expect(diff).toHaveTextContent('"title": "A"');
    expect(diff).toHaveTextContent('"title": "B"');
  });

  it('focuses and scrolls the selected artifact detail and keeps it in view on another selection', async () => {
    const versionOneLink =
      '/api/artifacts/outline/versions/1/content?projectId=project_1';
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne, versionTwo],
        },
      ]),
      '/api/artifacts/outline/versions/2?projectId=project_1': versionDetail,
      '/api/artifacts/outline/versions/1?projectId=project_1': {
        ...versionOne,
        parents: [],
        children: [],
        contentLink: versionOneLink,
        diffLink: null,
      },
      [contentLink]: () =>
        new Response('{"title":"B"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      [versionOneLink]: () =>
        new Response('{"title":"A"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
    });
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches: false })),
    );
    const scrollIntoView = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrollIntoView;
    try {
      renderPage();

      expect(await screen.findByText('Version 2')).toBeInTheDocument();
      expect(document.activeElement).toBe(document.body);
      expect(scrollIntoView).not.toHaveBeenCalled();

      fireEvent.click(screen.getByRole('button', { name: 'Version 2' }));
      const region = await screen.findByRole('region', {
        name: 'Artifact detail',
      });
      await waitFor(() => expect(region).toHaveFocus());
      expect(region).toHaveAttribute('tabindex', '-1');
      expect(scrollIntoView).toHaveBeenCalledWith({
        block: 'start',
        behavior: 'smooth',
      });
      expect(
        await screen.findByRole('heading', { name: 'outline@2' }),
      ).toBeInTheDocument();

      scrollIntoView.mockClear();
      fireEvent.click(screen.getByRole('button', { name: 'Version 1' }));
      await waitFor(() =>
        expect(scrollIntoView).toHaveBeenCalledWith({
          block: 'start',
          behavior: 'smooth',
        }),
      );
      expect(
        screen.getByRole('region', { name: 'Artifact detail' }),
      ).toBe(region);
      expect(document.activeElement).toBe(region);
      expect(
        await screen.findByRole('heading', { name: 'outline@1' }),
      ).toBeInTheDocument();

      await userEvent.tab();
      expect(screen.getByRole('link', { name: 'Download' })).toHaveFocus();
    } finally {
      if (original) {
        Element.prototype.scrollIntoView = original;
      } else {
        Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
      }
    }
  });

  it('retries failed artifact detail and diff requests', async () => {
    const base = stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne, versionTwo],
        },
      ]),
      [contentLink]: () =>
        new Response('{"title":"B"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
    });
    let failDetail = true;
    let failDiff = true;
    const baselineContent =
      '/api/artifacts/outline/versions/1/content?projectId=project_1';
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/artifacts/outline/versions/2?projectId=project_1') {
        if (failDetail) {
          failDetail = false;
          return Promise.resolve(
            reply({ error: 'Detail failed.' }, 500, { 'X-Request-Id': 'req_detail' }),
          );
        }
        return Promise.resolve(reply(versionDetail));
      }
      if (url === baselineContent) {
        if (failDiff) {
          failDiff = false;
          return Promise.resolve(
            reply({ error: 'Diff failed.' }, 500, { 'X-Request-Id': 'req_diff' }),
          );
        }
        return Promise.resolve(
          new Response('{"title":"A"}', {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          }),
        );
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();
    fireEvent.click(await screen.findByText('Version 2'));

    const detailAlert = await screen.findByRole('alert');
    expect(detailAlert).toHaveTextContent('Detail failed.');
    expect(detailAlert).toHaveTextContent('req_detail');
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('outline@2')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Compare versions' }));
    const diffAlert = await screen.findByRole('alert');
    expect(diffAlert).toHaveTextContent('Diff failed.');
    expect(diffAlert).toHaveTextContent('req_diff');
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    const diff = await screen.findByRole('list', { name: 'Line diff' });
    expect(diff).toHaveTextContent('"title": "A"');
    expect(diff).toHaveTextContent('"title": "B"');
  });

  it('shows a preview error and retries the content request', async () => {
    const base = stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionTwo],
        },
      ]),
      '/api/artifacts/outline/versions/2?projectId=project_1': versionDetail,
    });
    let failPreview = true;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input) === contentLink) {
        if (failPreview) {
          failPreview = false;
          return Promise.resolve(
            reply({ error: 'Preview failed.' }, 500, { 'X-Request-Id': 'req_preview' }),
          );
        }
        return Promise.resolve(
          new Response('{"title":"B"}', {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          }),
        );
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();
    fireEvent.click(await screen.findByText('Version 2'));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Preview failed.');
    expect(alert).toHaveTextContent('req_preview');
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(
      await screen.findByText(
        (_, element) =>
          element?.tagName === 'PRE' &&
          Boolean(element.textContent?.includes('"title": "B"')),
      ),
    ).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(([url]) => String(url) === contentLink),
    ).toHaveLength(2);
  });

  it('says when the first version has no parent', async () => {
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne],
        },
      ]),
      '/api/artifacts/outline/versions/1?projectId=project_1': {
        ...versionOne,
        parents: [],
        children: [],
        contentLink: '/api/artifacts/outline/versions/1/content?projectId=project_1',
        diffLink: null,
      },
    });

    renderPage();

    fireEvent.click(await screen.findByText('Version 1'));
    expect(
      await screen.findByText(/This is the first version/),
    ).toBeInTheDocument();
    expect(screen.queryByText('Compare with parent')).not.toBeInTheDocument();
  });
});
