import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { WorkforcePage } from './WorkforcePage';
import {
  testOrganization,
  timestamp,
} from '../components/workforce/testFixtures';

type TestMember = {
  memberId: string;
  organizationId: string;
  userId: string | null;
  givenName: string;
  familyName: string | null;
  displayName: string | null;
  status: string;
  primaryEngagementType: string | null;
  employmentStartDate: string | null;
  employmentEndDate: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
};

const engagement = {
  engagementId: 'eng_1',
  organizationId: 'org_alpha',
  memberId: 'mem_1',
  engagementType: 'employee',
  status: 'active',
  startDate: '2026-01-01',
  endDate: null,
  jobTitleText: 'Analyst',
  reasonForEnding: null,
  createdAt: timestamp,
  updatedAt: timestamp,
  rowVersion: 1,
};

const contact = {
  contactPointId: 'cp_1',
  organizationId: 'org_alpha',
  memberId: 'mem_1',
  kind: 'work_email',
  value: 'alice@example.com',
  isPrimary: true,
  createdAt: timestamp,
  updatedAt: timestamp,
};

function renderWorkforcePage() {
  return render(
    <MemoryRouter initialEntries={['/organizations/org_alpha/workforce']}>
      <Routes>
        <Route
          path="/organizations/:organizationId/workforce"
          element={<WorkforcePage />}
        />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('WorkforcePage', () => {
  it('shows member profile engagements, contacts and login link, displays errors, and creates a member', async () => {
    const user = userEvent.setup();
    const members: TestMember[] = [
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
        rowVersion: 2,
      },
    ];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const base = url.split('?')[0];
      if (base === '/api/organizations' && method === 'GET') {
        return Promise.resolve(reply([testOrganization()]));
      }
      if (base === '/api/organizations/org_alpha/workforce/members') {
        if (method === 'GET') {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', members }),
          );
        }
        if (method === 'POST') {
          const body = JSON.parse(String(init?.body)) as {
            givenName: string;
            displayName?: string | null;
          };
          if (body.givenName === 'Conflict') {
            return Promise.resolve(
              reply(
                { error: 'A member with this login already exists.' },
                409,
              ),
            );
          }
          const created: TestMember = {
            ...members[0],
            memberId: 'mem_2',
            givenName: body.givenName,
            familyName: null,
            displayName: body.displayName ?? null,
            userId: null,
            rowVersion: 1,
          };
          members.push(created);
          return Promise.resolve(reply(created, 201));
        }
      }
      if (base === '/api/organizations/org_alpha/workforce/members/mem_1') {
        return Promise.resolve(reply(members[0]));
      }
      if (
        base ===
          '/api/organizations/org_alpha/workforce/members/mem_1/engagements' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', engagements: [engagement] }),
        );
      }
      if (
        base ===
          '/api/organizations/org_alpha/workforce/members/mem_1/contacts' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', contacts: [contact] }),
        );
      }
      if (
        base ===
          '/api/organizations/org_alpha/workforce/members/mem_1/link-user' &&
        method === 'POST'
      ) {
        const body = JSON.parse(String(init?.body)) as { userId: string };
        if (body.userId === 'taken') {
          return Promise.resolve(
            reply(
              { error: 'The user is already linked to another member.' },
              400,
            ),
          );
        }
        members[0] = {
          ...members[0],
          userId: body.userId,
          rowVersion: members[0].rowVersion + 1,
        };
        return Promise.resolve(reply(members[0]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderWorkforcePage();

    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Workforce' })).toBeVisible(),
    );
    expect(await screen.findByRole('button', { name: 'View profile for Alice Example' })).toBeVisible();
    await user.click(
      screen.getByRole('button', { name: 'View profile for Alice Example' }),
    );

    expect(
      await screen.findByRole('heading', { name: 'Member profile: Alice Example' }),
    ).toBeVisible();
    expect(await screen.findByText('alice@example.com')).toBeVisible();
    expect(screen.getAllByText(/2026-01-01 to open-ended/).length).toBeGreaterThan(0);
    expect(screen.getByText(/Analyst/)).toBeVisible();

    await user.type(screen.getByLabelText('Given name'), 'Conflict');
    await user.click(screen.getByRole('button', { name: 'Add member' }));
    expect(
      await screen.findByText('A member with this login already exists.'),
    ).toBeVisible();

    await user.clear(screen.getByLabelText('Given name'));
    await user.type(screen.getByLabelText('Given name'), 'Bob');
    await user.type(screen.getByLabelText('Display name'), 'Bob Builder');
    await user.click(screen.getByRole('button', { name: 'Add member' }));
    expect(await screen.findByText('Member created.')).toBeVisible();
    expect(
      await screen.findByRole('button', { name: 'View profile for Bob Builder' }),
    ).toBeVisible();

    await user.click(
      screen.getByRole('button', { name: 'View profile for Alice Example' }),
    );
    const userIdInput = await screen.findByLabelText('User ID');
    await user.type(userIdInput, 'taken');
    await user.click(screen.getByRole('button', { name: 'Link login' }));
    expect(
      await screen.findByText('The user is already linked to another member.'),
    ).toBeVisible();

    await user.clear(userIdInput);
    await user.type(userIdInput, 'user_alice');
    await user.click(screen.getByRole('button', { name: 'Link login' }));
    expect(await screen.findByText('Login linked to member.')).toBeVisible();
    expect((await screen.findAllByText('user_alice')).length).toBeGreaterThan(0);
  });
});
