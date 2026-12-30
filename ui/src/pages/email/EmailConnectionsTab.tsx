import { emailApi, type EmailConnection, type EmailOverview } from '../../api/emailApi';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  messageError,
  type ErrorState,
} from '../../components/shared/Feedback';

type EmailConnectionsTabProps = {
  canManage: boolean;
  loading: boolean;
  error: ErrorState | null;
  actionError: string | null;
  notice: string | null;
  overview: EmailOverview | null;
  connections: EmailConnection[];
  name: string;
  providerKind: string;
  configText: string;
  busyId: string | null;
  secretInputs: Record<string, string>;
  onNameChange: (value: string) => void;
  onProviderKindChange: (value: string) => void;
  onConfigTextChange: (value: string) => void;
  onSecretInputChange: (connectionId: string, value: string) => void;
  onRetry: () => void;
  onCreate: () => void;
  onAction: (
    connectionId: string,
    action: () => Promise<unknown>,
    success: string,
  ) => Promise<void>;
  etagFor: (connection: EmailConnection) => string;
};

export function EmailConnectionsTab({
  canManage,
  loading,
  error,
  actionError,
  notice,
  overview,
  connections,
  name,
  providerKind,
  configText,
  busyId,
  secretInputs,
  onNameChange,
  onProviderKindChange,
  onConfigTextChange,
  onSecretInputChange,
  onRetry,
  onCreate,
  onAction,
  etagFor,
}: EmailConnectionsTabProps) {
  return (
    <>
      {loading && connections.length === 0 && (
        <LoadingState label="Loading email connections…" />
      )}
      {error !== null && <ErrorNotice error={error} onRetry={onRetry} />}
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
            onCreate();
          }}
        >
          <h2>Add connection</h2>
          <label>
            Name
            <input
              aria-label="Connection name"
              value={name}
              onChange={(event) => onNameChange(event.target.value)}
              required
            />
          </label>
          <label>
            Provider
            <select
              aria-label="Provider"
              value={providerKind}
              onChange={(event) => onProviderKindChange(event.target.value)}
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
              onChange={(event) => onConfigTextChange(event.target.value)}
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
                        {(connection.providerKind === 'gmail'
                          || connection.providerKind === 'microsoft_graph') && (
                          <button
                            type="button"
                            disabled={busyId === connection.connectionId}
                            onClick={() =>
                              void onAction(
                                connection.connectionId,
                                async () => {
                                  const accountEmail =
                                    connection.providerKind === 'gmail'
                                      ? (connection.accountLabel ??
                                        (typeof window !== 'undefined'
                                          ? window.prompt('Connected Gmail account email') ?? undefined
                                          : undefined))
                                      : undefined;
                                  if (connection.providerKind === 'gmail' && !accountEmail) {
                                    throw new Error(
                                      'The Gmail account email address is required for send-only OAuth.',
                                    );
                                  }
                                  const started = await emailApi.startOAuth(
                                    connection.providerKind === 'gmail'
                                      ? 'google'
                                      : 'microsoft',
                                    {
                                      returnRoute: '/email?tab=connections',
                                      name: connection.name,
                                      accountEmail,
                                    },
                                  );
                                  if (typeof window !== 'undefined') {
                                    window.location.assign(started.authorizationUrl);
                                  }
                                },
                                'Redirecting to provider consent…',
                              )
                            }
                          >
                            Reconnect
                          </button>
                        )}{' '}
                        <button
                          type="button"
                          disabled={busyId === connection.connectionId}
                          onClick={() =>
                            void onAction(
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
                            void onAction(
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
                            onSecretInputChange(
                              connection.connectionId,
                              event.target.value,
                            )
                          }
                        />
                        <button
                          type="button"
                          disabled={
                            busyId === connection.connectionId ||
                            !(secretInputs[connection.connectionId] ?? '').trim()
                          }
                          onClick={() =>
                            void onAction(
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
                            void onAction(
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
    </>
  );
}
