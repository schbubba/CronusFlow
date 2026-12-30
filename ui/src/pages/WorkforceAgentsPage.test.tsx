import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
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

function baseAgent(agentId: string, displayName: string) {
  return {
    agentId,
    organizationId: 'org_alpha',
    definitionId: 'def_1',
    displayName,
    lifecycle: 'active',
    configurationRevision: 1,
    operationalStatus: 'available',
    suspendedReason: null,
    effectiveFrom: '2026-01-01',
    retiredAt: null,
    supersededByAgentId: null,
    createdAt: timestamp,
    updatedAt: timestamp,
    rowVersion: 3,
  };
}

function baseBinding(
  bindingId: string,
  agentId: string,
  serviceIdentityId: string,
) {
  return {
    bindingId,
    organizationId: 'org_alpha',
    agentId,
    serviceIdentityId,
    bindingRole: 'execution',
    boundAt: timestamp,
    unboundAt: null,
    boundBy: 'u_owner',
  };
}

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

  const bindingFailureCases: Array<[
    string,
    () => Promise<Response>,
    string,
  ]> = [
    [
      'permission',
      () =>
        Promise.resolve(
          reply(
            {
              error:
                'You do not have permission to view service identity bindings.',
            },
            403,
          ),
        ),
      'You do not have permission to view service identity bindings.',
    ],
    [
      'network',
      () => Promise.reject(new TypeError('Failed to fetch')),
      'Cannot reach the host. Check that it is running and try again.',
    ],
  ];

  it.each(bindingFailureCases)(
    'shows a %s error instead of Not bound when agent bindings cannot be loaded',
    async (_failure, failingResponse, expectedMessage) => {
      const definitions = [
        {
          definitionId: 'def_1',
          organizationId: 'org_alpha',
          key: 'support',
          name: 'Support agent',
          purpose: 'Answer support questions',
          definitionVersion: '1.0.0',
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
          lifecycle: 'active',
          configurationRevision: 1,
          operationalStatus: 'available',
          suspendedReason: null,
          effectiveFrom: '2026-01-01',
          retiredAt: null,
          supersededByAgentId: null,
          createdAt: timestamp,
          updatedAt: timestamp,
          rowVersion: 3,
        },
      ];
      const fetchMock = vi.fn(
        (input: RequestInfo | URL, init?: RequestInit) => {
          const url = String(input);
          const method = init?.method ?? 'GET';
          const base = url.split('?')[0];
          if (base === '/api/organizations' && method === 'GET') {
            return Promise.resolve(reply([testOrganization()]));
          }
          if (
            base === '/api/organizations/org_alpha/service-identities' &&
            method === 'GET'
          ) {
            return Promise.resolve(reply([]));
          }
          if (
            base ===
              '/api/organizations/org_alpha/workforce/agent-definitions' &&
            method === 'GET'
          ) {
            return Promise.resolve(
              reply({
                organizationId: 'org_alpha',
                agentDefinitions: definitions,
              }),
            );
          }
          if (
            base === '/api/organizations/org_alpha/workforce/agents' &&
            method === 'GET'
          ) {
            return Promise.resolve(
              reply({ organizationId: 'org_alpha', agents }),
            );
          }
          if (
            base ===
              '/api/organizations/org_alpha/workforce/agents/agent_1/service-bindings' &&
            method === 'GET'
          ) {
            return failingResponse();
          }
          return Promise.resolve(reply({ error: 'not found' }, 404));
        },
      );
      vi.stubGlobal('fetch', fetchMock);

      renderAgentsPage();

      await waitFor(() =>
        expect(
          screen.getByRole('heading', { name: 'AI workforce' }),
        ).toBeVisible(),
      );
      expect(
        (await screen.findAllByRole('rowheader', { name: 'Support agent' }))
          .length,
      ).toBeGreaterThan(0);
      expect(
        await screen.findByText(
          'Could not load service identity bindings',
        ),
      ).toBeVisible();
      expect(screen.getByText(expectedMessage)).toBeVisible();
      expect(screen.getByText('Bindings unavailable')).toBeVisible();
      expect(screen.queryByText('Not bound')).not.toBeInTheDocument();
    },
  );

  it('shows partial binding failures and recovers after retry', async () => {
    const user = userEvent.setup();
    const agents = [
      baseAgent('agent_1', 'Support agent'),
      baseAgent('agent_2', 'Billing agent'),
    ];
    const bindingsAgent1 = [baseBinding('bind_1', 'agent_1', 'si_ops')];
    const bindingsAgent2 = [baseBinding('bind_2', 'agent_2', 'si_backup')];
    let billingAttempts = 0;
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        const base = url.split('?')[0];
        if (base === '/api/organizations' && method === 'GET') {
          return Promise.resolve(reply([testOrganization()]));
        }
        if (
          base === '/api/organizations/org_alpha/service-identities' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([]));
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agent-definitions' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agentDefinitions: [] }),
          );
        }
        if (
          base === '/api/organizations/org_alpha/workforce/agents' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agents }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_1/service-bindings' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({
              organizationId: 'org_alpha',
              serviceBindings: bindingsAgent1,
            }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_2/service-bindings' &&
          method === 'GET'
        ) {
          billingAttempts += 1;
          if (billingAttempts === 1) {
            return Promise.resolve(
              reply({ error: 'Temporary binding failure.' }, 503),
            );
          }
          return Promise.resolve(
            reply({
              organizationId: 'org_alpha',
              serviceBindings: bindingsAgent2,
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderAgentsPage();

    await waitFor(() =>
      expect(
        screen.getByRole('heading', { name: 'AI workforce' }),
      ).toBeVisible(),
    );
    expect(
      await screen.findByText('Could not load service identity bindings'),
    ).toBeVisible();
    expect(screen.getByText('Temporary binding failure.')).toBeVisible();
    expect(screen.getByText('si_ops')).toBeVisible();
    expect(screen.getByText('Bindings unavailable')).toBeVisible();
    expect(screen.queryByText('Not bound')).not.toBeInTheDocument();

    await user.click(
      screen.getByRole('button', { name: 'Reload AI workforce' }),
    );
    await waitFor(() =>
      expect(
        screen.queryByText('Could not load service identity bindings'),
      ).not.toBeInTheDocument(),
    );
    expect(await screen.findByText('si_backup')).toBeVisible();
    expect(screen.queryByText('Bindings unavailable')).not.toBeInTheDocument();
    expect(billingAttempts).toBe(2);
  });

  it('shows and retries a service identity load error', async () => {
    const user = userEvent.setup();
    let identityAttempts = 0;
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        const base = url.split('?')[0];
        if (base === '/api/organizations' && method === 'GET') {
          return Promise.resolve(reply([testOrganization()]));
        }
        if (
          base === '/api/organizations/org_alpha/service-identities' &&
          method === 'GET'
        ) {
          identityAttempts += 1;
          if (identityAttempts === 1) {
            return Promise.resolve(
              reply({ error: 'Service identities are unavailable.' }, 503),
            );
          }
          return Promise.resolve(reply([]));
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agent-definitions' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agentDefinitions: [] }),
          );
        }
        if (
          base === '/api/organizations/org_alpha/workforce/agents' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agents: [] }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderAgentsPage();

    await waitFor(() =>
      expect(
        screen.getByRole('heading', { name: 'AI workforce' }),
      ).toBeVisible(),
    );
    expect(
      await screen.findByText('Could not load service identities'),
    ).toBeVisible();
    expect(
      screen.getByText('Service identities are unavailable.'),
    ).toBeVisible();

    await user.click(
      screen.getByRole('button', { name: 'Reload service identities' }),
    );
    await waitFor(() =>
      expect(
        screen.queryByText('Could not load service identities'),
      ).not.toBeInTheDocument(),
    );
    expect(identityAttempts).toBe(2);
  });

  it('clears old agent relations and hides false empty states when detail loading fails', async () => {
    const user = userEvent.setup();
    const agents = [
      baseAgent('agent_1', 'Support agent'),
      baseAgent('agent_2', 'Billing agent'),
    ];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        const base = url.split('?')[0];
        if (base === '/api/organizations' && method === 'GET') {
          return Promise.resolve(reply([testOrganization()]));
        }
        if (
          base === '/api/organizations/org_alpha/service-identities' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([]));
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agent-definitions' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agentDefinitions: [] }),
          );
        }
        if (
          base === '/api/organizations/org_alpha/workforce/agents' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agents }),
          );
        }
        if (
          base ===
          '/api/organizations/org_alpha/workforce/agents/agent_1/service-bindings' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({
              organizationId: 'org_alpha',
              serviceBindings: [baseBinding('bind_1', 'agent_1', 'si_ops')],
            }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_2/service-bindings' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', serviceBindings: [] }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_1/capabilities' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', capabilities: [] }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_1/lifecycle-events' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', lifecycleEvents: [] }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_2/capabilities' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', capabilities: [] }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_2/lifecycle-events' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ error: 'Agent history is unavailable.' }, 503),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderAgentsPage();

    await waitFor(() =>
      expect(
        screen.getByRole('heading', { name: 'AI workforce' }),
      ).toBeVisible(),
    );
    await user.click(
      await screen.findByRole('button', {
        name: 'Details for agent Support agent',
      }),
    );
    const detailsRegion = await screen.findByRole('region', {
      name: 'Service identity',
    });
    expect(await within(detailsRegion).findByText('si_ops')).toBeVisible();

    await user.click(
      await screen.findByRole('button', {
        name: 'Details for agent Billing agent',
      }),
    );
    expect(
      await screen.findByText('Agent history is unavailable.'),
    ).toBeVisible();
    const updatedRegion = screen.getByRole('region', {
      name: 'Service identity',
    });
    expect(within(updatedRegion).queryByText('si_ops')).not.toBeInTheDocument();
    expect(
      within(updatedRegion).queryByText(
        'No service identity is bound to this agent.',
      ),
    ).not.toBeInTheDocument();
  });

  it('clears a binding error banner when agent details load the bindings', async () => {
    const user = userEvent.setup();
    const agents = [baseAgent('agent_1', 'Support agent')];
    const bindings = [baseBinding('bind_1', 'agent_1', 'si_ops')];
    let bindingAttempts = 0;
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        const base = url.split('?')[0];
        if (base === '/api/organizations' && method === 'GET') {
          return Promise.resolve(reply([testOrganization()]));
        }
        if (
          base === '/api/organizations/org_alpha/service-identities' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([]));
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agent-definitions' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agentDefinitions: [] }),
          );
        }
        if (
          base === '/api/organizations/org_alpha/workforce/agents' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agents }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_1/service-bindings' &&
          method === 'GET'
        ) {
          bindingAttempts += 1;
          if (bindingAttempts === 1) {
            return Promise.resolve(
              reply({ error: 'Temporary binding failure.' }, 503),
            );
          }
          return Promise.resolve(
            reply({
              organizationId: 'org_alpha',
              serviceBindings: bindings,
            }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_1/capabilities' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', capabilities: [] }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_1/lifecycle-events' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', lifecycleEvents: [] }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderAgentsPage();

    await waitFor(() =>
      expect(
        screen.getByRole('heading', { name: 'AI workforce' }),
      ).toBeVisible(),
    );
    expect(
      await screen.findByText('Could not load service identity bindings'),
    ).toBeVisible();
    expect(screen.getByText('Bindings unavailable')).toBeVisible();

    await user.click(
      await screen.findByRole('button', {
        name: 'Details for agent Support agent',
      }),
    );
    const detailsRegion = await screen.findByRole('region', {
      name: 'Service identity',
    });
    expect(await within(detailsRegion).findByText('si_ops')).toBeVisible();
    expect(
      screen.queryByText('Could not load service identity bindings'),
    ).not.toBeInTheDocument();
    expect(screen.queryByText('Bindings unavailable')).not.toBeInTheDocument();
    expect(bindingAttempts).toBe(2);
  });

  it('ignores an older agent detail response after switching agents', async () => {
    const user = userEvent.setup();
    const agents = [
      baseAgent('agent_1', 'Support agent'),
      baseAgent('agent_2', 'Billing agent'),
    ];
    let agent1BindingCalls = 0;
    let agent2BindingCalls = 0;
    let resolveAgent1Details: ((response: Response) => void) | null = null;
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        const base = url.split('?')[0];
        if (base === '/api/organizations' && method === 'GET') {
          return Promise.resolve(reply([testOrganization()]));
        }
        if (
          base === '/api/organizations/org_alpha/service-identities' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([]));
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agent-definitions' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agentDefinitions: [] }),
          );
        }
        if (
          base === '/api/organizations/org_alpha/workforce/agents' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agents }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_1/capabilities' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', capabilities: [] }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_1/lifecycle-events' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', lifecycleEvents: [] }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_1/service-bindings' &&
          method === 'GET'
        ) {
          agent1BindingCalls += 1;
          if (agent1BindingCalls === 1) {
            return Promise.resolve(
              reply({ organizationId: 'org_alpha', serviceBindings: [] }),
            );
          }
          return new Promise<Response>((resolve) => {
            resolveAgent1Details = resolve;
          });
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_2/capabilities' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', capabilities: [] }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_2/lifecycle-events' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', lifecycleEvents: [] }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_2/service-bindings' &&
          method === 'GET'
        ) {
          agent2BindingCalls += 1;
          if (agent2BindingCalls === 1) {
            return Promise.resolve(
              reply({ organizationId: 'org_alpha', serviceBindings: [] }),
            );
          }
          return Promise.resolve(
            reply({
              organizationId: 'org_alpha',
              serviceBindings: [baseBinding('bind_2', 'agent_2', 'si_backup')],
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderAgentsPage();

    await waitFor(() =>
      expect(
        screen.getByRole('heading', { name: 'AI workforce' }),
      ).toBeVisible(),
    );
    await user.click(
      await screen.findByRole('button', {
        name: 'Details for agent Support agent',
      }),
    );
    await waitFor(() => expect(resolveAgent1Details).not.toBeNull());

    await user.click(
      screen.getByRole('button', { name: 'Details for agent Billing agent' }),
    );
    const detailsRegion = await screen.findByRole('region', {
      name: 'Service identity',
    });
    expect(await within(detailsRegion).findByText('si_backup')).toBeVisible();

    await act(async () => {
      resolveAgent1Details!(
        reply({
          organizationId: 'org_alpha',
          serviceBindings: [baseBinding('bind_1', 'agent_1', 'si_ops')],
        }),
      );
    });
    const updatedRegion = screen.getByRole('region', {
      name: 'Service identity',
    });
    expect(within(updatedRegion).getByText('si_backup')).toBeVisible();
    expect(within(updatedRegion).queryByText('si_ops')).not.toBeInTheDocument();
  });

  it('keeps the binding error and unavailable state when a reload fails before relation load', async () => {
    const user = userEvent.setup();
    const agents = [baseAgent('agent_1', 'Support agent')];
    let definitionAttempts = 0;
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        const base = url.split('?')[0];
        if (base === '/api/organizations' && method === 'GET') {
          return Promise.resolve(reply([testOrganization()]));
        }
        if (
          base === '/api/organizations/org_alpha/service-identities' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([]));
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agent-definitions' &&
          method === 'GET'
        ) {
          definitionAttempts += 1;
          if (definitionAttempts === 1) {
            return Promise.resolve(
              reply({ organizationId: 'org_alpha', agentDefinitions: [] }),
            );
          }
          return Promise.resolve(
            reply({ error: 'Reload failed.' }, 503),
          );
        }
        if (
          base === '/api/organizations/org_alpha/workforce/agents' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agents }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_1/service-bindings' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ error: 'Temporary binding failure.' }, 503),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderAgentsPage();

    await waitFor(() =>
      expect(
        screen.getByRole('heading', { name: 'AI workforce' }),
      ).toBeVisible(),
    );
    expect(
      await screen.findByText('Could not load service identity bindings'),
    ).toBeVisible();
    expect(screen.getByText('Bindings unavailable')).toBeVisible();

    await user.click(
      screen.getByRole('button', { name: 'Reload AI workforce' }),
    );
    expect(await screen.findByText('Reload failed.')).toBeVisible();
    expect(
      screen.getByText('Could not load service identity bindings'),
    ).toBeVisible();
    expect(screen.getByText('Bindings unavailable')).toBeVisible();
    expect(screen.queryByText('Not bound')).not.toBeInTheDocument();
  });

  it('keeps the newest result when agent page reloads overlap', async () => {
    let agentAttempts = 0;
    let resolveOld: ((response: Response) => void) | null = null;
    let resolveNew: ((response: Response) => void) | null = null;
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        const base = url.split('?')[0];
        if (base === '/api/organizations' && method === 'GET') {
          return Promise.resolve(reply([testOrganization()]));
        }
        if (
          base === '/api/organizations/org_alpha/service-identities' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([]));
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agent-definitions' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', agentDefinitions: [] }),
          );
        }
        if (
          base === '/api/organizations/org_alpha/workforce/agents' &&
          method === 'GET'
        ) {
          agentAttempts += 1;
          if (agentAttempts === 1) {
            return Promise.resolve(
              reply({ error: 'Initial failure.' }, 503),
            );
          }
          return new Promise<Response>((resolve) => {
            if (agentAttempts === 2) {
              resolveOld = resolve;
            } else {
              resolveNew = resolve;
            }
          });
        }
        if (
          base ===
            '/api/organizations/org_alpha/workforce/agents/agent_new/service-bindings' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', serviceBindings: [] }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderAgentsPage();

    await waitFor(() =>
      expect(
        screen.getByRole('heading', { name: 'AI workforce' }),
      ).toBeVisible(),
    );
    await screen.findByText('Initial failure.');
    const reload = screen.getByRole('button', {
      name: 'Reload AI workforce',
    });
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
          agents: [baseAgent('agent_new', 'New agent')],
        }),
      );
    });
    expect(
      await screen.findByRole('rowheader', { name: 'New agent' }),
    ).toBeVisible();

    await act(async () => {
      resolveOld!(
        reply({
          organizationId: 'org_alpha',
          agents: [baseAgent('agent_old', 'Old agent')],
        }),
      );
    });
    expect(
      screen.getByRole('rowheader', { name: 'New agent' }),
    ).toBeVisible();
    expect(
      screen.queryByRole('rowheader', { name: 'Old agent' }),
    ).not.toBeInTheDocument();
  });
});
