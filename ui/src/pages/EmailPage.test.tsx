import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import type { Me } from '../api/client';
import type { EmailConnection, EmailOverview } from '../api/emailApi';
import { OrganizationProvider } from '../lib/organizationContext';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { reply } from '../test/reply';
import { EmailPage } from './EmailPage';

afterEach(() => vi.unstubAllGlobals());

const ownerIdentity = {
  mode: 'Network',
  actor: 'owner',
  scopes: ['read', 'run', 'approve', 'admin'],
  permissions: ['email.read', 'email.connections.manage'],
  principalType: 'human',
  userId: 'u_owner',
  activeOrganizationId: 'org_1',
};

const viewerIdentity = {
  mode: 'Network',
  actor: 'viewer',
  scopes: ['read'],
  permissions: [],
  principalType: 'human',
  userId: 'u_viewer',
  activeOrganizationId: 'org_1',
};

const organization = {
  organizations: [
    { organizationId: 'org_1', name: 'Org', role: 'owner', isActive: true },
  ],
  activeOrganizationId: 'org_1',
} as unknown as Me;

const connection: EmailConnection = {
  connectionId: 'emc_1',
  name: 'Support mailbox',
  providerKind: 'local_smtp_imap',
  status: 'pending',
  config: {},
  grantedScopes: [],
  capabilities: [],
  secretSet: true,
  vaultAvailable: true,
  version: 1,
  createdAt: '2027-03-01T00:00:00Z',
  updatedAt: '2027-03-01T00:00:00Z',
};

const overview: EmailOverview = {
  connectionCount: 1,
  activeConnectionCount: 0,
  pendingConnectionCount: 1,
  disabledConnectionCount: 0,
  revokedConnectionCount: 0,
  providers: { gmail: false, microsoft_graph: false, local_smtp_imap: true },
  canRead: true,
  canManage: true,
  generatedAt: '2027-03-01T00:00:00Z',
};

type Request = {
  url: string;
  method: string;
  headers: Record<string, string>;
  body?: unknown;
};

function installFetch(
  handler: (request: Request) => Response | Promise<Response>,
): Request[] {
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

function renderEmail(identity: typeof ownerIdentity = ownerIdentity) {
  return render(
    <OrganizationProvider identity={organization}>
      <SessionPermissionsProvider identity={identity}>
        <MemoryRouter initialEntries={['/email']}>
          <EmailPage />
        </MemoryRouter>
      </SessionPermissionsProvider>
    </OrganizationProvider>,
  );
}

describe('EmailPage', () => {
  it('lists connections, shows secret state and disables or revokes with ETag and idempotency', async () => {
    let current = { ...connection };
    const requests = installFetch((request) => {
      if (request.method === 'GET' && request.url === '/api/email/overview') {
        return reply({
          ...overview,
          connectionCount: 1,
          pendingConnectionCount: current.status === 'pending' ? 1 : 0,
          disabledConnectionCount: current.status === 'disabled' ? 1 : 0,
          revokedConnectionCount: current.status === 'revoked' ? 1 : 0,
        });
      }
      if (request.method === 'GET' && request.url === '/api/email/connections') {
        return reply({ items: [current] });
      }
      if (
        request.method === 'PATCH' &&
        request.url === '/api/email/connections/emc_1'
      ) {
        current = { ...current, status: 'disabled', version: 2 };
        return reply(current);
      }
      if (
        request.method === 'DELETE' &&
        request.url === '/api/email/connections/emc_1'
      ) {
        current = { ...current, status: 'revoked', version: 3 };
        return reply(current);
      }
      throw new Error(`Unexpected request: ${request.method} ${request.url}`);
    });
    const user = userEvent.setup();
    renderEmail();

    expect(await screen.findByText('Support mailbox')).toBeInTheDocument();
    expect(screen.getByText('Secret set')).toBeInTheDocument();
    expect(screen.getByText(/1 connection\(s\): 0 active, 1 pending/)).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Connections' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Disable' }));
    await waitFor(() =>
      expect(screen.getByText('Email connection disabled.')).toBeInTheDocument(),
    );
    const patch = requests.find((request) => request.method === 'PATCH');
    expect(patch?.headers['If-Match']).toBe('"emc_1-v1"');
    expect(patch?.headers['Idempotency-Key']).toBeTruthy();
    expect(patch?.body).toEqual({ status: 'disabled' });

    await user.click(await screen.findByRole('button', { name: 'Revoke' }));
    await waitFor(() =>
      expect(
        screen.getByText('Email connection revoked and secret removed.'),
      ).toBeInTheDocument(),
    );
    const deletion = requests.find((request) => request.method === 'DELETE');
    expect(deletion?.headers['If-Match']).toBe('"emc_1-v2"');
    expect(deletion?.headers['Idempotency-Key']).toBeTruthy();
  });

  it('creates a local connection from the form and shows vault-unavailable status', async () => {
    let current: EmailConnection | null = null;
    const requests = installFetch((request) => {
      if (request.method === 'GET' && request.url === '/api/email/overview') {
        return reply({
          ...overview,
          connectionCount: current ? 1 : 0,
          pendingConnectionCount: current ? 1 : 0,
        });
      }
      if (request.method === 'GET' && request.url === '/api/email/connections') {
        return reply({ items: current ? [current] : [] });
      }
      if (request.method === 'POST' && request.url === '/api/email/connections') {
        current = {
          ...connection,
          name: 'New mailbox',
          secretSet: false,
          vaultAvailable: false,
        };
        return reply(current, 201);
      }
      throw new Error(`Unexpected request: ${request.method} ${request.url}`);
    });
    const user = userEvent.setup();
    renderEmail();

    expect(await screen.findByText('No email connections yet.')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Connection name'), 'New mailbox');
    await user.click(screen.getByRole('button', { name: 'Create connection' }));

    expect(await screen.findByText('New mailbox')).toBeInTheDocument();
    expect(screen.getByText('Vault unavailable')).toBeInTheDocument();
    const create = requests.find((request) => request.method === 'POST');
    expect(create?.headers['Idempotency-Key']).toBeTruthy();
    expect(create?.body).toMatchObject({
      name: 'New mailbox',
      providerKind: 'local_smtp_imap',
      config: { smtpHost: 'localhost', smtpPort: 587 },
    });
  });

  it('shows permission denied without email.read and an error state on failure', async () => {
    installFetch(() => {
      throw new Error('No request expected without permission');
    });
    const { unmount } = renderEmail(viewerIdentity);
    expect(screen.getByText(/needs the email\.read permission/)).toBeInTheDocument();
    unmount();

    installFetch((request) => {
      if (request.method === 'GET' && request.url === '/api/email/overview') {
        return reply(
          {
            type: 'https://storyforge.local/problems/email-forbidden',
            title: 'Forbidden',
            status: 403,
            code: 'email.forbidden',
            detail: 'Not allowed',
            traceId: 'trace-1',
          },
          403,
        );
      }
      if (request.method === 'GET' && request.url === '/api/email/connections') {
        return reply({ items: [] });
      }
      throw new Error(`Unexpected request: ${request.method} ${request.url}`);
    });
    renderEmail();
    expect(await screen.findByRole('alert')).toHaveTextContent(/403|Not allowed|forbidden/i);
  });

  it('shows draft, approval, send and exception states with bounded actions', async () => {
    const workflowIdentity = {
      ...ownerIdentity,
      permissions: [
        'email.read',
        'email.write',
        'email.send',
        'email.connections.manage',
      ],
    };
    const draft = {
      draftId: 'emd_1',
      projectId: 'project_1',
      connectionId: 'emc_1',
      status: 'pending_approval',
      currentVersion: 1,
      currentContentHash: 'a'.repeat(64),
      version: 2,
      createdByUserId: 'u_creator',
      expiresAt: '2027-04-01T00:00:00Z',
      current: {
        draftVersion: 1,
        connectionId: 'emc_1',
        senderIdentity: 'sender@example.com',
        subject: 'Quarterly update',
        bodyText: 'Plain text',
        contentHash: 'a'.repeat(64),
        to: ['recipient@example.com'],
        cc: [],
        bcc: [],
        attachments: [],
        createdByUserId: 'u_creator',
        createdAt: '2027-03-01T00:00:00Z',
      },
      approvals: [],
      send: null,
    };
    const failedSend = {
      sendId: 'ems_failed',
      draftId: 'emd_1',
      draftVersion: 1,
      contentHash: 'a'.repeat(64),
      connectionId: 'emc_1',
      approvalId: 'ema_1',
      approverUserId: 'u_approver',
      status: 'failed',
      handoffPhase: 'none',
      attempts: 1,
      maxAttempts: 5,
      lastErrorCode: 'provider.retryable',
      createdAt: '2027-03-01T00:00:00Z',
      updatedAt: '2027-03-01T00:00:00Z',
    };
    const unknownSend = {
      ...failedSend,
      sendId: 'ems_unknown',
      status: 'unknown',
      handoffPhase: 'handoff_started',
      lastErrorCode: 'provider.unknown',
    };
    const exception = {
      exceptionId: 'eme_1',
      sendId: 'ems_unknown',
      status: 'open',
      reasonCode: 'provider.unknown',
      retryable: false,
      createdAt: '2027-03-01T00:00:00Z',
    };
    const requests = installFetch((request) => {
      if (request.method === 'GET' && request.url === '/api/email/drafts') {
        return reply({ items: [draft] });
      }
      if (request.method === 'GET' && request.url === '/api/email/sends') {
        return reply({ items: [failedSend, unknownSend] });
      }
      if (request.method === 'GET' && request.url === '/api/email/send-exceptions') {
        return reply({ items: [exception] });
      }
      if (request.method === 'POST' && request.url === '/api/email/sends/ems_failed/retry') {
        return reply({ ...failedSend, status: 'pending' });
      }
      if (request.method === 'POST' && request.url === '/api/email/send-exceptions/eme_1/resolve') {
        return reply({ ...exception, status: 'resolved' });
      }
      throw new Error(`Unexpected request: ${request.method} ${request.url}`);
    });
    const user = userEvent.setup();
    renderEmail(workflowIdentity);

    await user.click(screen.getByRole('tab', { name: 'Drafts' }));
    expect(await screen.findByText('Quarterly update')).toBeInTheDocument();
    expect(screen.getByText('pending_approval')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Approve' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reject' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Cancel' })).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: 'Sends' }));
    expect(await screen.findByText('ems_failed')).toBeInTheDocument();
    expect(screen.getByText('ems_unknown')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText('Failed send queued for retry.')).toBeInTheDocument();
    const retry = requests.find((request) => request.url === '/api/email/sends/ems_failed/retry');
    expect(retry?.method).toBe('POST');
    expect(retry?.headers['Idempotency-Key']).toBeTruthy();

    await user.click(screen.getByRole('button', { name: 'Resolve' }));
    expect(await screen.findByText('Send exception resolved.')).toBeInTheDocument();
    const resolve = requests.find((request) => request.url === '/api/email/send-exceptions/eme_1/resolve');
    expect(resolve?.method).toBe('POST');
    expect(resolve?.body).toMatchObject({ note: 'Reviewed in mailbox' });
  });
});
