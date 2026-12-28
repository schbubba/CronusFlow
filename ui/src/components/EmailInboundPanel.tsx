import { useCallback, useEffect, useState } from 'react';
import {
  emailApi,
  type EmailConnection,
  type EmailInboundBinding,
  type EmailInboundReceipt,
  type EmailInboundTrigger,
} from '../api/emailApi';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  messageError,
} from './Feedback';

export function EmailInboundPanel({
  canManage,
  canWrite,
}: {
  canManage: boolean;
  canWrite: boolean;
}) {
  const [bindings, setBindings] = useState<EmailInboundBinding[]>([]);
  const [connections, setConnections] = useState<EmailConnection[]>([]);
  const [receipts, setReceipts] = useState<EmailInboundReceipt[]>([]);
  const [quarantine, setQuarantine] = useState<EmailInboundReceipt[]>([]);
  const [triggers, setTriggers] = useState<EmailInboundTrigger[]>([]);
  const [showCreate, setShowCreate] = useState(false);
  const [newBinding, setNewBinding] = useState({
    connectionId: '',
    name: '',
    projectId: '',
    workflowId: '',
    workflowVersion: '1.0.0',
    serviceIdentityId: '',
    inputMapping: '{"inputs":{}}',
    senderAllowlist: '',
    senderAuthPolicy: 'trusted_relay',
    maxMessageBytes: '262144',
    maxMessagesPerPoll: '20',
    processingIntervalSeconds: '60',
  });
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);
  const [reasons, setReasons] = useState<Record<string, string>>({});

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const [bindingList, receiptList, quarantineList, triggerList, connectionList] =
        await Promise.all([
          emailApi.inboundBindings(),
          emailApi.inboundReceipts(),
          emailApi.inboundQuarantine(),
          emailApi.inboundTriggers(),
          canManage ? emailApi.connections() : Promise.resolve({ items: [] }),
        ]);
      setBindings(bindingList.items);
      setReceipts(receiptList.items);
      setQuarantine(quarantineList.items);
      setTriggers(triggerList.items);
      setConnections(connectionList.items);
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : String(caught));
    } finally {
      setLoading(false);
    }
  }, [canManage]);

  useEffect(() => {
    void load();
  }, [load]);

  const createBinding = async () => {
    let mapping: Record<string, unknown>;
    try {
      const parsed: unknown = JSON.parse(newBinding.inputMapping);
      if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
        throw new Error('Input mapping must be a JSON object.');
      }
      mapping = parsed as Record<string, unknown>;
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'Input mapping must be valid JSON.');
      return;
    }
    const allowlist = newBinding.senderAllowlist
      .split(/[\n,]+/)
      .map((entry) => entry.trim())
      .filter((entry) => entry.length > 0);
    await runAction(
      'create-binding',
      () =>
        emailApi.createInboundBinding({
          connectionId: newBinding.connectionId,
          name: newBinding.name,
          projectId: newBinding.projectId,
          workflowId: newBinding.workflowId,
          workflowVersion: newBinding.workflowVersion,
          serviceIdentityId: newBinding.serviceIdentityId,
          inputMapping: mapping,
          senderAllowlist: allowlist,
          senderAuthPolicy: newBinding.senderAuthPolicy,
          maxMessageBytes: Number(newBinding.maxMessageBytes),
          maxMessagesPerPoll: Number(newBinding.maxMessagesPerPoll),
          processingIntervalSeconds: Number(newBinding.processingIntervalSeconds),
          status: 'active',
        }),
      'Inbound binding created.',
    );
  };

  const runAction = async (
    id: string,
    action: () => Promise<unknown>,
    success: string,
  ) => {
    setBusyId(id);
    setError(null);
    setNotice(null);
    try {
      await action();
      setNotice(success);
      await load();
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : String(caught));
    } finally {
      setBusyId(null);
    }
  };

  return (
    <section className="card" aria-label="Email inbound">
      <h2>Inbound mailbox ingestion</h2>
      {loading && <LoadingState label="Loading inbound email…" />}
      {error && <ErrorNotice error={messageError(error)} />}
      {notice && <p role="status">{notice}</p>}

      <h3>Bindings and cursor health</h3>
      {canManage && (
        <button
          type="button"
          onClick={() => setShowCreate((current) => !current)}
        >
          {showCreate ? 'Cancel new binding' : 'New inbound binding'}
        </button>
      )}
      {canManage && showCreate && (
        <form
          aria-label="Create inbound binding"
          onSubmit={(event) => {
            event.preventDefault();
            void createBinding();
          }}
        >
          <label>
            Connection
            <select
              aria-label="Binding connection"
              value={newBinding.connectionId}
              onChange={(event) =>
                setNewBinding((current) => ({ ...current, connectionId: event.target.value }))
              }
            >
              <option value="">Select connection</option>
              {connections
                .filter((connection) => connection.status === 'active')
                .map((connection) => (
                  <option key={connection.connectionId} value={connection.connectionId}>
                    {connection.name} {connection.accountLabel ? `(${connection.accountLabel})` : ''}
                  </option>
                ))}
            </select>
          </label>
          <label>
            Name
            <input
              aria-label="Binding name"
              value={newBinding.name}
              onChange={(event) =>
                setNewBinding((current) => ({ ...current, name: event.target.value }))
              }
              required
            />
          </label>
          <label>
            Project id
            <input
              aria-label="Binding project id"
              value={newBinding.projectId}
              onChange={(event) =>
                setNewBinding((current) => ({ ...current, projectId: event.target.value }))
              }
              required
            />
          </label>
          <label>
            Workflow id
            <input
              aria-label="Binding workflow id"
              value={newBinding.workflowId}
              onChange={(event) =>
                setNewBinding((current) => ({ ...current, workflowId: event.target.value }))
              }
              required
            />
          </label>
          <label>
            Workflow version
            <input
              aria-label="Binding workflow version"
              value={newBinding.workflowVersion}
              onChange={(event) =>
                setNewBinding((current) => ({ ...current, workflowVersion: event.target.value }))
              }
              required
            />
          </label>
          <label>
            Service identity id
            <input
              aria-label="Binding service identity id"
              value={newBinding.serviceIdentityId}
              onChange={(event) =>
                setNewBinding((current) => ({ ...current, serviceIdentityId: event.target.value }))
              }
              required
            />
          </label>
          <label>
            Sender authentication policy
            <select
              aria-label="Binding sender authentication policy"
              value={newBinding.senderAuthPolicy}
              onChange={(event) =>
                setNewBinding((current) => ({ ...current, senderAuthPolicy: event.target.value }))
              }
            >
              <option value="provider_authenticated">provider_authenticated</option>
              <option value="trusted_relay">trusted_relay</option>
              <option value="spf_dkim_dmarc">spf_dkim_dmarc</option>
            </select>
          </label>
          <label>
            Sender allowlist (comma or newline separated)
            <textarea
              aria-label="Binding sender allowlist"
              value={newBinding.senderAllowlist}
              onChange={(event) =>
                setNewBinding((current) => ({ ...current, senderAllowlist: event.target.value }))
              }
              required
            />
          </label>
          <label>
            Input mapping JSON
            <textarea
              aria-label="Binding input mapping"
              value={newBinding.inputMapping}
              onChange={(event) =>
                setNewBinding((current) => ({ ...current, inputMapping: event.target.value }))
              }
              required
            />
          </label>
          <label>
            Max message bytes
            <input
              aria-label="Binding max message bytes"
              type="number"
              min={262144}
              max={1048576}
              value={newBinding.maxMessageBytes}
              onChange={(event) =>
                setNewBinding((current) => ({ ...current, maxMessageBytes: event.target.value }))
              }
            />
          </label>
          <label>
            Max messages per poll
            <input
              aria-label="Binding max messages per poll"
              type="number"
              min={1}
              max={50}
              value={newBinding.maxMessagesPerPoll}
              onChange={(event) =>
                setNewBinding((current) => ({ ...current, maxMessagesPerPoll: event.target.value }))
              }
            />
          </label>
          <label>
            Processing interval seconds
            <input
              aria-label="Binding processing interval seconds"
              type="number"
              min={60}
              max={3600}
              value={newBinding.processingIntervalSeconds}
              onChange={(event) =>
                setNewBinding((current) => ({
                  ...current,
                  processingIntervalSeconds: event.target.value,
                }))
              }
            />
          </label>
          <button type="submit" disabled={busyId === 'create-binding'}>
            Create binding
          </button>
        </form>
      )}
      {!loading && bindings.length === 0 && (
        <EmptyState>No inbound email bindings configured.</EmptyState>
      )}
      {bindings.length > 0 && (
        <table>
          <thead>
            <tr>
              <th>Name</th>
              <th>Status</th>
              <th>Workflow</th>
              <th>Cursor</th>
              <th>Actions</th>
            </tr>
          </thead>
          <tbody>
            {bindings.map((binding) => (
              <tr key={binding.bindingId}>
                <td>{binding.name}</td>
                <td>{binding.status}</td>
                <td>
                  {binding.workflowId}@{binding.workflowVersion}
                </td>
                <td>
                  {binding.cursor?.lastErrorCode
                    ? `Error: ${binding.cursor.lastErrorCode}`
                    : binding.cursor
                      ? `Last success: ${binding.cursor.lastSuccessAt ?? 'never'}`
                      : 'No cursor yet'}
                </td>
                <td>
                  {canManage && binding.status === 'active' && (
                    <button
                      type="button"
                      disabled={busyId === binding.bindingId}
                      onClick={() =>
                        void runAction(
                          binding.bindingId,
                          () =>
                            emailApi.disableInboundBinding(
                              binding.bindingId,
                              `"${binding.bindingId}-v${binding.version}"`,
                            ),
                          'Inbound binding disabled.',
                        )
                      }
                    >
                      Disable binding
                    </button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      <h3>Quarantine review</h3>
      {!loading && quarantine.length === 0 && (
        <EmptyState>No messages are waiting for quarantine review.</EmptyState>
      )}
      {quarantine.length > 0 && (
        <ul>
          {quarantine.map((receipt) => (
            <li key={receipt.receiptId}>
              <p>
                {receipt.receiptId} — {receipt.providerMessageId} — auth{' '}
                {receipt.senderAuthResult} ({receipt.senderAuthEvidence}) —{' '}
                {receipt.reasonCode}
              </p>
              {canManage && (
                <>
                  <input
                    aria-label={`Release reason for ${receipt.receiptId}`}
                    placeholder="Review reason in provider mailbox"
                    value={reasons[receipt.receiptId] ?? ''}
                    onChange={(event) =>
                      setReasons((current) => ({
                        ...current,
                        [receipt.receiptId]: event.target.value,
                      }))
                    }
                  />
                  <button
                    type="button"
                    disabled={
                      busyId === receipt.receiptId ||
                      !(reasons[receipt.receiptId] ?? '').trim()
                    }
                    onClick={() =>
                      void runAction(
                        receipt.receiptId,
                        () =>
                          emailApi.releaseInboundReceipt(
                            receipt.receiptId,
                            (reasons[receipt.receiptId] ?? '').trim(),
                          ),
                        'Quarantined message released and trigger queued.',
                      )
                    }
                  >
                    Release
                  </button>{' '}
                  <button
                    type="button"
                    disabled={busyId === receipt.receiptId}
                    onClick={() =>
                      void runAction(
                        receipt.receiptId,
                        () =>
                          emailApi.rejectInboundReceipt(
                            receipt.receiptId,
                            'Rejected during quarantine review',
                          ),
                        'Quarantined message rejected.',
                      )
                    }
                  >
                    Reject
                  </button>
                </>
              )}
            </li>
          ))}
        </ul>
      )}

      <h3>Receipt history</h3>
      {!loading && receipts.length === 0 && (
        <EmptyState>No inbound email receipts yet.</EmptyState>
      )}
      {receipts.length > 0 && (
        <table>
          <thead>
            <tr>
              <th>Receipt</th>
              <th>Status</th>
              <th>Reason</th>
              <th>Sender authentication</th>
              <th>Received</th>
            </tr>
          </thead>
          <tbody>
            {receipts.map((receipt) => (
              <tr key={receipt.receiptId}>
                <td>{receipt.receiptId}</td>
                <td>{receipt.status}</td>
                <td>{receipt.reasonCode ?? '—'}</td>
                <td>
                  {receipt.senderAuthResult} ({receipt.senderAuthEvidence})
                </td>
                <td>{receipt.receivedAt}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      <h3>Trigger history</h3>
      {!loading && triggers.length === 0 && (
        <EmptyState>No inbound workflow triggers yet.</EmptyState>
      )}
      {triggers.length > 0 && (
        <table>
          <thead>
            <tr>
              <th>Trigger</th>
              <th>Status</th>
              <th>Attempts</th>
              <th>Run</th>
              <th>Error</th>
              <th>Actions</th>
            </tr>
          </thead>
          <tbody>
            {triggers.map((trigger) => (
              <tr key={trigger.triggerId}>
                <td>{trigger.triggerId}</td>
                <td>{trigger.status}</td>
                <td>
                  {trigger.attempts}/{trigger.maxAttempts}
                </td>
                <td>{trigger.runId ?? '—'}</td>
                <td>{trigger.lastErrorCode ?? '—'}</td>
                <td>
                  {(canManage || canWrite) && trigger.status === 'failed' && (
                    <button
                      type="button"
                      disabled={busyId === trigger.triggerId}
                      onClick={() =>
                        void runAction(
                          trigger.triggerId,
                          () => emailApi.retryInboundTrigger(trigger.triggerId),
                          'Failed inbound trigger queued for retry.',
                        )
                      }
                    >
                      Retry trigger
                    </button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}
