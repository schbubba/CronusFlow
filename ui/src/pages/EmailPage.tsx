import { useCallback, useEffect, useState } from 'react';
import {
  emailApi,
  type EmailConnection,
  type EmailConnectionList,
  type EmailDraft,
  type EmailOverview,
  type EmailSend,
  type EmailSendException,
} from '../api/emailApi';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  messageError,
  type ErrorState,
} from '../components/shared/Feedback';
import { PageHeader } from '../components/shared/PageHeader';
import { EmailInboundPanel } from '../components/email/EmailInboundPanel';
import { EmailConnectionsTab } from '../components/email/EmailConnectionsTab';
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
  const canWrite = can('email.write');
  const canSend = can('email.send');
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
  const [activeTab, setActiveTab] = useState<'connections' | 'drafts' | 'sends' | 'inbound'>('connections');
  const [drafts, setDrafts] = useState<EmailDraft[]>([]);
  const [sends, setSends] = useState<EmailSend[]>([]);
  const [exceptions, setExceptions] = useState<EmailSendException[]>([]);
  const [workflowLoading, setWorkflowLoading] = useState(false);
  const [workflowError, setWorkflowError] = useState<string | null>(null);
  const [workflowNotice, setWorkflowNotice] = useState<string | null>(null);
  const [workflowBusy, setWorkflowBusy] = useState<string | null>(null);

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

  const loadWorkflow = useCallback(async () => {
    if (!canRead || !organizationId) {
      return;
    }
    setWorkflowLoading(true);
    setWorkflowError(null);
    try {
      const [draftList, sendList, exceptionList] = await Promise.all([
        emailApi.drafts(),
        emailApi.sends(),
        emailApi.sendExceptions(),
      ]);
      setDrafts(draftList.items);
      setSends(sendList.items);
      setExceptions(exceptionList.items);
    } catch (caught) {
      setWorkflowError(caught instanceof Error ? caught.message : String(caught));
    } finally {
      setWorkflowLoading(false);
    }
  }, [canRead, organizationId]);

  useEffect(() => {
    if (activeTab === 'connections') {
      void load();
    } else if (activeTab === 'drafts' || activeTab === 'sends') {
      void loadWorkflow();
    }
  }, [activeTab, load, loadWorkflow]);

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

  const runWorkflowAction = async (
    id: string,
    action: () => Promise<unknown>,
    success: string,
  ) => {
    setWorkflowBusy(id);
    setWorkflowError(null);
    setWorkflowNotice(null);
    try {
      await action();
      setWorkflowNotice(success);
      await loadWorkflow();
    } catch (caught) {
      setWorkflowError(caught instanceof Error ? caught.message : String(caught));
    } finally {
      setWorkflowBusy(null);
    }
  };

  return (
    <section className="page">
      <PageHeader
        title="Email"
        description="Manage organization email connections, credentials and project grants."
      />
      <div role="tablist" aria-label="Email sections" className="tabs">
        <button
          type="button"
          role="tab"
          aria-selected={activeTab === 'connections'}
          onClick={() => setActiveTab('connections')}
        >
          Connections
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={activeTab === 'drafts'}
          onClick={() => setActiveTab('drafts')}
        >
          Drafts
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={activeTab === 'sends'}
          onClick={() => setActiveTab('sends')}
        >
          Sends
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={activeTab === 'inbound'}
          onClick={() => setActiveTab('inbound')}
        >
          Inbound
        </button>
      </div>

      {activeTab === 'inbound' && (
        <EmailInboundPanel canManage={canManage} canWrite={canWrite} />
      )}

      {activeTab !== 'connections' && activeTab !== 'inbound' && (
        <section className="card" aria-label={activeTab === 'drafts' ? 'Email drafts' : 'Email sends'}>
          {workflowLoading && <LoadingState label="Loading email workflow…" />}
          {workflowError && <ErrorNotice error={messageError(workflowError)} />}
          {workflowNotice && <p role="status">{workflowNotice}</p>}
          {activeTab === 'drafts' && (
            <>
              <h2>Drafts and approvals</h2>
              {!workflowLoading && drafts.length === 0 && (
                <EmptyState>No project email drafts yet.</EmptyState>
              )}
              {drafts.length > 0 && (
                <table>
                  <thead>
                    <tr>
                      <th>Project</th>
                      <th>Subject</th>
                      <th>Status</th>
                      <th>Version</th>
                      <th>Approval</th>
                      <th>Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {drafts.map((draft) => {
                      const etag = `"${draft.draftId}-v${draft.version}"`;
                      const canApprove = canSend && draft.status === 'pending_approval';
                      const canCancel =
                        (canSend || (canWrite && draft.createdByUserId === 'local-owner')) &&
                        !['sent', 'sending', 'dispatching', 'unknown', 'expired'].includes(draft.status);
                      return (
                        <tr key={draft.draftId}>
                          <td>{draft.projectId}</td>
                          <td>{draft.current?.subject ?? '(content purged)'}</td>
                          <td>{draft.status}</td>
                          <td>{draft.currentVersion}</td>
                          <td>{draft.approvals[0]?.decision ?? 'pending'}</td>
                          <td>
                            {canApprove && (
                              <>
                                <button
                                  type="button"
                                  disabled={workflowBusy === draft.draftId}
                                  onClick={() =>
                                    void runWorkflowAction(draft.draftId, () =>
                                      emailApi.approveDraft(draft.draftId, etag).then(() => undefined),
                                      'Draft approved and queued.',
                                    )
                                  }
                                >
                                  Approve
                                </button>{' '}
                                <button
                                  type="button"
                                  disabled={workflowBusy === draft.draftId}
                                  onClick={() =>
                                    void runWorkflowAction(draft.draftId, () =>
                                      emailApi.rejectDraft(draft.draftId, etag).then(() => undefined),
                                      'Draft rejected.',
                                    )
                                  }
                                >
                                  Reject
                                </button>{' '}
                              </>
                            )}
                            {draft.status === 'draft' && canWrite && (
                              <button
                                type="button"
                                disabled={workflowBusy === draft.draftId}
                                onClick={() =>
                                  void runWorkflowAction(draft.draftId, () =>
                                    emailApi.submitDraft(draft.draftId, etag).then(() => undefined),
                                    'Draft submitted for approval.',
                                  )
                                }
                              >
                                Submit
                              </button>
                            )}{' '}
                            {canCancel && (
                              <button
                                type="button"
                                disabled={workflowBusy === draft.draftId}
                                onClick={() =>
                                  void runWorkflowAction(draft.draftId, () =>
                                    emailApi.cancelDraft(draft.draftId, etag).then(() => undefined),
                                    'Draft or queued send cancelled.',
                                  )
                                }
                              >
                                Cancel
                              </button>
                            )}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              )}
            </>
          )}
          {activeTab === 'sends' && (
            <>
              <h2>Send queue and exceptions</h2>
              {!workflowLoading && sends.length === 0 && (
                <EmptyState>No email sends queued yet.</EmptyState>
              )}
              {sends.length > 0 && (
                <table>
                  <thead>
                    <tr>
                      <th>Send</th>
                      <th>Status</th>
                      <th>Handoff</th>
                      <th>Attempts</th>
                      <th>Error</th>
                      <th>Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {sends.map((send) => (
                      <tr key={send.sendId}>
                        <td>{send.sendId}</td>
                        <td>{send.status}</td>
                        <td>{send.handoffPhase}</td>
                        <td>{send.attempts}/{send.maxAttempts}</td>
                        <td>{send.lastErrorCode ?? '—'}</td>
                        <td>
                          {canSend && send.status === 'failed' && send.handoffPhase === 'none' && (
                            <button
                              type="button"
                              disabled={workflowBusy === send.sendId}
                              onClick={() =>
                                void runWorkflowAction(send.sendId, () =>
                                  emailApi.retrySend(send.sendId).then(() => undefined),
                                  'Failed send queued for retry.',
                                )
                              }
                            >
                              Retry
                            </button>
                          )}
                          {send.status === 'unknown' && <span>Outcome unknown — resolve exception, never auto-retry.</span>}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              )}
              {exceptions.length > 0 && (
                <>
                  <h3>Open send exceptions</h3>
                  <ul>
                    {exceptions.map((exception) => (
                      <li key={exception.exceptionId}>
                        {exception.reasonCode} — {exception.status}{' '}
                        {canSend && exception.status === 'open' && (
                          <button
                            type="button"
                            disabled={workflowBusy === exception.exceptionId}
                            onClick={() =>
                              void runWorkflowAction(exception.exceptionId, () =>
                                emailApi.resolveSendException(exception.exceptionId, 'Reviewed in mailbox'),
                                'Send exception resolved.',
                              )
                            }
                          >
                            Resolve
                          </button>
                        )}
                      </li>
                    ))}
                  </ul>
                </>
              )}
            </>
          )}
        </section>
      )}

      {activeTab === 'connections' && (
        <EmailConnectionsTab
          canManage={canManage}
          loading={loading}
          error={error}
          actionError={actionError}
          notice={notice}
          overview={overview}
          connections={connections}
          name={name}
          providerKind={providerKind}
          configText={configText}
          busyId={busyId}
          secretInputs={secretInputs}
          onNameChange={setName}
          onProviderKindChange={setProviderKind}
          onConfigTextChange={setConfigText}
          onSecretInputChange={(connectionId, value) =>
            setSecretInputs((current) => ({
              ...current,
              [connectionId]: value,
            }))
          }
          onRetry={() => {
            void load();
          }}
          onCreate={() => {
            void createConnection();
          }}
          onAction={runAction}
          etagFor={etagFor}
        />
      )}
    </section>
  );
}
