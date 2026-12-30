import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { WorkforcePositionsPage } from './WorkforcePositionsPage';
import { testOrganization, timestamp } from './workforce/testFixtures';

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
    const units = [
      {
        unitId: 'unit_ops',
        organizationId: 'org_alpha',
        parentUnitId: null,
        unitType: 'department',
        name: 'Operations',
        code: 'OPS',
        description: null,
        status: 'active',
        effectiveFrom: '2026-01-01',
        effectiveTo: null,
        sourceTemplateVersionId: null,
        sourceTemplateElementKey: null,
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
        children: [],
      },
    ];
    const jobDefinitions = [
      {
        jobDefinitionId: 'jd_1',
        organizationId: 'org_alpha',
        code: 'ENG',
        jobFamily: 'Engineering',
        status: 'active',
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
    ];
    const versions = [
      {
        jobVersionId: 'jv_1',
        jobDefinitionId: 'jd_1',
        organizationId: 'org_alpha',
        versionNo: 1,
        title: 'Engineer',
        level: 'Senior',
        summary: null,
        qualifications: null,
        effectiveFrom: '2026-01-01',
        effectiveTo: null,
        status: 'active',
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 2,
        duties: [],
      },
    ];
    const positions = [
      {
        positionId: 'pos_1',
        organizationId: 'org_alpha',
        unitId: 'unit_ops',
        jobDefinitionId: 'jd_1',
        jobVersionId: 'jv_1',
        code: 'ENG-001',
        titleOverride: 'Lead Engineer',
        levelOverride: null,
        headcount: 1,
        engagementTypesAllowed: null,
        status: 'active',
        effectiveFrom: '2026-01-01',
        effectiveTo: null,
        closedAt: null,
        supersedesPositionId: null,
        sourceTemplateVersionId: null,
        sourceTemplateElementKey: null,
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
      {
        positionId: 'pos_2',
        organizationId: 'org_alpha',
        unitId: 'unit_ops',
        jobDefinitionId: 'jd_1',
        jobVersionId: 'jv_1',
        code: 'ENG-002',
        titleOverride: 'Engineer',
        levelOverride: null,
        headcount: 1,
        engagementTypesAllowed: null,
        status: 'active',
        effectiveFrom: '2026-01-01',
        effectiveTo: null,
        closedAt: null,
        supersedesPositionId: null,
        sourceTemplateVersionId: null,
        sourceTemplateElementKey: null,
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
    ];
    const vacancies = [
      {
        positionId: 'pos_1',
        organizationId: 'org_alpha',
        unitId: 'unit_ops',
        asOfDate: '2026-12-30',
        headcount: 1,
        coveringCount: 1,
        vacant: false,
      },
    ];
    const reportingLines = [
      {
        reportingLineId: 'rl_1',
        organizationId: 'org_alpha',
        reportsKind: 'human',
        reportsHumanMemberId: 'mem_1',
        reportsAgentId: null,
        managerKind: 'position',
        managerHumanMemberId: null,
        managerAgentId: null,
        managerPositionId: 'pos_1',
        relationshipType: 'administrative',
        effectiveFrom: '2026-01-01',
        effectiveTo: null,
        notes: null,
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
    ];
    const members = [
      {
        memberId: 'mem_1',
        organizationId: 'org_alpha',
        userId: null,
        givenName: 'Alice',
        familyName: 'Example',
        displayName: null,
        status: 'active',
        primaryEngagementType: 'employee',
        employmentStartDate: '2026-01-01',
        employmentEndDate: null,
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
    ];
    const assignments = [
      {
        assignmentId: 'asg_1',
        organizationId: 'org_alpha',
        positionId: 'pos_1',
        holderKind: 'human',
        humanMemberId: 'mem_1',
        agentId: null,
        assignmentType: 'primary',
        startDate: '2026-01-01',
        endDate: null,
        status: 'active',
        source: 'direct',
        assignedByPrincipalId: 'u_owner',
        notes: null,
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
    ];
    const relationships = [
      {
        positionReportingId: 'pr_1',
        organizationId: 'org_alpha',
        positionId: 'pos_1',
        reportsToPositionId: 'pos_2',
        relationshipType: 'administrative',
        effectiveFrom: '2026-01-01',
        effectiveTo: null,
        createdAt: timestamp,
        rowVersion: 1,
      },
    ];
    let assignmentAttempts = 0;

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const base = url.split('?')[0];
      if (base === '/api/organizations' && method === 'GET') {
        return Promise.resolve(reply([testOrganization()]));
      }
      if (base === '/api/organizations/org_alpha/units/tree') {
        return Promise.resolve(reply({ organizationId: 'org_alpha', tree: units }));
      }
      if (base === '/api/organizations/org_alpha/workforce/job-definitions') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', jobDefinitions }),
        );
      }
      if (
        base ===
        '/api/organizations/org_alpha/workforce/job-definitions/jd_1/versions'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', versions }),
        );
      }
      if (base === '/api/organizations/org_alpha/workforce/positions') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', positions }),
        );
      }
      if (
        base ===
        '/api/organizations/org_alpha/workforce/positions/vacancies'
      ) {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            asOf: '2026-12-30',
            vacancies,
          }),
        );
      }
      if (base === '/api/organizations/org_alpha/workforce/reporting-lines') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', reportingLines }),
        );
      }
      if (base === '/api/organizations/org_alpha/workforce/members') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', members }),
        );
      }
      if (base === '/api/organizations/org_alpha/workforce/agents') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', agents: [] }),
        );
      }
      if (
        base ===
          '/api/organizations/org_alpha/workforce/positions/pos_1/assignments' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', assignments }),
        );
      }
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
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            reportingRelationships: relationships,
          }),
        );
      }
      if (
        base ===
          '/api/organizations/org_alpha/workforce/positions/pos_1/reporting-relationships' &&
        method === 'POST'
      ) {
        const created = {
          positionReportingId: 'pr_2',
          organizationId: 'org_alpha',
          positionId: 'pos_1',
          reportsToPositionId: 'pos_2',
          relationshipType: 'functional',
          effectiveFrom: '2026-12-30',
          effectiveTo: null,
          createdAt: timestamp,
          rowVersion: 1,
        };
        relationships.push(created);
        return Promise.resolve(reply(created, 201));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPositionsPage();

    await waitFor(() =>
      expect(
        screen.getByRole('heading', { name: 'Positions' }),
      ).toBeVisible(),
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
    expect(
      await screen.findByRole('cell', { name: 'Primary' }),
    ).toBeVisible();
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

    await user.click(
      screen.getByRole('button', { name: 'Close position' }),
    );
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
    await user.click(
      screen.getByRole('button', { name: 'Add assignment' }),
    );
    expect(
      await screen.findByText(
        'The holder already has an overlapping primary assignment.',
      ),
    ).toBeVisible();

    await user.click(
      screen.getByRole('button', { name: 'Add assignment' }),
    );
    expect(await screen.findByText('Position assignment added.')).toBeVisible();
    await waitFor(() =>
      expect(screen.getByText('Planned')).toBeVisible(),
    );
  });
});
