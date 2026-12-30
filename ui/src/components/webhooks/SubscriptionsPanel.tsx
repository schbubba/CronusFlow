import { useState, type FormEvent } from 'react';
import {
  webhooksApi,
  type WebhookEventCatalogue,
  type WebhookSubscription,
} from '../../api/webhooksApi';
import { errorMessage, when } from '../../lib/format';
import { useAsyncLoad } from '../../hooks/useAsyncLoad';
import { loadOrganizationProjects } from '../../pages/organizations/organizationProjects';
import { ConfirmDialog } from '../shared/ConfirmDialog';
import { EmptyState, ErrorNotice, LoadingState } from '../shared/Feedback';
import { StatusBadge } from '../shared/StatusBadge';
import { WebhookSecretControls } from './WebhookSecretControls';

interface SubscriptionsPanelProps {
  organizationId: string;
  catalogue: WebhookEventCatalogue;
  onChanged: () => void;
}

export function SubscriptionsPanel({
  organizationId,
  catalogue,
  onChanged,
}: SubscriptionsPanelProps) {
  const subscriptions = useAsyncLoad(() => webhooksApi.subscriptions(), true);
  const projects = useAsyncLoad(
    () =>
      loadOrganizationProjects(organizationId).then((items) =>
        items.filter((project) => project.status === 'active'),
      ),
    Boolean(organizationId),
  );

  const [notice, setNotice] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [deleteTarget, setDeleteTarget] = useState<WebhookSubscription | null>(
    null,
  );
  const [deleting, setDeleting] = useState(false);

  const [name, setName] = useState('');
  const [projectId, setProjectId] = useState('');
  const [targetUrl, setTargetUrl] = useState('');
  const [eventTypes, setEventTypes] = useState<string[]>([]);

  const [editingId, setEditingId] = useState<string | null>(null);
  const [editName, setEditName] = useState('');
  const [editTargetUrl, setEditTargetUrl] = useState('');
  const [editEventTypes, setEditEventTypes] = useState<string[]>([]);

  const run = async (label: string, task: () => Promise<unknown>) => {
    setActionError(null);
    setNotice(null);
    setSubmitting(true);
    try {
      await task();
      setNotice(label);
      subscriptions.reload();
      onChanged();
    } catch (cause) {
      setActionError(errorMessage(cause));
    } finally {
      setSubmitting(false);
    }
  };

  const toggleEventType = (
    values: string[],
    setValues: (next: string[]) => void,
    eventType: string,
  ) => {
    setValues(
      values.includes(eventType)
        ? values.filter((value) => value !== eventType)
        : [...values, eventType],
    );
  };

  const submitCreate = (event: FormEvent) => {
    event.preventDefault();
    if (eventTypes.length === 0) {
      setActionError('Select at least one event type.');
      return;
    }
    void run('Subscription created.', async () => {
      await webhooksApi.createSubscription({
        name: name.trim(),
        projectId: projectId || null,
        targetUrl: targetUrl.trim(),
        eventTypes,
        schemaVersion: 1,
      });
      setName('');
      setProjectId('');
      setTargetUrl('');
      setEventTypes([]);
    });
  };

  const beginEdit = (subscription: WebhookSubscription) => {
    setActionError(null);
    setNotice(null);
    setEditingId(subscription.subscriptionId);
    setEditName(subscription.name);
    setEditTargetUrl(subscription.targetUrl);
    setEditEventTypes([...subscription.eventTypes]);
  };

  const submitEdit = (event: FormEvent) => {
    event.preventDefault();
    if (!editingId) {
      return;
    }
    if (editEventTypes.length === 0) {
      setActionError('Select at least one event type.');
      return;
    }
    void run(`Subscription ${editName.trim()} updated.`, async () => {
      await webhooksApi.updateSubscription(editingId, {
        name: editName.trim(),
        targetUrl: editTargetUrl.trim(),
        eventTypes: editEventTypes,
        schemaVersion: 1,
      });
      setEditingId(null);
    });
  };

  const toggleStatus = (subscription: WebhookSubscription) => {
    const disabling = subscription.status === 'active';
    void run(disabling ? 'Subscription disabled.' : 'Subscription enabled.', () =>
      webhooksApi.updateSubscription(subscription.subscriptionId, {
        status: disabling ? 'disabled' : 'active',
      }),
    );
  };

  const confirmDelete = async () => {
    if (!deleteTarget) {
      return;
    }
    setDeleting(true);
    await run('Subscription deleted.', async () => {
      await webhooksApi.deleteSubscription(deleteTarget.subscriptionId);
      if (editingId === deleteTarget.subscriptionId) {
        setEditingId(null);
      }
      setDeleteTarget(null);
    });
    setDeleting(false);
  };

  return (
    <div className="webhook-panel">
      <section className="card" aria-labelledby="webhook-create-subscription">
        <h2 id="webhook-create-subscription">Create subscription</h2>
        <p className="muted small">
          Outbound subscriptions target a public HTTPS URL and select explicit
          event types from the closed catalogue. There is no wildcard.
        </p>
        {notice && (
          <p role="status" className="small">
            {notice}
          </p>
        )}
        {actionError && <ErrorNotice message={actionError} />}
        <form
          aria-label="New subscription form"
          onSubmit={submitCreate}
        >
          <label className="field">
            <span>Subscription name</span>
            <input
              value={name}
              maxLength={120}
              onChange={(event) => setName(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>Project scope</span>
            <select
              value={projectId}
              onChange={(event) => setProjectId(event.target.value)}
              disabled={projects.busy && !projects.data}
            >
              <option value="">Whole organization</option>
              {(projects.data ?? []).map((project) => (
                <option key={project.projectId} value={project.projectId}>
                  {project.name} ({project.projectId})
                </option>
              ))}
            </select>
          </label>
          {projects.error && (
            <ErrorNotice error={projects.error} onRetry={projects.reload} />
          )}
          <label className="field">
            <span>Target URL</span>
            <input
              type="url"
              value={targetUrl}
              maxLength={1024}
              placeholder="https://receiver.example.com/storyforge/events"
              onChange={(event) => setTargetUrl(event.target.value)}
              required
            />
          </label>
          <fieldset className="webhook-fieldset">
            <legend>Event types</legend>
            <p className="muted small">
              Schema version {catalogue.schemaVersion}. Envelope limit{' '}
              {catalogue.maxEnvelopeBytes} bytes.
            </p>
            {catalogue.events.map((entry) => (
              <label key={entry.type} className="checkbox-field">
                <input
                  type="checkbox"
                  checked={eventTypes.includes(entry.type)}
                  onChange={() =>
                    toggleEventType(eventTypes, setEventTypes, entry.type)
                  }
                />
                <span>
                  <code>{entry.type}</code>{' '}
                  <span className="muted small">{entry.description}</span>
                </span>
              </label>
            ))}
          </fieldset>
          <div className="actions">
            <button type="submit" disabled={submitting}>
              Create subscription
            </button>
          </div>
        </form>
      </section>

      <section aria-labelledby="webhook-subscription-list">
        <h2 id="webhook-subscription-list">Subscriptions</h2>
        {subscriptions.busy && !subscriptions.data && (
          <LoadingState label="Loading subscriptions…" />
        )}
        {subscriptions.error && (
          <ErrorNotice
            error={subscriptions.error}
            onRetry={subscriptions.reload}
          />
        )}
        {subscriptions.data && subscriptions.data.items.length === 0 && (
          <EmptyState>No webhook subscriptions yet.</EmptyState>
        )}
        {subscriptions.data && subscriptions.data.items.length > 0 && (
          <ul className="webhook-list">
            {subscriptions.data.items.map((subscription) => (
              <li
                key={subscription.subscriptionId}
                className="card webhook-card"
              >
                <div className="webhook-card-head">
                  <h3>{subscription.name}</h3>
                  <StatusBadge status={subscription.status} />
                </div>
                <dl className="facts">
                  <dt>Subscription ID</dt>
                  <dd>
                    <code>{subscription.subscriptionId}</code>
                  </dd>
                  <dt>Scope</dt>
                  <dd>{subscription.projectId ?? 'Whole organization'}</dd>
                  <dt>Target URL</dt>
                  <dd>
                    <code>{subscription.targetUrl}</code>
                  </dd>
                  <dt>Event types</dt>
                  <dd>
                    <span className="package-tags">
                      {subscription.eventTypes.map((eventType) => (
                        <span key={eventType} className="tag">
                          {eventType}
                        </span>
                      ))}
                    </span>
                  </dd>
                  <dt>Schema version</dt>
                  <dd>{subscription.schemaVersion}</dd>
                  <dt>Secret updated</dt>
                  <dd>{when(subscription.secretUpdatedAt)}</dd>
                  <dt>Version</dt>
                  <dd>{subscription.version}</dd>
                  <dt>Updated</dt>
                  <dd>{when(subscription.updatedAt)}</dd>
                </dl>
                <div className="actions">
                  <button
                    type="button"
                    aria-label={`Edit ${subscription.name}`}
                    onClick={() => beginEdit(subscription)}
                    disabled={submitting}
                  >
                    Edit
                  </button>
                  <button
                    type="button"
                    aria-label={`${
                      subscription.status === 'active' ? 'Disable' : 'Enable'
                    } ${subscription.name}`}
                    onClick={() => toggleStatus(subscription)}
                    disabled={submitting}
                  >
                    {subscription.status === 'active' ? 'Disable' : 'Enable'}
                  </button>
                  <button
                    type="button"
                    className="danger"
                    aria-label={`Delete ${subscription.name}`}
                    onClick={() => setDeleteTarget(subscription)}
                    disabled={submitting}
                  >
                    Delete
                  </button>
                </div>
                {editingId === subscription.subscriptionId && (
                  <form
                    className="webhook-edit-form"
                    aria-label={`Edit subscription ${subscription.name}`}
                    onSubmit={submitEdit}
                  >
                    <h4>Edit subscription</h4>
                    <label className="field">
                      <span>Edit subscription name</span>
                      <input
                        value={editName}
                        maxLength={120}
                        onChange={(event) => setEditName(event.target.value)}
                        required
                      />
                    </label>
                    <label className="field">
                      <span>Edit target URL</span>
                      <input
                        type="url"
                        value={editTargetUrl}
                        maxLength={1024}
                        onChange={(event) => setEditTargetUrl(event.target.value)}
                        required
                      />
                    </label>
                    <fieldset className="webhook-fieldset">
                      <legend>Edit event types</legend>
                      {catalogue.events.map((entry) => (
                        <label key={entry.type} className="checkbox-field">
                          <input
                            type="checkbox"
                            checked={editEventTypes.includes(entry.type)}
                            onChange={() =>
                              toggleEventType(
                                editEventTypes,
                                setEditEventTypes,
                                entry.type,
                              )
                            }
                          />
                          <span>
                            <code>{entry.type}</code>{' '}
                            <span className="muted small">
                              {entry.description}
                            </span>
                          </span>
                        </label>
                      ))}
                    </fieldset>
                    <div className="actions">
                      <button type="submit" disabled={submitting}>
                        Save subscription
                      </button>
                      <button
                        type="button"
                        disabled={submitting}
                        onClick={() => setEditingId(null)}
                      >
                        Cancel edit
                      </button>
                    </div>
                  </form>
                )}
                <WebhookSecretControls
                  kind="subscription"
                  webhookId={subscription.subscriptionId}
                  name={subscription.name}
                  onChanged={() => {
                    subscriptions.reload();
                    onChanged();
                  }}
                />
              </li>
            ))}
          </ul>
        )}
      </section>

      <ConfirmDialog
        open={deleteTarget !== null}
        title="Delete subscription?"
        confirmLabel="Delete subscription"
        danger
        busy={deleting}
        onConfirm={() => void confirmDelete()}
        onCancel={() => setDeleteTarget(null)}
      >
        Delete {deleteTarget?.name}? Its vault secret is removed and the record is
        marked deleted. Existing history stays available until retention cleanup.
      </ConfirmDialog>
    </div>
  );
}
