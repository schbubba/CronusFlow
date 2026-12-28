import { useCallback, useEffect, useState } from 'react';
import {
  emailApi,
  type EmailConnection,
  type EmailConnectionList,
  type EmailOverview,
} from '../api/emailApi';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  messageError,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { useOrganization } from '../lib/organizationContext';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';

const localConfigPlaceholder = JSON.stringify(
  {
    smtpHost: 'localhost',
    smtpPort: 587,
    imapHost: 'localhost',
    imapPort: 143,
    tlsMode: 'starttls',
    fromAddress: 'user@example.com',
  },
  null,
  2,
);

export function EmailPage() {
  return (
    <SessionPermissionsBoundary>
      <EmailPageContent />
    </SessionPermissionsBoundary>
  );
}

function EmailPageContent() {
  const { permissions, can } = useSessionPermissions();
  const organization = useOrganization();
  const canRead = can('email.read');
  const canManage = can('email.connections.manage');
  const organizationId = organization.activeOrganizationId;

  const [overview, setOverview] = useState<EmailOverview | null>(null);
  const [connections, setConnections] = useState<EmailConnection[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [name, setName] = useState('');
  const [providerKind, setProviderKind] = useState('local_smtp_imap');
  const [configText, setConfigText] = useState(localConfigPlaceholder);
  const [busyId, setBusyId] = useState<string | null>(null);
  const [secretInputs, setSecretInputs] = useState<Record<string, string>>({});

  const load = useCallback(async () => {
    if (!canRead || !organizationId) {
      return;
    }
    setLoading(true);
    setError(null);
    try {
      const [nextOverview, list] = await Promise.all([
        emailApi.overview(),
        emailApi.connections(),
      ]);
      setOverview(nextOverview);
      setConnections((list as EmailConnectionList).items);
    } catch (caught) {
      setError(errorState(caught));
    } finally {
      setLoading(false);
    }
  }, [canRead, organizationId]);

  useEffect(() => {
    void load();
  }, [load]);

  if (!canRead) {
    return (
      <section className="page">
        <PageHeader
          title="Email"
          description="Manage organization email connections, credentials and project grants."
        />
        <PermissionDenied>
          {permissionRequiredText('Viewing email connections', 'email.read', permissions) ??
            'Viewing email connections needs the email.read permission.'}
        </PermissionDenied>
      </section>
    );
  }

  if (!organizationId) {
    return (
      <section className="page">
        <PageHeader title="Email" />
        <EmptyState>Select an active organization to manage email connections.</EmptyState>
      </section>
    );
  }

  const runAction = async (
    connectionId: string,
    action: () => Promise<unknown>,
    success: string,
  ) => {
    setBusyId(connectionId);
    setActionError(null);
    setNotice(null);
    try {
      await action();
      setNotice(success);
      await load();
    } catch (caught) {
      setActionError(caught instanceof Error ? caught.message : String(caught));
    } finally {
      setBusyId(null);
    }
  };

  const createConnection = async () => {
    setActionError(null);
    setNotice(null);
    let config: Record<string, unknown>;
    try {
      config = JSON.parse(configText) as Record<string, unknown>;
    } catch {
      setActionError('Configuration must be valid JSON.');
      return;
    }
    setBusyId('create');
    try {
      await emailApi.createConnection({ name, providerKind, config });
      setName('');
      setNotice('Email connection created. Add and verify its secret before use.');
      await load();
    } catch (caught) {
      setActionError(caught instanceof Error ? caught.message : String(caught));
    } finally {
      setBusyId(null);
    }
  };

  const etagFor = (connection: EmailConnection) =>
    `"${connection.connectionId}-v${connection.version}"`;

  return (
    <section className="page">
      <PageHeader
        title="Email"
        description="Manage organization email connections, credentials and project grants."
      />
      <div role="tablist" aria-label="Email sections" className="tabs">
        <button type="button" role="tab" aria-selected="true">
          Connections
        </button>
      </div>

      {loading && connections.length === 0 && <LoadingState label="Loading email connections…" />}
      {error !== null && <ErrorNotice error={error} onRetry={() => void load()} />}
      {actionError && <ErrorNotice error={messageError(actionError)} />}
      {notice && <p role="status">{notice}</p>}

      {overview && (
        <p className="muted small">
          {overview.connectionCount} connection(s): {overview.activeConnectionCount} active,{' '}
          {overview.pendingConnectionCount} pending, {overview.disabledConnectionCount} disabled,{' '}
          {overview.revokedConnectionCount} revoked. Gmail{' '}
          {overview.providers.gmail ? 'enabled' : 'disabled'}; Microsoft Graph{' '}
          {overview.providers.microsoft_graph ? 'enabled' : 'disabled'}; local{' '}
          {overview.providers.local_smtp_imap ? 'enabled' : 'disabled'}.
        </p>
      )}

      {canManage && (
        <form
          className="card"
          aria-label="Create email connection"
          onSubmit={(event) => {
            event.preventDefault();
            void createConnection();
          }}
        >
          <h2>Add connection</h2>
          <label>
            Name
            <input
              aria-label="Connection name"
              value={name}
              onChange={(event) => setName(event.target.value)}
              required
            />
          </label>
          <label>
            Provider
            <select
              aria-label="Provider"
              value={providerKind}
              onChange={(event) => setProviderKind(event.target.value)}
            >
              <option value="local_smtp_imap">Local SMTP/IMAP</option>
              <option value="gmail">Gmail</option>
              <option value="microsoft_graph">Microsoft Graph</option>
            </select>
          </label>
          <label>
            Configuration (JSON)
            <textarea
              aria-label="Connection configuration"
              value={configText}
              onChange={(event) => setConfigText(event.target.value)}
              rows={8}
            />
          </label>
          <button type="submit" disabled={busyId === 'create'}>
            Create connection
          </button>
        </form>
      )}

      {!loading && connections.length === 0 && !error && (
        <EmptyState>No email connections yet.</EmptyState>
      )}

      {connections.length > 0 && (
        <table>
          <thead>
            <tr>
              <th>Name</th>
              <th>Provider</th>
              <th>Status</th>
              <th>Secret</th>
              {canManage && <th>Actions</th>}
            </tr>
          </thead>
          <tbody>
            {connections.map((connection) => (
              <tr key={connection.connectionId}>
                <td>{connection.name}</td>
                <td>{connection.providerKind}</td>
                <td>{connection.status}</td>
                <td>
                  {!connection.vaultAvailable
                    ? 'Vault unavailable'
                    : connection.secretSet
                      ? 'Secret set'
                      : 'Secret missing'}
                </td>
                {canManage && (
                  <td>
                    {connection.status !== 'revoked' && (
                      <>
                        <button
                          type="button"
                          disabled={busyId === connection.connectionId}
                          onClick={() =>
                            void runAction(
                              connection.connectionId,
                              () =>
                                emailApi.updateConnection(
                                  connection.connectionId,
                                  { status: 'disabled' },
                                  etagFor(connection),
                                ),
                              'Email connection disabled.',
                            )
                          }
                        >
                          Disable
                        </button>{' '}
                        <button
                          type="button"
                          disabled={busyId === connection.connectionId}
                          onClick={() =>
                            void runAction(
                              connection.connectionId,
                              () =>
                                emailApi.revokeConnection(
                                  connection.connectionId,
                                  etagFor(connection),
                                ),
                              'Email connection revoked and secret removed.',
                            )
                          }
                        >
                          Revoke
                        </button>{' '}
                        <input
                          aria-label={`Secret for ${connection.name}`}
                          type="password"
                          value={secretInputs[connection.connectionId] ?? ''}
                          onChange={(event) =>
                            setSecretInputs((current) => ({
                              ...current,
                              [connection.connectionId]: event.target.value,
                            }))
                          }
                        />
                        <button
                          type="button"
                          disabled={
                            busyId === connection.connectionId ||
                            !(secretInputs[connection.connectionId] ?? '').trim()
                          }
                          onClick={() =>
                            void runAction(
                              connection.connectionId,
                              () =>
                                emailApi.setSecret(
                                  connection.connectionId,
                                  secretInputs[connection.connectionId] ?? '',
                                  etagFor(connection),
                                ),
                              'Email secret saved.',
                            )
                          }
                        >
                          Save secret
                        </button>{' '}
                        <button
                          type="button"
                          disabled={busyId === connection.connectionId}
                          onClick={() =>
                            void runAction(
                              connection.connectionId,
                              () =>
                                emailApi.removeSecret(
                                  connection.connectionId,
                                  etagFor(connection),
                                ),
                              'Email secret removed.',
                            )
                          }
                        >
                          Remove secret
                        </button>
                      </>
                    )}
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}
