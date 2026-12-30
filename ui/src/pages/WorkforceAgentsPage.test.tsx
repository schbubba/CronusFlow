import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { WorkforceAgentsPage } from './WorkforceAgentsPage';
import { testOrganization, timestamp } from './workforce/testFixtures';

function renderAgentsPage() {
  return render(
    <MemoryRouter
      initialEntries={['/organizations/org_alpha/workforce/agents']}
    >
      <Routes>
        <Route
          path="/organizations/:organizationId/workforce/agents"
          element={<WorkforceAgentsPage />}
        />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('WorkforceAgentsPage', () => {
  it('separates workforce status from service identity and shows conflict and validation errors', async () => {
    const user = userEvent.setup();
    const definitions = [
      {
        definitionId: 'def_1',
        organizationId: 'org_alpha',
        key: 'support',
        name: 'Support agent',
        purpose: 'Answer support questions',
        definitionVersion: '1.0',
        status: 'published',
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 2,
      },
    ];
    const agents = [
      {
        agentId: 'agent_1',
        organizationId: 'org_alpha',
        definitionId: 'def_1',
        displayName: 'Support agent',
        lifecycle: 'active' as string,
        configurationRevision: 1,
        operationalStatus: 'available',
        suspendedReason: null as string | null,
        effectiveFrom: '2026-01-01',
        retiredAt: null,
        supersededByAgentId: null,
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 3,
      },
    ];
    const bindings = [
      {
        bindingId: 'bind_1',
        organizationId: 'org_alpha',
        agentId: 'agent_1',
        serviceIdentityId: 'si_ops',
        bindingRole: 'execution',
        boundAt: timestamp,
        unboundAt: null,
        boundBy: 'u_owner',
      },
    ];
    const capabilities = [
      {
        capabilityId: 'cap_1',
        organizationId: 'org_alpha',
        agentId: 'agent_1',
        capabilityCode: 'ticket.read',
        createdAt: timestamp,
      },
    ];
    const lifecycleEvents: {
      eventId: string;
      organizationId: string;
      agentId: string;
      eventType: string;
      reason: string | null;
      actorPrincipalId: string;
      occurredAt: string;
    }[] = [
      {
        eventId: 'ev_1',
        organizationId: 'org_alpha',
        agentId: 'agent_1',
        eventType: 'provisioned',
        reason: null,
        actorPrincipalId: 'u_owner',
        occurredAt: timestamp,
      },
    ];
    const serviceIdentities = [
      {
        serviceIdentityId: 'si_ops',
        organizationId: 'org_alpha',
        name: 'Ops identity',
        status: 'active',
        roles: [],
        tokens: [],
        createdAt: timestamp,
        updatedAt: timestamp,
      },
      {
        serviceIdentityId: 'si_backup',
        organizationId: 'org_alpha',
        name: 'Backup identity',
        status: 'active',
        roles: [],
        tokens: [],
        createdAt: timestamp,
        updatedAt: timestamp,
      },
    ];

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const base = url.split('?')[0];
      if (base === '/api/organizations' && method === 'GET') {
        return Promise.resolve(reply([testOrganization()]));
      }
      if (base === '/api/organizations/org_alpha/service-identities') {
        return Promise.resolve(reply(serviceIdentities));
      }
      if (base === '/api/organizations/org_alpha/workforce/agent-definitions') {
        if (method === 'GET') {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agentDefinitions: definitions }),
          );
        }
        if (method === 'POST') {
          const body = JSON.parse(String(init?.body)) as { key: string };
          if (body.key === 'support') {
            return Promise.resolve(
              reply(
                { error: 'An agent definition with this key already exists.' },
                409,
              ),
            );
          }
          return Promise.resolve(reply({ ...definitions[0], key: body.key }, 201));
        }
      }
      if (base === '/api/organizations/org_alpha/workforce/agents') {
        if (method === 'GET') {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agents }),
          );
        }
      }
      if (
        base ===
          '/api/organizations/org_alpha/workforce/agents/agent_1/capabilities' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', capabilities }),
        );
      }
      if (
        base ===
          '/api/organizations/org_alpha/workforce/agents/agent_1/lifecycle-events' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', lifecycleEvents }),
        );
      }
      if (
        base ===
        '/api/organizations/org_alpha/workforce/agents/agent_1/service-bindings'
      ) {
        if (method === 'GET') {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', serviceBindings: bindings }),
          );
        }
        if (method === 'POST') {
          const body = JSON.parse(String(init?.body)) as {
            serviceIdentityId: string;
            bindingRole: string;
          };
          if (body.serviceIdentityId === 'si_backup') {
            return Promise.resolve(
              reply(
                {
                  error:
                    'Service identity binding role is invalid for this agent.',
                },
                400,
              ),
            );
          }
          return Promise.resolve(reply(bindings[0], 201));
        }
      }
      if (
        base ===
          '/api/organizations/org_alpha/workforce/agents/agent_1/suspend' &&
        method === 'POST'
      ) {
        const body = JSON.parse(String(init?.body)) as {
          reason?: string | null;
        };
        agents[0] = {
          ...agents[0],
          lifecycle: 'suspended',
          suspendedReason: body.reason ?? null,
          rowVersion: agents[0].rowVersion + 1,
        };
        lifecycleEvents.push({
          ...lifecycleEvents[0],
          eventId: 'ev_2',
          eventType: 'suspended',
          reason: body.reason ?? null,
        });
        return Promise.resolve(reply(agents[0]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderAgentsPage();

    await waitFor(() =>
      expect(
        screen.getByRole('heading', { name: 'AI workforce' }),
      ).toBeVisible(),
    );
    expect(
      await screen.findByRole('columnheader', { name: 'Workforce status' }),
    ).toBeVisible();
    expect(
      screen.getByRole('columnheader', { name: 'Service identity' }),
    ).toBeVisible();
    expect(await screen.findByText('si_ops')).toBeVisible();
    expect(screen.queryByText('Not bound')).not.toBeInTheDocument();
    expect(
      screen.getByText(/Service identity is shown in a separate column/i),
    ).toBeVisible();

    await user.click(
      screen.getByRole('button', { name: 'Details for agent Support agent' }),
    );
    const workforceRegion = await screen.findByRole('region', {
      name: 'Workforce status',
    });
    const serviceRegion = screen.getByRole('region', {
      name: 'Service identity',
    });
    expect(within(workforceRegion).getByText('Active')).toBeVisible();
    expect(within(workforceRegion).queryByText('si_ops')).not.toBeInTheDocument();
    expect(within(serviceRegion).getByText('si_ops')).toBeVisible();
    expect(
      await screen.findByText('ticket.read'),
    ).toBeVisible();
    expect(await screen.findByText('Provisioned')).toBeVisible();

    await user.type(
      screen.getByLabelText('Lifecycle action reason'),
      'Scheduled maintenance',
    );
    await user.click(screen.getByRole('button', { name: 'Suspend agent' }));
    expect(await screen.findByText('Agent suspended.')).toBeVisible();
    await waitFor(() =>
      expect(within(workforceRegion).getByText('Suspended')).toBeVisible(),
    );

    await user.click(screen.getByRole('button', { name: 'Retire agent' }));
    const retireDialog = await screen.findByRole('dialog', {
      name: 'Retire Support agent?',
    });
    expect(retireDialog).toBeVisible();
    await user.click(
      within(retireDialog).getByRole('button', { name: 'Cancel' }),
    );
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    await user.type(screen.getByLabelText('Definition key'), 'support');
    await user.type(screen.getByLabelText('Definition name'), 'Duplicate');
    await user.type(screen.getByLabelText('Purpose'), 'Help customers');
    await user.click(
      screen.getByRole('button', { name: 'Create definition' }),
    );
    expect(
      await screen.findByText(
        'An agent definition with this key already exists.',
      ),
    ).toBeVisible();

    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Service identity' }),
      'si_backup',
    );
    await user.click(
      screen.getByRole('button', { name: 'Bind service identity' }),
    );
    expect(
      await screen.findByText(
        'Service identity binding role is invalid for this agent.',
      ),
    ).toBeVisible();
  });
});
