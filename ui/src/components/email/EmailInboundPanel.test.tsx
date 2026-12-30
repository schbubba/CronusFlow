import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../../test/reply';
import { EmailInboundPanel } from './EmailInboundPanel';

afterEach(() => vi.unstubAllGlobals());

type Request = { url: string; method: string; headers: Record<string, string>; body?: unknown };

const connection = {
  connectionId: 'emc_1',
  name: 'Support mailbox',
  providerKind: 'local_smtp_imap',
  status: 'active',
  config: {},
  grantedScopes: [],
  capabilities: ['verify', 'send', 'fetch'],
  accountLabel: 'support@example.com',
  secretSet: true,
  vaultAvailable: true,
  version: 1,
  createdAt: '2027-03-01T00:00:00Z',
  updatedAt: '2027-03-01T00:00:00Z',
};

const binding = {
  bindingId: 'emb_1',
  connectionId: 'emc_1',
  name: 'Support inbound',
  projectId: 'project_1',
  workflowId: 'example-story',
  workflowVersion: '1.0.0',
  serviceIdentityId: 'svc_1',
  mapping: { inputs: {} },
  senderAllowlist: ['alice@example.com'],
  senderAuthPolicy: 'trusted_relay',
  maxMessageBytes: 262144,
  maxMessagesPerPoll: 20,
  processingIntervalSeconds: 60,
  status: 'active',
  version: 1,
  createdAt: '2027-03-01T00:00:00Z',
  updatedAt: '2027-03-01T00:00:00Z',
  cursor: {
    bindingId: 'emb_1',
    connectionId: 'emc_1',
    mailboxKey: 'local_smtp_imap:INBOX',
    uidValidity: 42,
    lastUid: 6,
    lastSuccessAt: '2027-03-01T00:00:00Z',
    version: 1,
    updatedAt: '2027-03-01T00:00:00Z',
  },
};

const quarantined = {
  receiptId: 'emr_1',
  connectionId: 'emc_1',
  bindingId: 'emb_1',
  mailboxKey: 'local_smtp_imap:INBOX',
  providerMessageId: 'imap:INBOX:42:1',
  payloadHash: 'a'.repeat(64),
  senderAuthResult: 'unavailable',
  senderAuthEvidence: 'spf=none;dkim=none;dmarc=none',
  status: 'quarantined',
  reasonCode: 'sender.auth_unavailable',
  receivedAt: '2027-03-01T00:00:00Z',
  expiresAt: '2027-03-31T00:00:00Z',
};

function installFetch(handler: (request: Request) => Response | Promise<Response>) {
  const requests: Request[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const captured: Request = {
        url: String(input),
        method: (init?.method ?? 'GET').toUpperCase(),
        headers: (init?.headers ?? {}) as Record<string, string>,
        body:
          init?.body && typeof init.body === 'string'
            ? JSON.parse(init.body)
            : undefined,
      };
      requests.push(captured);
      return handler(captured);
    }),
  );
  return requests;
}

describe('EmailInboundPanel', () => {
  it('releases a quarantined receipt with an override reason, ETag and idempotency', async () => {
    let released = false;
    const requests = installFetch((request) => {
      if (request.method === 'GET' && request.url === '/api/email/connections') {
        return reply({ items: [connection] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-bindings') {
        return reply({ items: [binding] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-receipts') {
        return reply({ items: [] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-quarantine') {
        return reply({ items: released ? [] : [quarantined] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-triggers') {
        return reply({ items: [] });
      }
      if (
        request.method === 'POST' &&
        request.url === '/api/email/inbound-receipts/emr_1/release'
      ) {
        released = true;
        return reply({
          receipt: { ...quarantined, status: 'accepted', triggerId: 'emt_1' },
          trigger: {
            triggerId: 'emt_1',
            receiptId: 'emr_1',
            bindingId: 'emb_1',
            projectId: 'project_1',
            workflowId: 'example-story',
            workflowVersion: '1.0.0',
            serviceIdentityId: 'svc_1',
            status: 'pending',
            attempts: 0,
            maxAttempts: 5,
            nextAttemptAt: '2027-03-01T00:00:00Z',
            createdAt: '2027-03-01T00:00:00Z',
            updatedAt: '2027-03-01T00:00:00Z',
            expiresAt: '2027-03-31T00:00:00Z',
          },
        });
      }
      throw new Error(`Unexpected request: ${request.method} ${request.url}`);
    });
    const user = userEvent.setup();
    render(<EmailInboundPanel canManage canWrite />);

    expect(await screen.findByText('Support inbound')).toBeInTheDocument();
    expect(screen.getByText(/sender\.auth_unavailable/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Release' })).toBeDisabled();
    await user.type(
      screen.getByLabelText('Release reason for emr_1'),
      'Reviewed in provider mailbox',
    );
    await user.click(screen.getByRole('button', { name: 'Release' }));
    expect(
      await screen.findByText('Quarantined message released and trigger queued.'),
    ).toBeInTheDocument();
    const release = requests.find((request) => request.url.endsWith('/emr_1/release'));
    expect(release?.headers['If-Match']).toBe('"emr_1"');
    expect(release?.headers['Idempotency-Key']).toBeTruthy();
    expect(release?.body).toEqual({ reason: 'Reviewed in provider mailbox' });
  });

  it('rejects a quarantined receipt and hides controls without permission', async () => {
    let rejected = false;
    const requests = installFetch((request) => {
      if (request.method === 'GET' && request.url === '/api/email/connections') {
        return reply({ items: [connection] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-bindings') {
        return reply({ items: [binding] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-receipts') {
        return reply({ items: [] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-quarantine') {
        return reply({ items: rejected ? [] : [quarantined] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-triggers') {
        return reply({ items: [] });
      }
      if (
        request.method === 'POST' &&
        request.url === '/api/email/inbound-receipts/emr_1/reject'
      ) {
        rejected = true;
        return reply({ ...quarantined, status: 'rejected', reasonCode: 'human.rejected' });
      }
      throw new Error(`Unexpected request: ${request.method} ${request.url}`);
    });
    const user = userEvent.setup();
    const { unmount } = render(<EmailInboundPanel canManage={false} canWrite={false} />);
    expect(await screen.findByText('Support inbound')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Disable binding' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Release' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reject' })).not.toBeInTheDocument();
    unmount();

    render(<EmailInboundPanel canManage canWrite />);
    expect(await screen.findByText(/sender\.auth_unavailable/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Reject' }));
    expect(
      await screen.findByText('Quarantined message rejected.'),
    ).toBeInTheDocument();
    const reject = requests.find((request) => request.url.endsWith('/emr_1/reject'));
    expect(reject?.headers['If-Match']).toBe('"emr_1"');
    expect(reject?.headers['Idempotency-Key']).toBeTruthy();
    await waitFor(() => expect(rejected).toBe(true));
  });

  it('creates an inbound binding with a parsed mapping and sender allowlist', async () => {
    let created = false;
    const requests = installFetch((request) => {
      if (request.method === 'GET' && request.url === '/api/email/connections') {
        return reply({ items: [connection] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-bindings') {
        return reply({ items: created ? [binding] : [] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-receipts') {
        return reply({ items: [] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-quarantine') {
        return reply({ items: [] });
      }
      if (request.method === 'GET' && request.url === '/api/email/inbound-triggers') {
        return reply({ items: [] });
      }
      if (request.method === 'POST' && request.url === '/api/email/inbound-bindings') {
        created = true;
        return reply(binding, 201);
      }
      throw new Error(`Unexpected request: ${request.method} ${request.url}`);
    });
    const user = userEvent.setup();
    render(<EmailInboundPanel canManage canWrite />);
    await user.click(await screen.findByRole('button', { name: 'New inbound binding' }));
    await user.selectOptions(screen.getByLabelText('Binding connection'), 'emc_1');
    await user.type(screen.getByLabelText('Binding name'), 'New inbound');
    await user.type(screen.getByLabelText('Binding project id'), 'project_1');
    await user.type(screen.getByLabelText('Binding workflow id'), 'example-story');
    await user.type(screen.getByLabelText('Binding service identity id'), 'svc_1');
    await user.type(
      screen.getByLabelText('Binding sender allowlist'),
      'alice@example.com, @example.org',
    );
    await user.click(screen.getByRole('button', { name: 'Create binding' }));
    expect(await screen.findByText('Inbound binding created.')).toBeInTheDocument();
    const create = requests.find(
      (request) =>
        request.method === 'POST' && request.url === '/api/email/inbound-bindings',
    );
    expect(create?.headers['Idempotency-Key']).toBeTruthy();
    expect(create?.body).toMatchObject({
      connectionId: 'emc_1',
      name: 'New inbound',
      projectId: 'project_1',
      workflowId: 'example-story',
      workflowVersion: '1.0.0',
      serviceIdentityId: 'svc_1',
      senderAllowlist: ['alice@example.com', '@example.org'],
      senderAuthPolicy: 'trusted_relay',
      status: 'active',
    });
    expect((create?.body as { inputMapping?: unknown }).inputMapping).toEqual({ inputs: {} });
  });
});
