import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import type { Me } from '../api/client';
import { OrganizationProvider } from '../lib/organizationContext';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { reply } from '../test/reply';
import { WebhooksPage } from './WebhooksPage';

afterEach(() => vi.unstubAllGlobals());

const permissions = ['webhooks.manage'];

const session = {
  mode: 'Network',
  actor: 'owner',
  scopes: ['read', 'run', 'approve', 'admin'],
  kind: 'owner',
  userId: 'u_owner',
  displayName: 'Owner',
  principalType: 'human',
  activeOrganizationId: 'org_1',
  permissions,
};

const orgIdentity = {
  ...session,
  organizations: [
    {
      organizationId: 'org_1',
      name: 'Studio',
      status: 'active',
      isActive: true,
      roles: ['owner'],
      permissions,
      createdAt: '2026-12-19T00:00:00Z',
      updatedAt: '2026-12-19T00:00:00Z',
    },
  ],
} as unknown as Me;

const overview = {
  asOf: '2026-12-27T10:00:00Z',
  catalogueSchemaVersion: 1,
  subscriptions: { active: 1, disabled: 0, total: 1 },
  endpoints: { active: 0, disabled: 0, total: 0 },
  recentSubscriptions: [],
  recentEndpoints: [],
};

const catalogue = {
  schemaVersion: 1,
  maxEnvelopeBytes: 16384,
  events: [
    {
      type: 'run.queued',
      source: 'run',
      description: 'A workflow run was queued.',
      dataFields: ['runSequence'],
    },
    {
      type: 'run.succeeded',
      source: 'run',
      description: 'A workflow run succeeded.',
      dataFields: ['runSequence'],
    },
  ],
};

const subscription = {
  organizationId: 'org_1',
  subscriptionId: 'sub_1',
  name: 'Orders receiver',
  projectId: null,
  targetUrl: 'https://example.com/hook',
  eventTypes: ['run.succeeded'],
  schemaVersion: 1,
  status: 'active',
  version: 1,
  secretUpdatedAt: '2026-12-27T10:00:00Z',
  createdAt: '2026-12-27T09:00:00Z',
  updatedAt: '2026-12-27T10:00:00Z',
  deletedAt: null,
};

const secretStatus = {
  kind: 'subscriptions',
  webhookId: 'sub_1',
  secretSet: true,
  restartRequired: false,
  warning: null,
  secretUpdatedAt: '2026-12-27T10:00:00Z',
};

type Call = { url: string; method: string; init?: RequestInit };

function renderPage(currentSession = session) {
  return render(
    <MemoryRouter initialEntries={['/webhooks']}>
      <SessionPermissionsProvider identity={currentSession}>
        <OrganizationProvider identity={orgIdentity}>
          <WebhooksPage />
        </OrganizationProvider>
      </SessionPermissionsProvider>
    </MemoryRouter>,
  );
}

function baseRoutes(url: string) {
  if (url === '/api/webhooks') {
    return reply(overview);
  }
  if (url === '/api/webhooks/event-catalogue') {
    return reply(catalogue);
  }
  if (url.startsWith('/api/projects?')) {
    return reply([]);
  }
  return null;
}

describe('WebhooksPage', () => {
  it('shows a denied state without write controls for a session without webhooks.manage', async () => {
    renderPage({
      ...session,
      permissions: ['reporting.read'],
    });

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Webhooks' }),
    ).toBeInTheDocument();
    expect(
      screen.getByText('Managing webhooks needs the webhooks.manage permission.'),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Create subscription' }),
    ).not.toBeInTheDocument();
  });

  it('lists subscriptions, creates one and rotates a secret without showing the stored value', async () => {
    const calls: Call[] = [];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      calls.push({ url, method, init });
      if (baseRoutes(url)) {
        return Promise.resolve(baseRoutes(url)!);
      }
      if (url === '/api/webhooks/subscriptions' && method === 'GET') {
        return Promise.resolve(reply({ items: [subscription], count: 1 }));
      }
      if (url === '/api/webhooks/subscriptions' && method === 'POST') {
        const body = JSON.parse(String(init?.body)) as { name: string };
        return Promise.resolve(
          reply(
            { ...subscription, subscriptionId: 'sub_new', name: body.name },
            201,
            { ETag: '"sub_new:1"' },
          ),
        );
      }
      if (url === '/api/webhooks/subscriptions/sub_1/secret' && method === 'GET') {
        return Promise.resolve(reply(secretStatus));
      }
      if (url === '/api/webhooks/subscriptions/sub_new/secret' && method === 'GET') {
        return Promise.resolve(
          reply({ ...secretStatus, webhookId: 'sub_new', secretSet: false }),
        );
      }
      if (url === '/api/webhooks/subscriptions/sub_1' && method === 'GET') {
        return Promise.resolve(reply(subscription, 200, { ETag: '"sub_1:1"' }));
      }
      if (url === '/api/webhooks/subscriptions/sub_1/secret' && method === 'PUT') {
        return Promise.resolve(
          reply({ ...secretStatus, secretUpdatedAt: '2026-12-27T11:00:00Z' }),
        );
      }
      if (url === '/api/webhooks/subscriptions/sub_1/secret' && method === 'DELETE') {
        return Promise.resolve(
          reply({ ...secretStatus, secretSet: false, secretUpdatedAt: null }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();
    renderPage();

    expect(await screen.findByText('Orders receiver')).toBeInTheDocument();
    expect(await screen.findByText(/Secret status:/)).toBeInTheDocument();
    expect(screen.getByText('Set')).toBeInTheDocument();

    await user.type(screen.getByLabelText('Subscription name'), 'Billing receiver');
    await user.type(
      screen.getByLabelText('Target URL'),
      'https://example.com/billing',
    );
    await user.click(screen.getByRole('checkbox', { name: /run\.queued/ }));
    await user.click(screen.getByRole('button', { name: 'Create subscription' }));

    expect(await screen.findByText('Subscription created.')).toBeInTheDocument();
    const createCall = calls.find(
      (call) => call.url === '/api/webhooks/subscriptions' && call.method === 'POST',
    );
    expect(createCall?.init?.headers).toMatchObject({
      'Idempotency-Key': expect.stringContaining('webhook-subscription'),
    });
    expect(JSON.parse(String(createCall?.init?.body))).toEqual({
      name: 'Billing receiver',
      projectId: null,
      targetUrl: 'https://example.com/billing',
      eventTypes: ['run.queued'],
      schemaVersion: 1,
    });

    const secretInput = screen.getByLabelText('Signing secret for Orders receiver');
    await user.type(secretInput, 'new-secret-value-1');
    await user.click(
      screen.getByRole('button', { name: 'Rotate secret for Orders receiver' }),
    );
    expect(await screen.findByText('Secret rotated.')).toBeInTheDocument();
    expect(secretInput).toHaveValue('');
    expect(document.body.textContent).not.toContain('new-secret-value-1');
    const putCall = calls.find(
      (call) =>
        call.url === '/api/webhooks/subscriptions/sub_1/secret' &&
        call.method === 'PUT',
    );
    expect(putCall?.init?.headers).toMatchObject({
      'Idempotency-Key': expect.stringContaining('webhook-subscription-secret'),
      'If-Match': '"sub_1:1"',
    });
    expect(JSON.parse(String(putCall?.init?.body))).toEqual({
      secret: 'new-secret-value-1',
    });

    await user.click(
      screen.getByRole('button', { name: 'Remove secret for Orders receiver' }),
    );
    const removeDialog = screen.getByRole('dialog', {
      name: 'Remove secret for Orders receiver?',
    });
    expect(
      within(removeDialog).getByText(
        'The stored secret is removed. Outbound signing fails until a new secret is set.',
      ),
    ).toBeInTheDocument();
    await user.click(
      within(removeDialog).getByRole('button', { name: 'Remove secret' }),
    );
    expect(await screen.findByText('Secret removed.')).toBeInTheDocument();
    expect(await screen.findByText('Not set')).toBeInTheDocument();
    const deleteSecretCall = calls.find(
      (call) =>
        call.url === '/api/webhooks/subscriptions/sub_1/secret' &&
        call.method === 'DELETE',
    );
    expect(deleteSecretCall?.init?.headers).toMatchObject({
      'Idempotency-Key': expect.stringContaining('webhook-subscription-secret-remove'),
      'If-Match': '"sub_1:1"',
    });
  });

  it('edits, disables and deletes a subscription with ETag preconditions', async () => {
    let items = [subscription];
    const calls: Call[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        calls.push({ url, method, init });
        if (baseRoutes(url)) {
          return Promise.resolve(baseRoutes(url)!);
        }
        if (url === '/api/webhooks/subscriptions' && method === 'GET') {
          return Promise.resolve(reply({ items, count: items.length }));
        }
        if (url === '/api/webhooks/subscriptions/sub_1' && method === 'GET') {
          return Promise.resolve(reply(items[0], 200, { ETag: '"sub_1:1"' }));
        }
        if (url === '/api/webhooks/subscriptions/sub_1' && method === 'PATCH') {
          const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
          items = [{ ...items[0], ...body, version: 2 }];
          return Promise.resolve(reply(items[0], 200, { ETag: '"sub_1:2"' }));
        }
        if (url === '/api/webhooks/subscriptions/sub_1' && method === 'DELETE') {
          items = [];
          return Promise.resolve(reply(null, 204));
        }
        if (url === '/api/webhooks/subscriptions/sub_1/secret') {
          return Promise.resolve(reply(secretStatus));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );
    const user = userEvent.setup();
    renderPage();

    expect(await screen.findByText('Orders receiver')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Edit Orders receiver' }));
    const editName = screen.getByLabelText('Edit subscription name');
    await user.clear(editName);
    await user.type(editName, 'Orders updates');
    await user.click(screen.getByRole('button', { name: 'Save subscription' }));
    expect(
      await screen.findByText('Subscription Orders updates updated.'),
    ).toBeInTheDocument();
    const patchCall = calls.find(
      (call) =>
        call.url === '/api/webhooks/subscriptions/sub_1' && call.method === 'PATCH',
    );
    expect(JSON.parse(String(patchCall?.init?.body))).toMatchObject({
      name: 'Orders updates',
    });

    await user.click(
      await screen.findByRole('button', { name: 'Disable Orders updates' }),
    );
    expect(await screen.findByText('Subscription disabled.')).toBeInTheDocument();
    await user.click(
      await screen.findByRole('button', { name: 'Delete Orders updates' }),
    );
    const dialog = screen.getByRole('dialog', { name: 'Delete subscription?' });
    await user.click(
      within(dialog).getByRole('button', { name: 'Delete subscription' }),
    );
    expect(await screen.findByText('Subscription deleted.')).toBeInTheDocument();
    expect(
      await screen.findByText('No webhook subscriptions yet.'),
    ).toBeInTheDocument();
    const deleteCall = calls.find(
      (call) =>
        call.url === '/api/webhooks/subscriptions/sub_1' &&
        call.method === 'DELETE',
    );
    expect(deleteCall?.init?.headers).toMatchObject({
      'If-Match': expect.any(String),
      'Idempotency-Key': expect.stringContaining('webhook-subscription-delete'),
    });
  });

  it('shows precondition-conflict and vault-unavailable errors in place', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (baseRoutes(url)) {
          return Promise.resolve(baseRoutes(url)!);
        }
        if (url === '/api/webhooks/subscriptions') {
          return Promise.resolve(reply({ items: [subscription], count: 1 }));
        }
        if (url === '/api/webhooks/subscriptions/sub_1' && method === 'GET') {
          return Promise.resolve(reply(subscription, 200, { ETag: '"sub_1:1"' }));
        }
        if (url === '/api/webhooks/subscriptions/sub_1' && method === 'PATCH') {
          return Promise.resolve(
            reply(
              {
                title: 'Precondition failed',
                status: 412,
                code: 'precondition.failed',
                detail: 'The subscription changed. Reload and try again.',
              },
              412,
            ),
          );
        }
        if (url === '/api/webhooks/subscriptions/sub_1/secret') {
          if (method === 'GET') {
            return Promise.resolve(reply(secretStatus));
          }
          if (method === 'PUT') {
            return Promise.resolve(
              reply(
                {
                  title: 'Service unavailable',
                  status: 503,
                  code: 'webhooks.vault-unavailable',
                  detail: 'The runtime secret vault is unavailable.',
                },
                503,
              ),
            );
          }
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );
    const user = userEvent.setup();
    renderPage();

    expect(await screen.findByText('Orders receiver')).toBeInTheDocument();
    expect(
      await screen.findByRole('button', { name: 'Rotate secret for Orders receiver' }),
    ).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Edit Orders receiver' }));
    await user.click(screen.getByRole('button', { name: 'Save subscription' }));
    expect(
      await screen.findByText('The subscription changed. Reload and try again.'),
    ).toBeInTheDocument();

    const secretInput = screen.getByLabelText('Signing secret for Orders receiver');
    await user.clear(secretInput);
    await user.type(secretInput, 'vault-error-secret');
    await user.click(
      screen.getByRole('button', { name: 'Rotate secret for Orders receiver' }),
    );
    expect(
      await screen.findByText('The runtime secret vault is unavailable.'),
    ).toBeInTheDocument();
    expect(secretInput).toHaveValue('vault-error-secret');
  });

  it('retries failed deliveries and resolves an open exception without replaying an unknown outcome', async () => {
    const calls: Call[] = [];
    const failedDelivery = {
      organizationId: 'org_1',
      deliveryId: 'whd_failed',
      subscriptionId: 'sub_1',
      eventId: 'evt_failed',
      status: 'failed',
      attempts: 5,
      timeoutSeconds: 10,
      nextAttemptAt: '2026-12-27T10:00:00Z',
      lastErrorCode: 'http.404',
      lastError: 'The receiver returned HTTP 404.',
      responseStatus: 404,
      createdAt: '2026-12-27T09:00:00Z',
      updatedAt: '2026-12-27T09:05:00Z',
      completedAt: '2026-12-27T09:05:00Z',
      expiresAt: '2027-01-26T09:00:00Z',
    };
    const unknownDelivery = {
      ...failedDelivery,
      deliveryId: 'whd_unknown',
      eventId: 'evt_unknown',
      status: 'unknown',
      lastErrorCode: 'timeout',
      lastError: 'The delivery outcome is unknown after timeout.',
      responseStatus: null,
    };
    const exception = {
      organizationId: 'org_1',
      exceptionId: 'whx_1',
      deliveryId: 'whd_unknown',
      subscriptionId: 'sub_1',
      status: 'open',
      reasonCode: 'timeout',
      detail: 'The receiver outcome is unknown after timeout.',
      resolutionNote: null,
      createdAt: '2026-12-27T09:05:00Z',
      resolvedAt: null,
      updatedAt: '2026-12-27T09:05:00Z',
    };
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        calls.push({ url, method, init });
        if (baseRoutes(url)) {
          return Promise.resolve(baseRoutes(url)!);
        }
        if (url === '/api/webhooks/subscriptions') {
          return Promise.resolve(reply({ items: [subscription], count: 1 }));
        }
        if (url.startsWith('/api/webhooks/deliveries?')) {
          return Promise.resolve(
            reply({ items: [failedDelivery, unknownDelivery], nextCursor: null }),
          );
        }
        if (url === '/api/webhooks/deliveries/whd_unknown') {
          return Promise.resolve(
            reply({ delivery: unknownDelivery, exception }),
          );
        }
        if (
          url === '/api/webhooks/deliveries/whd_failed/retry' &&
          method === 'POST'
        ) {
          return Promise.resolve(
            reply({
              delivery: { ...failedDelivery, status: 'pending' },
              exception: null,
            }),
          );
        }
        if (
          url === '/api/webhooks/delivery-exceptions/whx_1/resolve' &&
          method === 'POST'
        ) {
          return Promise.resolve(
            reply({
              ...exception,
              status: 'resolved',
              resolutionNote: 'Checked receiver',
              resolvedAt: '2026-12-27T11:00:00Z',
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );
    const user = userEvent.setup();
    renderPage();

    await user.click(await screen.findByRole('tab', { name: 'Deliveries' }));
    expect(
      await screen.findByRole('button', { name: 'Retry delivery whd_failed' }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Retry delivery whd_unknown' }),
    ).not.toBeInTheDocument();
    expect(
      await screen.findByText('The receiver outcome is unknown after timeout.'),
    ).toBeInTheDocument();

    await user.click(
      screen.getByRole('button', { name: 'Retry delivery whd_failed' }),
    );
    expect(await screen.findByText('Delivery queued for retry.')).toBeInTheDocument();
    const retryCall = calls.find(
      (call) =>
        call.url === '/api/webhooks/deliveries/whd_failed/retry' &&
        call.method === 'POST',
    );
    expect(retryCall?.init?.headers).toMatchObject({
      'Idempotency-Key': expect.stringContaining('webhook-delivery-retry'),
    });

    await user.type(
      screen.getByLabelText('Resolution note for whx_1'),
      'Checked receiver',
    );
    const exceptionGroup = screen.getByRole('group', {
      name: 'Exception for delivery whd_unknown',
    });
    await user.click(
      within(exceptionGroup).getByRole('button', { name: 'Resolve exception' }),
    );
    expect(await screen.findByText('Exception resolved.')).toBeInTheDocument();
    const resolveCall = calls.find(
      (call) =>
        call.url === '/api/webhooks/delivery-exceptions/whx_1/resolve' &&
        call.method === 'POST',
    );
    expect(JSON.parse(String(resolveCall?.init?.body))).toEqual({
      note: 'Checked receiver',
    });
    expect(resolveCall?.init?.headers).toMatchObject({
      'Idempotency-Key': expect.stringContaining('webhook-exception-resolve'),
    });
  });

  it('shows inbound history with a linked run and retries a failed trigger', async () => {
    const calls: Call[] = [];
    const endpoint = {
      organizationId: 'org_1',
      endpointId: 'whe_1',
      name: 'Orders intake',
      projectId: 'proj_1',
      workflowId: 'e2e-approval',
      workflowVersion: '1.0.0',
      serviceIdentityId: 'svc_1',
      inputMapping: { inputs: { brief: { from: 'body', path: '/brief' } } },
      status: 'active',
      maxBodyBytes: 16384,
      rateLimitPerMinute: 60,
      replayWindowSeconds: 300,
      version: 1,
      secretUpdatedAt: null,
      createdAt: '2026-12-27T09:00:00Z',
      updatedAt: '2026-12-27T09:00:00Z',
      deletedAt: null,
    };
    const receipt = {
      organizationId: 'org_1',
      receiptId: 'whr_1',
      endpointId: 'whe_1',
      eventId: 'evt_in_1',
      status: 'accepted',
      reasonCode: null,
      payloadHash: 'abc',
      payloadBytes: 20,
      triggerId: 'wht_ok',
      receivedAt: '2026-12-27T09:00:00Z',
      expiresAt: '2027-01-26T09:00:00Z',
    };
    const triggerBase = {
      organizationId: 'org_1',
      endpointId: 'whe_1',
      receiptId: 'whr_1',
      requestKey: 'whk_1',
      projectId: 'proj_1',
      workflowId: 'e2e-approval',
      workflowVersion: '1.0.0',
      serviceIdentityId: 'svc_1',
      attempts: 1,
      nextAttemptAt: '2026-12-27T09:00:00Z',
      lastErrorCode: null,
      lastError: null,
      runId: 'run_1',
      createdAt: '2026-12-27T09:00:00Z',
      updatedAt: '2026-12-27T09:01:00Z',
      completedAt: '2026-12-27T09:01:00Z',
      expiresAt: '2027-01-26T09:00:00Z',
    };
    const failedTrigger = {
      ...triggerBase,
      triggerId: 'wht_failed',
      eventId: 'evt_in_2',
      receiptId: 'whr_2',
      status: 'failed',
      attempts: 5,
      lastErrorCode: 'workflow.unavailable',
      lastError: 'Could not start the workflow run.',
      runId: null,
    };
    const okTrigger = {
      ...triggerBase,
      triggerId: 'wht_ok',
      eventId: 'evt_in_1',
      status: 'succeeded',
    };
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        calls.push({ url, method, init });
        if (baseRoutes(url)) {
          return Promise.resolve(baseRoutes(url)!);
        }
        if (url === '/api/webhooks/inbound-endpoints') {
          return Promise.resolve(reply({ items: [endpoint], count: 1 }));
        }
        if (url.startsWith('/api/webhooks/inbound-receipts?')) {
          return Promise.resolve(
            reply({ items: [receipt, { ...receipt, receiptId: 'whr_2', eventId: 'evt_in_2' }], nextCursor: null }),
          );
        }
        if (url.startsWith('/api/webhooks/inbound-triggers?')) {
          return Promise.resolve(
            reply({ items: [failedTrigger, okTrigger], nextCursor: null }),
          );
        }
        if (
          url === '/api/webhooks/inbound-triggers/wht_failed/retry' &&
          method === 'POST'
        ) {
          return Promise.resolve(
            reply({ ...failedTrigger, status: 'pending', attempts: 0 }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );
    const user = userEvent.setup();
    renderPage();

    await user.click(await screen.findByRole('tab', { name: 'Inbound history' }));
    expect((await screen.findAllByText('evt_in_1')).length).toBeGreaterThan(0);
    expect(
      screen.getByRole('link', { name: 'Open run run_1' }),
    ).toHaveAttribute('href', '/runs/run_1');
    expect(screen.getByText('Could not start the workflow run.')).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', { name: 'Retry trigger wht_failed' }),
    );
    expect(await screen.findByText('Trigger queued for retry.')).toBeInTheDocument();
    const retryCall = calls.find(
      (call) =>
        call.url === '/api/webhooks/inbound-triggers/wht_failed/retry' &&
        call.method === 'POST',
    );
    expect(retryCall?.init?.headers).toMatchObject({
      'Idempotency-Key': expect.stringContaining('webhook-trigger-retry'),
    });
  });

  it('creates an inbound endpoint with a typed workflow input mapping', async () => {
    const calls: Call[] = [];
    const project = {
      projectId: 'proj_1',
      name: 'E2E project',
      description: null,
      status: 'active',
      runCount: 0,
      createdAt: '2026-12-27T09:00:00Z',
      updatedAt: '2026-12-27T09:00:00Z',
      organizationId: 'org_1',
    };
    const identity = {
      serviceIdentityId: 'svc_1',
      organizationId: 'org_1',
      name: 'Webhook runner',
      status: 'active',
      roles: ['viewer'],
      createdAt: '2026-12-27T09:00:00Z',
      updatedAt: '2026-12-27T09:00:00Z',
      tokens: [],
    };
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        calls.push({ url, method, init });
        if (url.startsWith('/api/projects?')) {
          return Promise.resolve(reply([project]));
        }
        if (baseRoutes(url)) {
          return Promise.resolve(baseRoutes(url)!);
        }
        if (url === '/api/webhooks/inbound-endpoints' && method === 'GET') {
          return Promise.resolve(reply({ items: [], count: 0 }));
        }
        if (url === '/api/webhooks/inbound-endpoints' && method === 'POST') {
          return Promise.resolve(
            reply(
              {
                organizationId: 'org_1',
                endpointId: 'whe_new',
                name: 'Orders intake',
                projectId: 'proj_1',
                workflowId: 'e2e-approval',
                workflowVersion: '1.0.0',
                serviceIdentityId: 'svc_1',
                inputMapping: {
                  inputs: {
                    brief: { from: 'body', path: '/brief' },
                    note: { from: 'constant', value: 'external-webhook' },
                  },
                },
                status: 'active',
                maxBodyBytes: 16384,
                rateLimitPerMinute: 60,
                replayWindowSeconds: 300,
                version: 1,
                secretUpdatedAt: null,
                createdAt: '2026-12-27T09:00:00Z',
                updatedAt: '2026-12-27T09:00:00Z',
                deletedAt: null,
              },
              201,
            ),
          );
        }
        if (url.startsWith('/api/projects?')) {
          return Promise.resolve(reply([project]));
        }
        if (url === '/api/organizations/org_1/service-identities') {
          return Promise.resolve(reply([identity]));
        }
        if (url === '/api/workflows') {
          return Promise.resolve(
            reply({
              packages: [
                {
                  id: 'e2e-approval',
                  name: 'E2E approval workflow',
                  version: '1.0.0',
                  description: 'Fixture workflow.',
                  path: 'e2e-approval',
                  metadata: {},
                  scope: 'installation',
                },
              ],
              diagnostics: [],
            }),
          );
        }
        if (url === '/api/workflows/e2e-approval/1.0.0') {
          return Promise.resolve(
            reply({
              id: 'e2e-approval',
              name: 'E2E approval workflow',
              version: '1.0.0',
              description: 'Fixture workflow.',
              schema: 'storyforge.workflow/v2',
              path: 'e2e-approval',
              metadata: {},
              runtimeContract: 'storyforge.workflow-runtime/v1',
              requiredCapabilities: [],
              scope: 'installation',
              inputs: [
                {
                  name: 'brief',
                  model: 'models/brief.yaml',
                  required: true,
                  description: 'Short brief.',
                },
                {
                  name: 'note',
                  model: 'models/note.yaml',
                  required: false,
                  description: 'Optional note.',
                },
              ],
              outputs: [],
              inputSchema: {},
              outputSchema: {},
              models: [],
              steps: [],
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );
    const user = userEvent.setup();
    renderPage();

    await user.click(await screen.findByRole('tab', { name: 'Inbound endpoints' }));
    expect(
      await screen.findByRole('option', { name: /E2E approval workflow/ }),
    ).toBeInTheDocument();
    await user.type(screen.getByLabelText('Endpoint name'), 'Orders intake');
    await user.selectOptions(screen.getByLabelText('Project'), 'proj_1');
    await user.selectOptions(screen.getByLabelText('Service identity'), 'svc_1');
    const source = await screen.findByLabelText('Mapping source for note');
    await user.selectOptions(source, 'constant');
    await user.type(screen.getByLabelText('Constant value for note'), 'external-webhook');
    expect(screen.getByLabelText('JSON Pointer for brief')).toHaveValue('/brief');
    await user.click(
      screen.getByRole('button', { name: 'Create inbound endpoint' }),
    );

    expect(
      await screen.findByText('Inbound endpoint created.'),
    ).toBeInTheDocument();
    const createCall = calls.find(
      (call) =>
        call.url === '/api/webhooks/inbound-endpoints' && call.method === 'POST',
    );
    expect(JSON.parse(String(createCall?.init?.body))).toMatchObject({
      name: 'Orders intake',
      projectId: 'proj_1',
      workflowId: 'e2e-approval',
      workflowVersion: '1.0.0',
      serviceIdentityId: 'svc_1',
      status: 'active',
      maxBodyBytes: 16384,
      rateLimitPerMinute: 60,
      replayWindowSeconds: 300,
      inputMapping: {
        inputs: {
          brief: { from: 'body', path: '/brief' },
          note: { from: 'constant', value: 'external-webhook' },
        },
      },
    });
    expect(createCall?.init?.headers).toMatchObject({
      'Idempotency-Key': expect.stringContaining('webhook-endpoint'),
    });
  });

  it('edits, disables and enables an inbound endpoint and rotates then removes its secret', async () => {
    const calls: Call[] = [];
    const project = {
      projectId: 'proj_1',
      name: 'E2E project',
      description: null,
      status: 'active',
      runCount: 0,
      createdAt: '2026-12-27T09:00:00Z',
      updatedAt: '2026-12-27T09:00:00Z',
      organizationId: 'org_1',
    };
    const identity = {
      serviceIdentityId: 'svc_1',
      organizationId: 'org_1',
      name: 'Webhook runner',
      status: 'active',
      roles: ['viewer'],
      createdAt: '2026-12-27T09:00:00Z',
      updatedAt: '2026-12-27T09:00:00Z',
      tokens: [],
    };
    let endpoint = {
      organizationId: 'org_1',
      endpointId: 'whe_1',
      name: 'Orders intake',
      projectId: 'proj_1',
      workflowId: 'e2e-approval',
      workflowVersion: '1.0.0',
      serviceIdentityId: 'svc_1',
      inputMapping: { inputs: { brief: { from: 'body', path: '/brief' } } },
      status: 'active',
      maxBodyBytes: 16384,
      rateLimitPerMinute: 60,
      replayWindowSeconds: 300,
      version: 1,
      secretUpdatedAt: '2026-12-27T10:00:00Z',
      createdAt: '2026-12-27T09:00:00Z',
      updatedAt: '2026-12-27T10:00:00Z',
      deletedAt: null,
    };
    const endpointSecret = {
      kind: 'inbound',
      webhookId: 'whe_1',
      secretSet: true,
      restartRequired: false,
      warning: null,
      secretUpdatedAt: '2026-12-27T10:00:00Z',
    };
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        calls.push({ url, method, init });
        if (url.startsWith('/api/projects?')) {
          return Promise.resolve(reply([project]));
        }
        if (baseRoutes(url)) {
          return Promise.resolve(baseRoutes(url)!);
        }
        if (url === '/api/webhooks/inbound-endpoints' && method === 'GET') {
          return Promise.resolve(reply({ items: [endpoint], count: 1 }));
        }
        if (url === '/api/webhooks/inbound-endpoints/whe_1' && method === 'GET') {
          return Promise.resolve(reply(endpoint, 200, { ETag: '"whe_1:1"' }));
        }
        if (url === '/api/webhooks/inbound-endpoints/whe_1' && method === 'PATCH') {
          const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
          endpoint = { ...endpoint, ...body, version: 2 };
          return Promise.resolve(reply(endpoint, 200, { ETag: '"whe_1:2"' }));
        }
        if (url === '/api/webhooks/inbound-endpoints/whe_1/secret') {
          if (method === 'GET') {
            return Promise.resolve(reply(endpointSecret));
          }
          if (method === 'PUT') {
            return Promise.resolve(
              reply({ ...endpointSecret, secretUpdatedAt: '2026-12-27T11:00:00Z' }),
            );
          }
          if (method === 'DELETE') {
            return Promise.resolve(
              reply({ ...endpointSecret, secretSet: false, secretUpdatedAt: null }),
            );
          }
        }
        if (url === '/api/organizations/org_1/service-identities') {
          return Promise.resolve(reply([identity]));
        }
        if (url === '/api/workflows') {
          return Promise.resolve(
            reply({
              packages: [
                {
                  id: 'e2e-approval',
                  name: 'E2E approval workflow',
                  version: '1.0.0',
                  description: 'Fixture workflow.',
                  path: 'e2e-approval',
                  metadata: {},
                  scope: 'installation',
                },
              ],
              diagnostics: [],
            }),
          );
        }
        if (url === '/api/workflows/e2e-approval/1.0.0') {
          return Promise.resolve(
            reply({
              id: 'e2e-approval',
              name: 'E2E approval workflow',
              version: '1.0.0',
              description: 'Fixture workflow.',
              schema: 'storyforge.workflow/v2',
              path: 'e2e-approval',
              metadata: {},
              runtimeContract: 'storyforge.workflow-runtime/v1',
              requiredCapabilities: [],
              scope: 'installation',
              inputs: [
                {
                  name: 'brief',
                  model: 'models/brief.yaml',
                  required: true,
                  description: 'Short brief.',
                },
              ],
              outputs: [],
              inputSchema: {},
              outputSchema: {},
              models: [],
              steps: [],
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );
    const user = userEvent.setup();
    renderPage();

    await user.click(await screen.findByRole('tab', { name: 'Inbound endpoints' }));
    await user.click(
      await screen.findByRole('button', { name: 'Edit Orders intake' }),
    );
    expect(await screen.findByLabelText('JSON Pointer for brief')).toHaveValue(
      '/brief',
    );
    const nameInput = screen.getByLabelText('Endpoint name');
    await user.clear(nameInput);
    await user.type(nameInput, 'Orders intake updated');
    await user.click(
      screen.getByRole('button', { name: 'Save inbound endpoint' }),
    );
    expect(
      await screen.findByText('Inbound endpoint updated.'),
    ).toBeInTheDocument();
    const patchCall = calls.find(
      (call) =>
        call.url === '/api/webhooks/inbound-endpoints/whe_1' &&
        call.method === 'PATCH',
    );
    expect(JSON.parse(String(patchCall?.init?.body))).toMatchObject({
      name: 'Orders intake updated',
      inputMapping: { inputs: { brief: { from: 'body', path: '/brief' } } },
    });
    expect(patchCall?.init?.headers).toMatchObject({
      'If-Match': '"whe_1:1"',
      'Idempotency-Key': expect.stringContaining('webhook-endpoint-update'),
    });

    const secretInput = await screen.findByLabelText(
      'Signing secret for Orders intake updated',
    );
    await user.type(secretInput, 'endpoint-secret-value');
    await user.click(
      screen.getByRole('button', {
        name: 'Rotate secret for Orders intake updated',
      }),
    );
    expect(await screen.findByText('Secret rotated.')).toBeInTheDocument();
    const putCall = calls.find(
      (call) =>
        call.url === '/api/webhooks/inbound-endpoints/whe_1/secret' &&
        call.method === 'PUT',
    );
    expect(putCall?.init?.headers).toMatchObject({
      'If-Match': expect.any(String),
      'Idempotency-Key': expect.stringContaining('webhook-endpoint-secret'),
    });

    await user.click(
      screen.getByRole('button', {
        name: 'Remove secret for Orders intake updated',
      }),
    );
    const removeDialog = screen.getByRole('dialog', {
      name: 'Remove secret for Orders intake updated?',
    });
    expect(
      within(removeDialog).getByText(
        'The stored secret is removed. Inbound verification fails until a new secret is set.',
      ),
    ).toBeInTheDocument();
    await user.click(
      within(removeDialog).getByRole('button', { name: 'Remove secret' }),
    );
    expect(await screen.findByText('Secret removed.')).toBeInTheDocument();
    expect(
      calls.some(
        (call) =>
          call.url === '/api/webhooks/inbound-endpoints/whe_1/secret' &&
          call.method === 'DELETE',
      ),
    ).toBe(true);

    await user.click(
      screen.getByRole('button', { name: 'Disable Orders intake updated' }),
    );
    expect(
      await screen.findByText('Inbound endpoint disabled.'),
    ).toBeInTheDocument();
    await user.click(
      await screen.findByRole('button', { name: 'Enable Orders intake updated' }),
    );
    expect(
      await screen.findByText('Inbound endpoint enabled.'),
    ).toBeInTheDocument();
  });
});
