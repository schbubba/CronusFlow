import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { WorkforcePositionsPage } from './WorkforcePositionsPage';
import {
  buildAssignment,
  buildJobDefinition,
  buildJobVersion,
  buildMember,
  buildPosition,
  buildPositionReporting,
  buildReportingLine,
  buildUnit,
  buildVacancy,
} from '../components/workforce/testFixtures';
import { createWorkforcePositionsFetchMock } from '../components/workforce/testMockApi';

function renderPositionsPage() {
  return render(
    <MemoryRouter
      initialEntries={['/organizations/org_alpha/workforce/positions']}
    >
      <Routes>
        <Route
          path="/organizations/:organizationId/workforce/positions"
          element={<WorkforcePositionsPage />}
        />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('WorkforcePositionsPage', () => {
  it('shows positions, vacancy, reporting chart, assignments and handles a conflict', async () => {
    const user = userEvent.setup();
    const units = [buildUnit('unit_ops', 'Operations')];
    const jobDefinitions = [buildJobDefinition()];
    const versions = [buildJobVersion()];
    const positions = [
      buildPosition('pos_1', 'ENG-001', 'Lead Engineer'),
      buildPosition('pos_2', 'ENG-002', 'Engineer'),
    ];
    const vacancies = [buildVacancy('pos_1')];
    const reportingLines = [buildReportingLine()];
    const members = [buildMember('mem_1', 'Alice', 'Example')];
    const assignments = [buildAssignment('asg_1', 'pos_1')];
    const relationships = [buildPositionReporting('pr_1', 'pos_1', 'pos_2')];
    let assignmentAttempts = 0;

    const fetchMock = createWorkforcePositionsFetchMock({
      units,
      jobDefinitions,
      versionsByDefinition: { jd_1: versions },
      positions,
      vacancies,
      reportingLines,
      members,
      assignmentsByPosition: { pos_1: assignments },
      reportingByPosition: { pos_1: relationships },
      handle: ({ base, method }) => {
        if (
          base ===
            '/api/organizations/org_alpha/workforce/positions/pos_1/assignments' &&
          method === 'POST'
        ) {
          assignmentAttempts += 1;
          if (assignmentAttempts === 1) {
            return Promise.resolve(
              reply(
                {
                  error:
                    'The holder already has an overlapping primary assignment.',
                },
                409,
              ),
            );
          }
          const created = {
            ...assignments[0],
            assignmentId: 'asg_2',
            status: 'planned',
          };
          assignments.push(created);
          return Promise.resolve(reply(created, 201));
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/positions/pos_1/reporting-relationships' &&
          method === 'POST'
        ) {
          const created = buildPositionReporting('pr_2', 'pos_1', 'pos_2', {
            relationshipType: 'functional',
            effectiveFrom: '2026-12-30',
          });
          relationships.push(created);
          return Promise.resolve(reply(created, 201));
        }
        return undefined;
      },
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPositionsPage();

    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Positions' })).toBeVisible(),
    );
    expect(await screen.findByText('ENG-001')).toBeVisible();
    expect(screen.getAllByText('Operations').length).toBeGreaterThan(0);
    expect(screen.getByText('Lead Engineer')).toBeVisible();
    expect(
      await screen.findByRole('columnheader', { name: 'Vacant' }),
    ).toBeVisible();
    expect(screen.getByText('No')).toBeVisible();
    const chart = screen.getByRole('list', { name: 'Reporting chart' });
    expect(within(chart).getByText('Alice Example')).toBeVisible();
    expect(
      within(chart).getAllByText('ENG-001 — Lead Engineer').length,
    ).toBeGreaterThan(0);

    await user.click(
      screen.getByRole('button', { name: 'Details for position ENG-001' }),
    );
    expect(
      await screen.findByRole('heading', {
        name: 'Position: ENG-001 — Lead Engineer',
      }),
    ).toBeVisible();
    expect(await screen.findByRole('cell', { name: 'Primary' })).toBeVisible();
    const positionReportingList = await screen.findByRole('list', {
      name: 'Position reporting relationships',
    });
    expect(positionReportingList).toHaveTextContent(
      'Reports to ENG-002 — Engineer',
    );

    await user.selectOptions(
      screen.getByLabelText('Reports to position'),
      'pos_2',
    );
    await user.selectOptions(
      screen.getByLabelText('Relationship type'),
      'functional',
    );
    await user.click(
      screen.getByRole('button', { name: 'Add reporting relationship' }),
    );
    expect(
      await screen.findByText('Reporting relationship added.'),
    ).toBeVisible();
    await waitFor(() => {
      const updatedChart = screen.getByRole('list', {
        name: 'Reporting chart',
      });
      expect(within(updatedChart).getAllByRole('listitem')).toHaveLength(3);
      expect(within(updatedChart).getByText(/Functional/)).toBeVisible();
    });

    await user.click(screen.getByRole('button', { name: 'Close position' }));
    const closeDialog = await screen.findByRole('dialog', {
      name: 'Close ENG-001 — Lead Engineer?',
    });
    expect(closeDialog).toBeVisible();
    await user.click(
      within(closeDialog).getByRole('button', { name: 'Cancel' }),
    );
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    expect(screen.getByLabelText('Member')).toBeVisible();
    await user.selectOptions(screen.getByLabelText('Member'), 'mem_1');
    await user.click(screen.getByRole('button', { name: 'Add assignment' }));
    expect(
      await screen.findByText(
        'The holder already has an overlapping primary assignment.',
      ),
    ).toBeVisible();

    await user.click(screen.getByRole('button', { name: 'Add assignment' }));
    expect(await screen.findByText('Position assignment added.')).toBeVisible();
    await waitFor(() => expect(screen.getByText('Planned')).toBeVisible());
  });

  const chartFailureCases: Array<
    [string, () => Promise<Response>, string]
  > = [
    [
      'permission',
      () =>
        Promise.resolve(
          reply(
            {
              error: 'You do not have permission to view position reporting.',
            },
            403,
          ),
        ),
      'You do not have permission to view position reporting.',
    ],
    [
      'network',
      () => Promise.reject(new TypeError('Failed to fetch')),
      'Cannot reach the host. Check that it is running and try again.',
    ],
  ];

  it.each(chartFailureCases)(
    'shows a %s error instead of an incomplete reporting chart when position reporting cannot be loaded',
    async (_failure, failingResponse, expectedMessage) => {
      const positions = [buildPosition('pos_1', 'ENG-001', 'Lead Engineer')];
      const fetchMock = createWorkforcePositionsFetchMock({
        positions,
        handle: ({ base, method }) => {
          if (
            base ===
              '/api/organizations/org_alpha/workforce/positions/pos_1/reporting-relationships' &&
            method === 'GET'
          ) {
            return failingResponse();
          }
          return undefined;
        },
      });
      vi.stubGlobal('fetch', fetchMock);

      renderPositionsPage();

      await waitFor(() =>
        expect(screen.getByRole('heading', { name: 'Positions' })).toBeVisible(),
      );
      expect(await screen.findByText('ENG-001')).toBeVisible();
      expect(
        await screen.findByText('Could not load position reporting'),
      ).toBeVisible();
      expect(screen.getByText(expectedMessage)).toBeVisible();
      expect(
        screen.queryByText('No reporting lines are recorded.'),
      ).not.toBeInTheDocument();
      expect(
        screen.queryByRole('list', { name: 'Reporting chart' }),
      ).not.toBeInTheDocument();
    },
  );

  it('shows partial reporting failures and recovers after retry', async () => {
    const user = userEvent.setup();
    const positions = [
      buildPosition('pos_1', 'ENG-001', 'Lead Engineer'),
      buildPosition('pos_2', 'ENG-002', 'Engineer'),
    ];
    const reportingByPosition = {
      pos_1: [buildPositionReporting('pr_1', 'pos_1', 'pos_2')],
      pos_2: [
        buildPositionReporting('pr_2', 'pos_2', 'pos_1', {
          relationshipType: 'functional',
        }),
      ],
    };
    let pos2ReportingAttempts = 0;
    const fetchMock = createWorkforcePositionsFetchMock({
      positions,
      reportingByPosition,
      handle: ({ base, method }) => {
        if (
          base ===
            '/api/organizations/org_alpha/workforce/positions/pos_2/reporting-relationships' &&
          method === 'GET'
        ) {
          pos2ReportingAttempts += 1;
          if (pos2ReportingAttempts === 1) {
            return Promise.resolve(
              reply({ error: 'Temporary reporting failure.' }, 503),
            );
          }
        }
        return undefined;
      },
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPositionsPage();

    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Positions' })).toBeVisible(),
    );
    expect(
      await screen.findByText('Could not load position reporting'),
    ).toBeVisible();
    expect(screen.getByText('Temporary reporting failure.')).toBeVisible();
    expect(
      screen.queryByRole('list', { name: 'Reporting chart' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByText('No reporting lines are recorded.'),
    ).not.toBeInTheDocument();

    await user.click(
      screen.getByRole('button', { name: 'Reload reporting chart' }),
    );
    await waitFor(() =>
      expect(
        screen.queryByText('Could not load position reporting'),
      ).not.toBeInTheDocument(),
    );
    const chart = await screen.findByRole('list', {
      name: 'Reporting chart',
    });
    expect(within(chart).getAllByRole('listitem')).toHaveLength(2);
    expect(within(chart).getByText(/Functional/)).toBeVisible();
    expect(pos2ReportingAttempts).toBe(2);
  });

  it('hides false empty relation states when position detail loading fails', async () => {
    const user = userEvent.setup();
    const positions = [buildPosition('pos_1', 'ENG-001', 'Lead Engineer')];
    const fetchMock = createWorkforcePositionsFetchMock({
      positions,
      handle: ({ base, method }) => {
        if (
          base ===
            '/api/organizations/org_alpha/workforce/positions/pos_1/assignments' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ error: 'Assignments are unavailable.' }, 503),
          );
        }
        return undefined;
      },
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPositionsPage();

    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Positions' })).toBeVisible(),
    );
    await user.click(
      await screen.findByRole('button', {
        name: 'Details for position ENG-001',
      }),
    );
    expect(
      await screen.findByText('Assignments are unavailable.'),
    ).toBeVisible();
    expect(
      screen.queryByText('No assignments are recorded.'),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByText('No reporting relationships for this position.'),
    ).not.toBeInTheDocument();
  });

  it('clears old position relations when switching to a position whose details fail', async () => {
    const user = userEvent.setup();
    const positions = [
      buildPosition('pos_1', 'ENG-001', 'Lead Engineer'),
      buildPosition('pos_2', 'ENG-002', 'Engineer'),
    ];
    const members = [buildMember('mem_1', 'Alice', 'Example')];
    const assignments = [buildAssignment('asg_1', 'pos_1')];
    const relationships = [buildPositionReporting('pr_1', 'pos_1', 'pos_2')];
    const fetchMock = createWorkforcePositionsFetchMock({
      positions,
      members,
      assignmentsByPosition: { pos_1: assignments },
      reportingByPosition: { pos_2: [], pos_1: relationships },
      handle: ({ base, method }) => {
        if (
          base ===
            '/api/organizations/org_alpha/workforce/positions/pos_2/assignments' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ error: 'Position details are unavailable.' }, 503),
          );
        }
        return undefined;
      },
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPositionsPage();

    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Positions' })).toBeVisible(),
    );
    await user.click(
      await screen.findByRole('button', {
        name: 'Details for position ENG-001',
      }),
    );
    expect(
      await screen.findByRole('rowheader', { name: /Alice Example/ }),
    ).toBeVisible();
    expect(
      await screen.findByRole('list', {
        name: 'Position reporting relationships',
      }),
    ).toHaveTextContent('Reports to ENG-002 — Engineer');

    await user.click(
      screen.getByRole('button', { name: 'Details for position ENG-002' }),
    );
    expect(
      await screen.findByText('Position details are unavailable.'),
    ).toBeVisible();
    expect(
      screen.queryByRole('rowheader', { name: /Alice Example/ }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('list', {
        name: 'Position reporting relationships',
      }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByText('No assignments are recorded.'),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByText('No reporting relationships for this position.'),
    ).not.toBeInTheDocument();
  });

  it('ignores an older position detail response after switching positions', async () => {
    const user = userEvent.setup();
    const positions = [
      buildPosition('pos_1', 'ENG-001', 'Lead Engineer'),
      buildPosition('pos_2', 'ENG-002', 'Engineer'),
    ];
    const members = [buildMember('mem_1', 'Alice', 'Example')];
    let pos1ReportingCalls = 0;
    let resolvePos1Assignments: ((response: Response) => void) | null = null;
    const fetchMock = createWorkforcePositionsFetchMock({
      positions,
      members,
      handle: ({ base, method }) => {
        if (
          base ===
            '/api/organizations/org_alpha/workforce/positions/pos_1/reporting-relationships' &&
          method === 'GET'
        ) {
          pos1ReportingCalls += 1;
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/positions/pos_1/assignments' &&
          method === 'GET'
        ) {
          return new Promise<Response>((resolve) => {
            resolvePos1Assignments = resolve;
          });
        }
        return undefined;
      },
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPositionsPage();

    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Positions' })).toBeVisible(),
    );
    await user.click(
      await screen.findByRole('button', {
        name: 'Details for position ENG-001',
      }),
    );
    await waitFor(() => expect(resolvePos1Assignments).not.toBeNull());

    await user.click(
      screen.getByRole('button', { name: 'Details for position ENG-002' }),
    );
    expect(
      await screen.findByRole('heading', {
        name: 'Position: ENG-002 — Engineer',
      }),
    ).toBeVisible();
    await waitFor(() =>
      expect(
        screen.queryByText('Loading position details…'),
      ).not.toBeInTheDocument(),
    );

    await act(async () => {
      resolvePos1Assignments!(
        reply({
          organizationId: 'org_alpha',
          assignments: [buildAssignment('asg_1', 'pos_1')],
        }),
      );
    });
    expect(
      screen.getByRole('heading', {
        name: 'Position: ENG-002 — Engineer',
      }),
    ).toBeVisible();
    expect(
      screen.queryByRole('rowheader', { name: /Alice Example/ }),
    ).not.toBeInTheDocument();
    expect(pos1ReportingCalls).toBeGreaterThanOrEqual(2);
  });

  it('keeps the reporting error when a reload fails before relation load', async () => {
    const user = userEvent.setup();
    const positions = [buildPosition('pos_1', 'ENG-001', 'Lead Engineer')];
    let definitionAttempts = 0;
    const fetchMock = createWorkforcePositionsFetchMock({
      positions,
      handle: ({ base, method }) => {
        if (
          base ===
            '/api/organizations/org_alpha/workforce/job-definitions' &&
          method === 'GET'
        ) {
          definitionAttempts += 1;
          if (definitionAttempts > 1) {
            return Promise.resolve(reply({ error: 'Reload failed.' }, 503));
          }
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/positions/pos_1/reporting-relationships' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ error: 'Temporary reporting failure.' }, 503),
          );
        }
        return undefined;
      },
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPositionsPage();

    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Positions' })).toBeVisible(),
    );
    expect(
      await screen.findByText('Could not load position reporting'),
    ).toBeVisible();
    expect(screen.getByText('Temporary reporting failure.')).toBeVisible();

    await user.click(
      screen.getByRole('button', { name: 'Reload reporting chart' }),
    );
    expect(await screen.findByText('Reload failed.')).toBeVisible();
    expect(
      screen.getByText('Could not load position reporting'),
    ).toBeVisible();
    expect(
      screen.queryByText('No reporting lines are recorded.'),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('list', { name: 'Reporting chart' }),
    ).not.toBeInTheDocument();
  });

  it('keeps the newest result when position page reloads overlap', async () => {
    let positionAttempts = 0;
    let resolveOld: ((response: Response) => void) | null = null;
    let resolveNew: ((response: Response) => void) | null = null;
    const fetchMock = createWorkforcePositionsFetchMock({
      handle: ({ base, method }) => {
        if (
          base === '/api/organizations/org_alpha/workforce/positions' &&
          method === 'GET'
        ) {
          positionAttempts += 1;
          if (positionAttempts === 1) {
            return Promise.resolve(
              reply({ error: 'Initial failure.' }, 503),
            );
          }
          return new Promise<Response>((resolve) => {
            if (positionAttempts === 2) {
              resolveOld = resolve;
            } else {
              resolveNew = resolve;
            }
          });
        }
        return undefined;
      },
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPositionsPage();

    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Positions' })).toBeVisible(),
    );
    await screen.findByText('Initial failure.');
    const reload = screen.getByRole('button', { name: 'Reload positions' });
    await act(async () => {
      reload.click();
      reload.click();
    });
    await waitFor(() => {
      expect(resolveOld).not.toBeNull();
      expect(resolveNew).not.toBeNull();
    });

    await act(async () => {
      resolveNew!(
        reply({
          organizationId: 'org_alpha',
          positions: [buildPosition('pos_new', 'NEW-001', 'New Engineer')],
        }),
      );
    });
    expect(await screen.findByText('NEW-001')).toBeVisible();

    await act(async () => {
      resolveOld!(
        reply({
          organizationId: 'org_alpha',
          positions: [buildPosition('pos_old', 'OLD-001', 'Old Engineer')],
        }),
      );
    });
    expect(screen.getByText('NEW-001')).toBeVisible();
    expect(screen.queryByText('OLD-001')).not.toBeInTheDocument();
  });
});
