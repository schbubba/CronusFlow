import { useState } from 'react';
import { Link } from 'react-router-dom';
import { webhooksApi } from '../../api/webhooksApi';
import { errorMessage, when } from '../../lib/format';
import { useAsyncLoad } from '../../hooks/useAsyncLoad';
import { EmptyState, ErrorNotice, LoadingState } from '../shared/Feedback';
import { StatusBadge } from '../shared/StatusBadge';
import { usePagedList } from './usePagedList';

export function InboundHistoryPanel() {
  const endpoints = useAsyncLoad(() => webhooksApi.inboundEndpoints(), true);
  const [endpointId, setEndpointId] = useState('');
  const [receiptStatus, setReceiptStatus] = useState('');
  const [triggerStatus, setTriggerStatus] = useState('');
  const [notice, setNotice] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);

  const receipts = usePagedList(
    (cursor) =>
      webhooksApi.inboundReceipts({
        endpointId: endpointId || undefined,
        status: receiptStatus || undefined,
        cursor,
        limit: 50,
      }),
    `${endpointId}|${receiptStatus}`,
  );

  const triggers = usePagedList(
    (cursor) =>
      webhooksApi.inboundTriggers({
        endpointId: endpointId || undefined,
        status: triggerStatus || undefined,
        cursor,
        limit: 50,
      }),
    `${endpointId}|${triggerStatus}`,
  );

  const endpointName = (id: string) =>
    endpoints.data?.items.find((item) => item.endpointId === id)?.name ??
    'Unknown endpoint';

  const retryTrigger = async (triggerId: string) => {
    setActionError(null);
    setNotice(null);
    setBusyId(triggerId);
    try {
      await webhooksApi.retryInboundTrigger(triggerId);
      setNotice('Trigger queued for retry.');
      triggers.reload();
    } catch (cause) {
      setActionError(errorMessage(cause));
    } finally {
      setBusyId(null);
    }
  };

  return (
    <div className="webhook-panel">
      <section className="card" aria-labelledby="webhook-inbound-filters">
        <h2 id="webhook-inbound-filters">Filters</h2>
        <div className="webhook-filters">
          <label className="field">
            <span>Endpoint filter</span>
            <select
              value={endpointId}
              onChange={(event) => setEndpointId(event.target.value)}
            >
              <option value="">All endpoints</option>
              {(endpoints.data?.items ?? []).map((item) => (
                <option key={item.endpointId} value={item.endpointId}>
                  {item.name}
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Receipt status</span>
            <select
              value={receiptStatus}
              onChange={(event) => setReceiptStatus(event.target.value)}
            >
              <option value="">All receipt statuses</option>
              <option value="accepted">Accepted</option>
              <option value="duplicate">Duplicate</option>
              <option value="rejected">Rejected</option>
            </select>
          </label>
          <label className="field">
            <span>Trigger status</span>
            <select
              value={triggerStatus}
              onChange={(event) => setTriggerStatus(event.target.value)}
            >
              <option value="">All trigger statuses</option>
              <option value="pending">Pending</option>
              <option value="dispatching">Dispatching</option>
              <option value="succeeded">Succeeded</option>
              <option value="failed">Failed</option>
            </select>
          </label>
        </div>
        {endpoints.error && (
          <ErrorNotice error={endpoints.error} onRetry={endpoints.reload} />
        )}
      </section>

      {notice && (
        <p role="status" className="small">
          {notice}
        </p>
      )}
      {actionError && <ErrorNotice message={actionError} />}

      <section aria-labelledby="webhook-receipt-list">
        <h2 id="webhook-receipt-list">Inbound receipts</h2>
        {receipts.loading && !receipts.items.length && (
          <LoadingState label="Loading inbound receipts…" />
        )}
        {receipts.error && (
          <ErrorNotice message={receipts.error} onRetry={receipts.reload} />
        )}
        {!receipts.loading && !receipts.error && receipts.items.length === 0 && (
          <EmptyState>No inbound receipts match these filters.</EmptyState>
        )}
        {receipts.items.length > 0 && (
          <ul className="webhook-list">
            {receipts.items.map((receipt) => (
              <li key={receipt.receiptId} className="card webhook-card">
                <div className="webhook-card-head">
                  <h3>
                    <code>{receipt.eventId ?? 'No event id'}</code>
                  </h3>
                  <StatusBadge status={receipt.status} />
                </div>
                <dl className="facts">
                  <dt>Receipt ID</dt>
                  <dd>
                    <code>{receipt.receiptId}</code>
                  </dd>
                  <dt>Endpoint</dt>
                  <dd>
                    {endpointName(receipt.endpointId)} (
                    <code>{receipt.endpointId}</code>)
                  </dd>
                  <dt>Reason</dt>
                  <dd>{receipt.reasonCode ?? '—'}</dd>
                  <dt>Trigger ID</dt>
                  <dd>{receipt.triggerId ?? '—'}</dd>
                  <dt>Payload bytes</dt>
                  <dd>{receipt.payloadBytes ?? '—'}</dd>
                  <dt>Payload hash</dt>
                  <dd>
                    {receipt.payloadHash ? (
                      <code>{receipt.payloadHash}</code>
                    ) : (
                      '—'
                    )}
                  </dd>
                  <dt>Received</dt>
                  <dd>{when(receipt.receivedAt)}</dd>
                  <dt>Expires</dt>
                  <dd>{when(receipt.expiresAt)}</dd>
                </dl>
              </li>
            ))}
          </ul>
        )}
        {receipts.nextCursor && (
          <div className="actions">
            <button
              type="button"
              disabled={receipts.loadingMore}
              onClick={() => void receipts.loadMore()}
            >
              {receipts.loadingMore ? 'Loading more…' : 'Load more receipts'}
            </button>
          </div>
        )}
      </section>

      <section aria-labelledby="webhook-trigger-list">
        <h2 id="webhook-trigger-list">Inbound trigger jobs</h2>
        {triggers.loading && !triggers.items.length && (
          <LoadingState label="Loading inbound trigger jobs…" />
        )}
        {triggers.error && (
          <ErrorNotice message={triggers.error} onRetry={triggers.reload} />
        )}
        {!triggers.loading && !triggers.error && triggers.items.length === 0 && (
          <EmptyState>No inbound trigger jobs match these filters.</EmptyState>
        )}
        {triggers.items.length > 0 && (
          <ul className="webhook-list">
            {triggers.items.map((trigger) => (
              <li key={trigger.triggerId} className="card webhook-card">
                <div className="webhook-card-head">
                  <h3>
                    <code>{trigger.eventId}</code>
                  </h3>
                  <StatusBadge status={trigger.status} />
                </div>
                <dl className="facts">
                  <dt>Trigger ID</dt>
                  <dd>
                    <code>{trigger.triggerId}</code>
                  </dd>
                  <dt>Endpoint</dt>
                  <dd>
                    {endpointName(trigger.endpointId)} (
                    <code>{trigger.endpointId}</code>)
                  </dd>
                  <dt>Receipt ID</dt>
                  <dd>
                    <code>{trigger.receiptId}</code>
                  </dd>
                  <dt>Project</dt>
                  <dd>{trigger.projectId}</dd>
                  <dt>Workflow</dt>
                  <dd>
                    {trigger.workflowId}@{trigger.workflowVersion}
                  </dd>
                  <dt>Service identity</dt>
                  <dd>
                    <code>{trigger.serviceIdentityId}</code>
                  </dd>
                  <dt>Attempts</dt>
                  <dd>{trigger.attempts}</dd>
                  <dt>Error code</dt>
                  <dd>{trigger.lastErrorCode ?? '—'}</dd>
                  <dt>Error</dt>
                  <dd>{trigger.lastError ?? '—'}</dd>
                  <dt>Run</dt>
                  <dd>
                    {trigger.runId ? (
                      <Link to={`/runs/${encodeURIComponent(trigger.runId)}`}>
                        Open run {trigger.runId}
                      </Link>
                    ) : (
                      '—'
                    )}
                  </dd>
                  <dt>Created</dt>
                  <dd>{when(trigger.createdAt)}</dd>
                  <dt>Updated</dt>
                  <dd>{when(trigger.updatedAt)}</dd>
                  <dt>Completed</dt>
                  <dd>{when(trigger.completedAt)}</dd>
                  <dt>Next attempt</dt>
                  <dd>{when(trigger.nextAttemptAt)}</dd>
                  <dt>Expires</dt>
                  <dd>{when(trigger.expiresAt)}</dd>
                </dl>
                {trigger.status === 'failed' && (
                  <div className="actions">
                    <button
                      type="button"
                      aria-label={`Retry trigger ${trigger.triggerId}`}
                      disabled={busyId === trigger.triggerId}
                      onClick={() => void retryTrigger(trigger.triggerId)}
                    >
                      Retry trigger
                    </button>
                  </div>
                )}
              </li>
            ))}
          </ul>
        )}
        {triggers.nextCursor && (
          <div className="actions">
            <button
              type="button"
              disabled={triggers.loadingMore}
              onClick={() => void triggers.loadMore()}
            >
              {triggers.loadingMore ? 'Loading more…' : 'Load more triggers'}
            </button>
          </div>
        )}
      </section>
    </div>
  );
}
