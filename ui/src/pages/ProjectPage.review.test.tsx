import { describe, expect, it, vi } from 'vitest';
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { reply } from '../test/reply';
import { detail, versionOne, artifactsUrl, page, renderPage, stubFetch } from './projectPageTestSupport';

describe('ProjectPage', () => {
  it('shows the review queue oldest first with run links', async () => {
    stubFetch({
      '/api/projects/project_1/approvals': [
        {
          runId: 'run_early',
          stepId: 'review',
          attempt: 1,
          ageSeconds: 7200,
          runLink: '/runs/run_early#step-review',
        },
        {
          runId: 'run_late',
          stepId: 'draft',
          attempt: 2,
          ageSeconds: 300,
          runLink: '/runs/run_late#step-draft',
        },
      ],
    });

    renderPage();

    expect(await screen.findByText(/2 pending approvals, oldest first/)).toBeInTheDocument();
    const items = screen.getAllByRole('listitem').filter((item) =>
      item.textContent?.includes('waiting'),
    );
    expect(items).toHaveLength(2);
    expect(items[0]).toHaveTextContent('run_early');
    expect(items[0]).toHaveTextContent('review');
    expect(items[0]).toHaveTextContent('attempt 1');
    expect(items[0]).toHaveTextContent('waiting 2 h');
    expect(items[1]).toHaveTextContent('run_late');
    expect(items[1]).toHaveTextContent('draft');
    expect(items[1]).toHaveTextContent('attempt 2');
    expect(screen.getByRole('link', { name: 'run_early' })).toHaveAttribute(
      'href',
      '/runs/run_early#step-review',
    );
  });

  it('shows the project review preference when one is set', async () => {
    stubFetch({
      '/api/projects/project_1': {
        ...detail,
        settings: { requireApproval: true, reviewer: 'sam' },
      },
    });

    renderPage();

    expect(
      await screen.findByText(/approval required · reviewer sam/),
    ).toBeInTheDocument();
  });

  it('shows the empty review state', async () => {
    stubFetch();

    renderPage();

    expect(await screen.findByText('No approvals are waiting.')).toBeInTheDocument();
  });

  it('shows QA status, reports and blocker links to artifact versions', async () => {
    const blocker = {
      code: 'artifact-not-approved',
      artifactId: 'outline',
      version: 2,
      message: "Artifact 'outline@2' has no decision.",
    };
    stubFetch({
      '/api/projects/project_1/qa/status': {
        projectId: 'project_1',
        gate: { ready: false, blockers: [blocker] },
        summary: {
          artifactFamilies: 1,
          approved: 0,
          rejected: 0,
          pending: 1,
          blockers: [blocker],
        },
        reports: [
          {
            reportId: 'qa_report_1',
            projectId: 'project_1',
            summary: {
              artifactFamilies: 1,
              approved: 0,
              rejected: 0,
              pending: 1,
              blockers: [blocker],
            },
            createdAt: '2026-12-14T00:00:00Z',
          },
        ],
        latestReview: {
          reviewId: 'qa_review_1',
          decision: 'changes_requested',
          note: 'Please tighten the outline.',
          actor: 'sam',
          createdAt: '2026-12-14T00:00:00Z',
        },
        latestCalibration: {
          calibrationId: 'qa_cal_1',
          value: 0.8,
          actor: 'sam',
          createdAt: '2026-12-14T00:00:00Z',
        },
      },
    });

    renderPage();

    expect(
      await screen.findByRole('heading', { name: 'QA review' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('Export gate: Blocked')).toBeInTheDocument();
    expect(
      screen.getByText(/The QA gate is open\. Project export is blocked/),
    ).toBeInTheDocument();
    expect(
      screen.getAllByText("Artifact 'outline@2' has no decision.").length,
    ).toBeGreaterThan(0);
    const links = screen.getAllByRole('link', { name: 'Open outline@2' });
    expect(links.length).toBeGreaterThan(0);
    for (const link of links) {
      expect(link).toHaveAttribute(
        'href',
        '/artifacts?project=project_1&artifact=outline&version=2',
      );
    }
    expect(screen.getByText(/1 artifact family: 0 approved/)).toBeInTheDocument();
    expect(screen.getByText('qa_report_1')).toBeInTheDocument();
    expect(screen.getByText('Changes requested')).toBeInTheDocument();
    expect(screen.getAllByText(/by sam/).length).toBeGreaterThan(0);
    expect(
      screen.getByText(/Calibration 0\.8 by sam/),
    ).toBeInTheDocument();
  });

  it('runs and stores a QA report', async () => {
    const report = {
      reportId: 'qa_report_new',
      projectId: 'project_1',
      summary: {
        artifactFamilies: 1,
        approved: 0,
        rejected: 0,
        pending: 1,
        blockers: [],
      },
      createdAt: '2026-12-14T00:00:00Z',
    };
    let reported = false;
    const base = stubFetch();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/projects/project_1/qa/status') {
        return Promise.resolve(
          reply({
            projectId: 'project_1',
            gate: { ready: true, blockers: [] },
            summary: {
              artifactFamilies: 1,
              approved: 0,
              rejected: 0,
              pending: 1,
              blockers: [],
            },
            reports: reported ? [report] : [],
          }),
        );
      }
      if (
        url === '/api/projects/project_1/qa/reports' &&
        init?.method === 'POST'
      ) {
        reported = true;
        return Promise.resolve(reply(report, 201));
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    fireEvent.click(
      await screen.findByRole('button', { name: 'Run QA report' }),
    );

    expect(await screen.findByText('QA report saved.')).toBeInTheDocument();
    expect(await screen.findByText('qa_report_new')).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(
        ([url, init]) =>
          String(url) === '/api/projects/project_1/qa/reports' &&
          init?.method === 'POST',
      ),
    ).toBe(true);
  });

  it('names QA gate blockers when export is blocked', async () => {
    stubFetch({
      '/api/projects/project_1/exports': new Response(
        JSON.stringify({
          error: 'The review gate is open: outline v1 not approved.',
          blockers: [
            {
              code: 'artifact-not-approved',
              artifactId: 'outline',
              version: 1,
              message: "Artifact 'outline@1' has no decision.",
            },
          ],
        }),
        {
          status: 409,
          headers: {
            'Content-Type': 'application/json',
            'X-Request-Id': 'req_export_gate',
          },
        },
      ),
    });

    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Export project' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Export blocked by the QA gate');
    expect(alert).toHaveTextContent('The review gate is open');
    expect(alert).toHaveTextContent("Artifact 'outline@1' has no decision.");
    expect(alert).toHaveTextContent('req_export_gate');
    expect(
      screen.getByRole('link', { name: 'Open outline@1' }),
    ).toHaveAttribute(
      'href',
      '/artifacts?project=project_1&artifact=outline&version=1',
    );
  });

  it('clears a failed review refresh error when artifacts reload', async () => {
    const detailLink =
      '/api/artifacts/outline/versions/1/content?projectId=project_1';
    const outlinePage = page([
      {
        artifactId: 'outline',
        artifactType: 'step-output',
        versions: [versionOne],
      },
    ]);
    const decision = {
      artifactId: 'outline',
      version: 1,
      decision: 'approved',
      comment: null,
      actor: 'owner',
      decidedAt: '2026-12-14T00:00:00Z',
    };
    const base = stubFetch({
      [artifactsUrl]: outlinePage,
      '/api/artifacts/outline/versions/1?projectId=project_1': {
        ...versionOne,
        parents: [],
        children: [],
        contentLink: detailLink,
        diffLink: null,
      },
      [detailLink]: () =>
        new Response('{"title":"A"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
    });
    let artifactReads = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === artifactsUrl && (!init || !init.method)) {
        artifactReads += 1;
        if (artifactReads === 2) {
          return Promise.resolve(
            reply(
              { error: 'Artifact refresh failed.' },
              500,
              { 'X-Request-Id': 'req_refresh' },
            ),
          );
        }
        return Promise.resolve(reply(outlinePage));
      }
      if (
        url ===
          '/api/artifacts/outline/versions/1/decision?projectId=project_1' &&
        init?.method === 'POST'
      ) {
        return Promise.resolve(reply(decision));
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();
    fireEvent.click(await screen.findByText('Version 1'));
    expect(
      await screen.findByRole('heading', { name: 'outline@1' }),
    ).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Approve'));
    fireEvent.click(screen.getByRole('button', { name: 'Record decision' }));
    fireEvent.click(screen.getByRole('button', { name: 'Approve artifact' }));

    expect(
      await screen.findByText('Artifact version approved.'),
    ).toBeInTheDocument();
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Artifact refresh failed.');
    expect(alert).toHaveTextContent('req_refresh');
    expect(artifactReads).toBe(2);

    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() =>
      expect(screen.queryByRole('alert')).not.toBeInTheDocument(),
    );
    expect(artifactReads).toBe(3);
  });
});
