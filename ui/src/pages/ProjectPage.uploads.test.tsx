import { describe, expect, it, vi } from 'vitest';
import { act, fireEvent, screen } from '@testing-library/react';
import { reply } from '../test/reply';
import { detail, versionOne, artifactsUrl, page, renderPage, stubFetch } from './projectPageTestSupport';

describe('ProjectPage', () => {
  it('shows uploaded files without filesystem paths', async () => {
    stubFetch({
      [artifactsUrl]: page(
        [
          {
            artifactId: 'a'.repeat(64),
            artifactType: 'upload',
            versions: [
              {
                ...versionOne,
                artifactId: 'a'.repeat(64),
                artifactType: 'upload',
                runId: 'a'.repeat(64),
                stepId: '',
                attempt: 0,
                mediaType: 'text/markdown',
                byteLength: 2048,
                contentHash: 'a'.repeat(64),
                fileName: 'brief.md',
              },
            ],
          },
          {
            artifactId: 'outline',
            artifactType: 'step-output',
            versions: [versionOne],
          },
        ],
        false,
        2,
      ),
    });

    renderPage();

    expect(await screen.findByText('brief.md')).toBeInTheDocument();
    expect(screen.getByText(/text\/markdown · 2\.0 KiB/)).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'Download' }).getAttribute('href'),
    ).toBe(`/api/projects/project_1/uploads/${'a'.repeat(64)}`);
    expect(
      screen
        .getByRole('link', { name: 'Use in run inputs' })
        .getAttribute('href'),
    ).toBe(`/?project=project_1&upload=${'a'.repeat(64)}`);
    expect(screen.getByText(/Showing 1 of 1 artifact versions/)).toBeInTheDocument();
    expect(document.body.textContent).not.toMatch(/[A-Za-z]:\\|\/home\//);
  });

  it('offers run inputs for image uploads on active projects', async () => {
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'c'.repeat(64),
          artifactType: 'upload',
          versions: [
            {
              ...versionOne,
              artifactId: 'c'.repeat(64),
              artifactType: 'upload',
              runId: '',
              stepId: '',
              attempt: 0,
              mediaType: 'image/png',
              byteLength: 512,
              contentHash: 'c'.repeat(64),
              fileName: 'cover.png',
            },
          ],
        },
      ]),
    });

    renderPage();

    expect(await screen.findByText('cover.png')).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'Download' }).getAttribute('href'),
    ).toBe(`/api/projects/project_1/uploads/${'c'.repeat(64)}`);
    expect(
      screen
        .getByRole('link', { name: 'Use in run inputs' })
        .getAttribute('href'),
    ).toBe(`/?project=project_1&upload=${'c'.repeat(64)}`);
  });

  it('does not offer run input links for an archived project upload', async () => {
    const id = 'd'.repeat(64);
    stubFetch({
      '/api/projects/project_1': { ...detail, status: 'archived' },
      [artifactsUrl]: page([
        {
          artifactId: id,
          artifactType: 'upload',
          versions: [
            {
              ...versionOne,
              artifactId: id,
              artifactType: 'upload',
              runId: '',
              stepId: '',
              attempt: 0,
              mediaType: 'text/markdown',
              byteLength: 7,
              contentHash: id,
              fileName: 'brief.md',
            },
          ],
        },
      ]),
    });

    renderPage();

    expect(await screen.findByText('brief.md')).toBeInTheDocument();
    expect(
      screen.queryByRole('link', { name: 'Use in run inputs' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(/Restore the project to use files in runs/),
    ).toBeInTheDocument();
  });

  it('uploads a file, shows progress, and retries a server refusal', async () => {
    const upload = {
      artifactId: 'b'.repeat(64),
      fileName: 'brief.md',
      sizeBytes: 7,
      contentType: 'text/markdown',
    };
    let uploads = 0;
    let resolveUpload: ((value: Response) => void) | undefined;
    const base = stubFetch();
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1/uploads' && init?.method === 'POST') {
          uploads += 1;
          if (uploads === 1) {
            return new Promise<Response>((resolve) => {
              resolveUpload = resolve;
            });
          }
          return Promise.resolve(reply(upload, 201));
        }
        return base(input);
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const input = (await screen.findByLabelText('Choose file')) as HTMLInputElement;
    const file = new File(['# Brief'], '../../owner/brief.md', {
      type: 'text/markdown',
    });
    fireEvent.change(input, { target: { files: [file] } });

    expect(
      await screen.findByText(/Selected: brief\.md · text\/markdown · 7 B/),
    ).toBeInTheDocument();
    expect(screen.queryByText(/owner/)).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Upload file' }));
    expect(
      await screen.findByRole('button', { name: 'Uploading…' }),
    ).toBeDisabled();

    await act(async () => {
      resolveUpload?.(
        reply(
          { error: 'The file type \'.exe\' is not allowed.' },
          415,
          { 'X-Request-Id': 'req_upload' },
        ),
      );
    });
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('not allowed');
    expect(alert).toHaveTextContent('req_upload');
    expect(uploads).toBe(1);

    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Uploaded brief.md')).toBeInTheDocument();
    expect(screen.getAllByText(/text\/markdown · 7 B/).length).toBeGreaterThan(0);
    expect(screen.getAllByText(upload.artifactId).length).toBeGreaterThan(0);
    const useLinks = screen.getAllByRole('link', { name: 'Use in run inputs' });
    expect(useLinks.length).toBeGreaterThan(0);
    expect(useLinks[0].getAttribute('href')).toBe(
      `/?project=project_1&upload=${upload.artifactId}`,
    );
    expect(uploads).toBe(2);
    expect(document.body.textContent).not.toContain('owner');
  });

  it('uses the host upload limit from settings before sending', async () => {
    const fetchMock = stubFetch({
      '/api/settings': { maxUploadBytes: 1024 },
    });
    renderPage();

    expect(
      await screen.findByText(/Maximum size: 1\.0 KiB/),
    ).toBeInTheDocument();
    const input = (await screen.findByLabelText('Choose file')) as HTMLInputElement;
    const file = new File(['x'.repeat(2048)], 'brief.md', {
      type: 'text/markdown',
    });
    fireEvent.change(input, { target: { files: [file] } });
    fireEvent.click(screen.getByRole('button', { name: 'Upload file' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'larger than 1.0 KiB',
    );
    expect(
      fetchMock.mock.calls.filter(
        ([url]) => String(url) === '/api/projects/project_1/uploads',
      ),
    ).toHaveLength(0);
  });

  it('refuses an unsupported upload type and a too-large file before sending', async () => {
    const fetchMock = stubFetch();
    renderPage();

    const input = (await screen.findByLabelText('Choose file')) as HTMLInputElement;
    fireEvent.change(input, {
      target: {
        files: [new File(['x'], 'tool.exe', { type: 'application/octet-stream' })],
      },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Upload file' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'This file type is not supported',
    );

    const big = new File(['x'], 'big.md', { type: 'text/markdown' });
    Object.defineProperty(big, 'size', { value: 26 * 1024 * 1024 });
    fireEvent.change(input, { target: { files: [big] } });
    fireEvent.click(screen.getByRole('button', { name: 'Upload file' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'larger than 25 MiB',
    );
    expect(
      fetchMock.mock.calls.filter(
        ([url]) => String(url) === '/api/projects/project_1/uploads',
      ),
    ).toHaveLength(0);
  });
});
