import { useEffect, useRef, useState, type FormEvent } from 'react';
import {
  webhooksApi,
  type WebhookDelivery,
  type WebhookDeliveryDetail,
} from '../../api/webhooksApi';
import { errorMessage, when } from '../../lib/format';
import { useAsyncLoad } from '../../hooks/useAsyncLoad';
import { EmptyState, ErrorNotice, LoadingState } from '../shared/Feedback';
import { StatusBadge } from '../shared/StatusBadge';
import { usePagedList } from './usePagedList';

interface DeliveryRowProps {
  delivery: WebhookDelivery;
  subscriptionName: string;
  busy: boolean;
  onRetry: (deliveryId: string) => void;
  onResolve: (exceptionId: string, note: string) => Promise<boolean>;
}

function DeliveryRow({
  delivery,
  subscriptionName,
  busy,
  onRetry,
  onResolve,
}: DeliveryRowProps) {
  const [showDetails, setShowDetails] = useState(delivery.status === 'unknown');
  const [detail, setDetail] = useState<WebhookDeliveryDetail | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailError, setDetailError] = useState<string | null>(null);
  const [note, setNote] = useState('');
  const [resolving, setResolving] = useState(false);
  const active = useRef(true);
  const detailId = `delivery-detail-${delivery.deliveryId}`;

  useEffect(() => {
    active.current = true;
    return () => {
      active.current = false;
    };
  }, []);

  const loadDetail = async () => {
    setDetailLoading(true);
    setDetailError(null);
    try {
      const next = await webhooksApi.delivery(delivery.deliveryId);
      if (active.current) {
        setDetail(next);
      }
    } catch (cause) {
      if (active.current) {
        setDetailError(errorMessage(cause));
      }
    } finally {
      if (active.current) {
        setDetailLoading(false);
      }
    }
  };

  useEffect(() => {
    if (delivery.status === 'unknown') {
      setShowDetails(true);
      void loadDetail();
    } else {
      setShowDetails(false);
      setDetail(null);
      setDetailError(null);
    }
  }, [delivery.deliveryId, delivery.status]);

  const toggleDetails = () => {
    if (showDetails) {
      setShowDetails(false);
      return;
    }
    setShowDetails(true);
    if (!detail && !detailLoading) {
      void loadDetail();
    }
  };

  const resolveException = async (event: FormEvent) => {
    event.preventDefault();
    const exception = detail?.exception;
    if (!exception || !note.trim()) {
      return;
    }
    setResolving(true);
    const ok = await onResolve(exception.exceptionId, note.trim());
    setResolving(false);
    if (ok) {
      setNote('');
      void loadDetail();
    }
  };

  return (
    <li className="card webhook-card">
      <div className="webhook-card-head">
        <h3>
          <code>{delivery.eventId}</code>
        </h3>
        <StatusBadge status={delivery.status} />
      </div>
      <dl className="facts">
        <dt>Delivery ID</dt>
        <dd>
          <code>{delivery.deliveryId}</code>
        </dd>
        <dt>Subscription</dt>
        <dd>
          {subscriptionName} (<code>{delivery.subscriptionId}</code>)
        </dd>
        <dt>Attempts</dt>
        <dd>{delivery.attempts}</dd>
        <dt>Response status</dt>
        <dd>{delivery.responseStatus ?? '—'}</dd>
        <dt>Error code</dt>
        <dd>{delivery.lastErrorCode ?? '—'}</dd>
        <dt>Error</dt>
        <dd>{delivery.lastError ?? '—'}</dd>
        <dt>Created</dt>
        <dd>{when(delivery.createdAt)}</dd>
        <dt>Updated</dt>
        <dd>{when(delivery.updatedAt)}</dd>
        <dt>Completed</dt>
        <dd>{when(delivery.completedAt)}</dd>
        <dt>Next attempt</dt>
        <dd>{when(delivery.nextAttemptAt)}</dd>
        <dt>Expires</dt>
        <dd>{when(delivery.expiresAt)}</dd>
      </dl>
      <div className="actions">
        {delivery.status === 'failed' && (
          <button
            type="button"
            aria-label={`Retry delivery ${delivery.deliveryId}`}
            disabled={busy}
            onClick={() => onRetry(delivery.deliveryId)}
          >
            Retry
          </button>
        )}
        <button
          type="button"
          aria-label={`${
            showDetails ? 'Hide' : 'View'
          } details for ${delivery.deliveryId}`}
          aria-expanded={showDetails}
          aria-controls={detailId}
          onClick={toggleDetails}
        >
          {showDetails ? 'Hide details' : 'View details'}
        </button>
      </div>
      <div className="webhook-detail" id={detailId} hidden={!showDetails}>
        {showDetails && (
          <>
            {detailLoading && <LoadingState label="Loading delivery details…" />}
            {detailError && (
              <ErrorNotice
                message={detailError}
                onRetry={() => void loadDetail()}
              />
            )}
            {detail && (
            <>
              {detail.exception ? (
                <div
                  role="group"
                  aria-label={`Exception for delivery ${delivery.deliveryId}`}
                >
                  <h4>Delivery exception</h4>
                  <p className="small">
                    Status:{' '}
                    <strong>
                      {detail.exception.status === 'open' ? 'Open' : 'Resolved'}
                    </strong>{' '}
                    · Reason: <code>{detail.exception.reasonCode}</code>
                  </p>
                  <p className="small">{detail.exception.detail}</p>
                  {detail.exception.status === 'open' ? (
                    <form onSubmit={resolveException}>
                      <label className="field">
                        <span>
                          Resolution note for {detail.exception.exceptionId}
                        </span>
                        <input
                          value={note}
                          maxLength={500}
                          onChange={(event) => setNote(event.target.value)}
                          required
                        />
                      </label>
                      <button type="submit" disabled={resolving || busy}>
                        Resolve exception
                      </button>
                      <p className="muted small">
                        Resolving closes the exception only. An unknown outcome
                        is never replayed.
                      </p>
                    </form>
                  ) : (
                    <p className="small">
                      Resolved {when(detail.exception.resolvedAt)}
                      {detail.exception.resolutionNote
                        ? ` · Note: ${detail.exception.resolutionNote}`
                        : ''}
                    </p>
                  )}
                </div>
              ) : (
                <p className="muted small">
                  No delivery exception is recorded for this delivery.
                </p>
              )}
            </>
            )}
          </>
        )}
      </div>
    </li>
  );
}

export function DeliveriesPanel() {
  const subscriptions = useAsyncLoad(() => webhooksApi.subscriptions(), true);
  const [subscriptionId, setSubscriptionId] = useState('');
  const [status, setStatus] = useState('');
  const [notice, setNotice] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);

  const deliveries = usePagedList(
    (cursor) =>
      webhooksApi.deliveries({
        subscriptionId: subscriptionId || undefined,
        status: status || undefined,
        cursor,
        limit: 50,
      }),
    `${subscriptionId}|${status}`,
  );

  const subscriptionName = (id: string) =>
    subscriptions.data?.items.find((item) => item.subscriptionId === id)
      ?.name ?? 'Unknown subscription';

  const retryDelivery = async (deliveryId: string) => {
    setActionError(null);
    setNotice(null);
    setBusyId(deliveryId);
    try {
      await webhooksApi.retryDelivery(deliveryId);
      setNotice('Delivery queued for retry.');
      deliveries.reload();
    } catch (cause) {
      setActionError(errorMessage(cause));
    } finally {
      setBusyId(null);
    }
  };

  const resolveException = async (
    exceptionId: string,
    note: string,
  ): Promise<boolean> => {
    setActionError(null);
    setNotice(null);
    setBusyId(exceptionId);
    try {
      await webhooksApi.resolveDeliveryException(exceptionId, note);
      setNotice('Exception resolved.');
      deliveries.reload();
      return true;
    } catch (cause) {
      setActionError(errorMessage(cause));
      return false;
    } finally {
      setBusyId(null);
    }
  };

  return (
    <div className="webhook-panel">
      <section className="card" aria-labelledby="webhook-delivery-filters">
        <h2 id="webhook-delivery-filters">Filters</h2>
        <div className="webhook-filters">
          <label className="field">
            <span>Subscription filter</span>
            <select
              value={subscriptionId}
              onChange={(event) => setSubscriptionId(event.target.value)}
            >
              <option value="">All subscriptions</option>
              {(subscriptions.data?.items ?? []).map((item) => (
                <option
                  key={item.subscriptionId}
                  value={item.subscriptionId}
                >
                  {item.name}
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Delivery status</span>
            <select
              value={status}
              onChange={(event) => setStatus(event.target.value)}
            >
              <option value="">All statuses</option>
              <option value="pending">Pending</option>
              <option value="dispatching">Dispatching</option>
              <option value="succeeded">Succeeded</option>
              <option value="failed">Failed</option>
              <option value="unknown">Unknown</option>
            </select>
          </label>
        </div>
      </section>
      <section aria-labelledby="webhook-delivery-list">
        <h2 id="webhook-delivery-list">Delivery history</h2>
        {notice && (
          <p role="status" className="small">
            {notice}
          </p>
        )}
        {actionError && <ErrorNotice message={actionError} />}
        {subscriptions.error && (
          <ErrorNotice
            error={subscriptions.error}
            onRetry={subscriptions.reload}
          />
        )}
        {deliveries.loading && !deliveries.items.length && (
          <LoadingState label="Loading delivery history…" />
        )}
        {deliveries.error && (
          <ErrorNotice message={deliveries.error} onRetry={deliveries.reload} />
        )}
        {!deliveries.loading &&
          !deliveries.error &&
          deliveries.items.length === 0 && (
            <EmptyState>No deliveries match these filters.</EmptyState>
          )}
        {deliveries.items.length > 0 && (
          <ul className="webhook-list">
            {deliveries.items.map((delivery) => (
              <DeliveryRow
                key={delivery.deliveryId}
                delivery={delivery}
                subscriptionName={subscriptionName(delivery.subscriptionId)}
                busy={busyId === delivery.deliveryId}
                onRetry={(id) => void retryDelivery(id)}
                onResolve={resolveException}
              />
            ))}
          </ul>
        )}
        {deliveries.nextCursor && (
          <div className="actions">
            <button
              type="button"
              disabled={deliveries.loadingMore}
              onClick={() => void deliveries.loadMore()}
            >
              {deliveries.loadingMore ? 'Loading more…' : 'Load more deliveries'}
            </button>
          </div>
        )}
      </section>
    </div>
  );
}
