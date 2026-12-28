import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { Me } from '../../api/client';
import { reply } from '../../test/reply';
import { OrganizationProvider } from '../../lib/organizationContext';
import { SessionPermissionsProvider } from '../../lib/sessionPermissions';
import { ReportTriggersPanel } from './ReportTriggersPanel';

const permissions = ['reporting.read', 'reporting.generate'];

const identity = {
  mode: 'Local',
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
  ...identity,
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

const trigger = {
  triggerRecordId: 'rtr_1',
  organizationId: 'org_1',
  projectId: null,
  scopeKind: 'organization',
  triggerKey: 'rule:run_1:0',
  triggerKind: 'operations_rule',
  sourceType: 'operations_rule',
  sourceId: 'trg_1',
  sourceVersion: '1',
  sourceActionIndex: 0,
  sourceLink: '/operations/rules?trigger=trg_1',
  authorityUserId: 'u_authority',
  authorityDisplayName: 'Report Authority',
  triggeredAt: '2026-12-25T09:00:00Z',
  reportKey: 'operations-status',
  definitionVersion: 1,
  templateKey: 'default-project',
  templateVersion: 1,
  format: 'docx',
  generationId: 'gen_1',
  state: 'queued',
  attempts: 0,
  maxAttempts: 3,
  errorCode: null,
  cancellationRequested: false,
  snapshotExpiresAt: '2027-01-24T09:00:00Z',
  snapshotExpired: false,
  outputArtifactId: null,
  outputArtifactVersion: null,
  outputSha256: null,
  outputAvailable: false,
  outputContentUrl: null,
  generationCreatedAt: '2026-12-25T09:00:00Z',
  generationCompletedAt: null,
  createdAt: '2026-12-25T09:00:00Z',
};

function renderPanel(session = identity) {
  return render(
    <SessionPermissionsProvider identity={session}>
      <OrganizationProvider identity={orgIdentity}>
        <ReportTriggersPanel
          scope={{ kind: 'organization', organizationId: 'org_1' }}
        />
      </OrganizationProvider>
    </SessionPermissionsProvider>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('ReportTriggersPanel', () => {
  it('shows trigger provenance, local output and allows an authorized cancel', async () => {
    const user = userEvent.setup();
    let current = { ...trigger };
    const calls: Array<{ url: string; method: string }> = [];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      calls.push({ url, method });
      if (url.startsWith('/api/organizations/org_1/reporting/triggers?')) {
        return Promise.resolve(reply([current]));
      }
      if (url === '/api/organizations/org_1/reporting/triggers/rtr_1') {
        return Promise.resolve(reply(current));
      }
      if (
        url ===
          '/api/organizations/org_1/reporting/generations/gen_1/cancel?reasonCode=authority_changed' &&
        method === 'POST'
      ) {
        current = {
          ...current,
          state: 'cancelled',
          cancellationRequested: true,
        };
        return Promise.resolve(reply({ generationId: 'gen_1', state: 'cancelled' }));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPanel();

    expect(
      await screen.findByRole('table', { name: 'Report trigger history, newest first' }),
    ).toBeInTheDocument();
    const row = screen.getByText('rtr_1').closest('tr')!;
    expect(within(row).getByText('Operations rule')).toBeInTheDocument();
    expect(within(row).getByText('Report Authority')).toBeInTheDocument();
    expect(within(row).getByRole('link', { name: 'View operations rule' })).toHaveAttribute(
      'href',
      '/operations/rules?trigger=trg_1',
    );
    expect(within(row).getByText(/Snapshot retained until/)).toBeInTheDocument();
    expect(within(row).getByText('Not available')).toBeInTheDocument();

    await user.type(screen.getByLabelText('Report key'), 'operations');
    await waitFor(() =>
      expect(
        calls.some((call) =>
          call.url.includes('/reporting/triggers?reportKey=operations'),
        ),
      ).toBe(true),
    );

    await user.click(screen.getByRole('button', { name: 'View trigger details' }));
    const detail = await screen.findByRole('region', {
      name: /Trigger details/,
    });
    expect(within(detail).getByText('Report Authority')).toBeInTheDocument();
    expect(within(detail).getByText(/Snapshot bytes expire/)).toBeInTheDocument();
    await user.selectOptions(
      within(detail).getByLabelText('Cancellation reason'),
      'authority_changed',
    );
    await user.click(within(detail).getByRole('button', { name: 'Cancel report job' }));
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.method === 'POST' &&
            call.url ===
              '/api/organizations/org_1/reporting/generations/gen_1/cancel?reasonCode=authority_changed',
        ),
      ).toBe(true),
    );
    expect(
      await screen.findByText('Cancelled report job gen_1.'),
    ).toBeInTheDocument();
  });

  it('shows local download links for completed trigger outputs', async () => {
    const completed = {
      ...trigger,
      state: 'completed',
      attempts: 1,
      outputArtifactId: 'report:operations-status:docx',
      outputArtifactVersion: 1,
      outputSha256: 'a'.repeat(64),
      outputAvailable: true,
      outputContentUrl:
        '/api/organizations/org_1/reporting/generations/gen_1/download',
      generationCompletedAt: '2026-12-25T09:01:00Z',
    };
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url.startsWith('/api/organizations/org_1/reporting/triggers?')) {
          return Promise.resolve(reply([completed]));
        }
        if (url === '/api/organizations/org_1/reporting/triggers/rtr_1') {
          return Promise.resolve(reply(completed));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );
    const user = userEvent.setup();
    renderPanel();
    const download = await screen.findByRole('link', { name: 'Download DOCX' });
    expect(download).toHaveAttribute(
      'href',
      '/api/organizations/org_1/reporting/generations/gen_1/download',
    );
    await user.click(screen.getByRole('button', { name: 'View trigger details' }));
    expect(
      await screen.findByText(
        'Available for local authenticated download.',
      ),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel report job' })).toBeNull();
  });

  it('denies access and hides cancel controls without reporting.generate', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith('/api/organizations/org_1/reporting/triggers?')) {
        return Promise.resolve(reply([trigger]));
      }
      if (url === '/api/organizations/org_1/reporting/triggers/rtr_1') {
        return Promise.resolve(reply(trigger));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPanel({ ...identity, permissions: ['reporting.read'] });
    expect(await screen.findByText('rtr_1')).toBeInTheDocument();
    await userEvent.click(
      screen.getByRole('button', { name: 'View trigger details' }),
    );
    expect(
      await screen.findByText(/Cancelling report jobs needs the reporting.generate permission/),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel report job' })).toBeNull();
  });

  it('shows empty and error states and does not fetch without reporting.read', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url.startsWith('/api/organizations/org_1/reporting/triggers')) {
          return Promise.resolve(reply({ code: 'report.request.failed', message: 'Trigger store unavailable' }, 500));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );
    const first = renderPanel();
    expect(await screen.findByText('Trigger store unavailable')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
    first.unmount();

    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(reply([]))));
    renderPanel();
    expect(
      await screen.findByText('No report triggers match the selected filters.'),
    ).toBeInTheDocument();

    const deniedFetch = vi.fn(() => Promise.resolve(reply({ error: 'not found' }, 404)));
    vi.stubGlobal('fetch', deniedFetch);
    renderPanel({ ...identity, permissions: ['project.read'] });
    expect(await screen.findByText('Permission required')).toBeInTheDocument();
    expect(deniedFetch).not.toHaveBeenCalled();
  });
});
