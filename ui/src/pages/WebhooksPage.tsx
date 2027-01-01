import { useRef, useState, type KeyboardEvent } from 'react';
import { webhooksApi } from '../api/webhooksApi';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/shared/Feedback';
import { PageHeader } from '../components/shared/PageHeader';
import { DeliveriesPanel } from '../components/webhooks/DeliveriesPanel';
import { InboundEndpointsPanel } from '../components/webhooks/InboundEndpointsPanel';
import { InboundHistoryPanel } from '../components/webhooks/InboundHistoryPanel';
import { SubscriptionsPanel } from '../components/webhooks/SubscriptionsPanel';
import { useOrganization } from '../lib/organizationContext';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useAsyncLoad } from '../hooks/useAsyncLoad';

type WebhookTab = 'subscriptions' | 'endpoints' | 'deliveries' | 'history';

const tabs: Array<{ id: WebhookTab; label: string }> = [
  { id: 'subscriptions', label: 'Subscriptions' },
  { id: 'endpoints', label: 'Inbound endpoints' },
  { id: 'deliveries', label: 'Deliveries' },
  { id: 'history', label: 'Inbound history' },
];

export function WebhooksPage() {
  return (
    <SessionPermissionsBoundary>
      <WebhooksPageContent />
    </SessionPermissionsBoundary>
  );
}

function WebhooksPageContent() {
  const { permissions, can } = useSessionPermissions();
  const organization = useOrganization();
  const canManage = can('webhooks.manage');
  const organizationId = organization.activeOrganizationId;
  const [tab, setTab] = useState<WebhookTab>('subscriptions');
  const tabRefs = useRef<Array<HTMLButtonElement | null>>([]);

  const { data, error, busy, reload } = useAsyncLoad(
    () =>
      Promise.all([webhooksApi.overview(), webhooksApi.eventCatalogue()]).then(
        ([overview, catalogue]) => ({ overview, catalogue }),
      ),
    canManage && Boolean(organizationId),
  );

  if (!canManage) {
    return (
      <section className="page">
        <PageHeader
          title="Webhooks"
          description="Manage outbound subscriptions, inbound endpoints, delivery history and inbound triggers."
        />
        <PermissionDenied>
          {permissionRequiredText(
            'Managing webhooks',
            'webhooks.manage',
            permissions,
          ) ??
            'Managing webhooks needs the webhooks.manage permission. Human owners and administrators have it.'}
        </PermissionDenied>
      </section>
    );
  }

  if (!organizationId) {
    return (
      <section className="page">
        <PageHeader title="Webhooks" />
        <EmptyState>
          Select an active organization to manage webhooks.
        </EmptyState>
      </section>
    );
  }

  const onTabKeyDown = (event: KeyboardEvent<HTMLButtonElement>, index: number) => {
    let next = index;
    if (event.key === 'ArrowRight') {
      next = (index + 1) % tabs.length;
    } else if (event.key === 'ArrowLeft') {
      next = (index - 1 + tabs.length) % tabs.length;
    } else if (event.key === 'Home') {
      next = 0;
    } else if (event.key === 'End') {
      next = tabs.length - 1;
    } else {
      return;
    }
    event.preventDefault();
    setTab(tabs[next].id);
    tabRefs.current[next]?.focus();
  };

  return (
    <section className="page">
      <PageHeader
        title="Webhooks"
        description="Manage outbound subscriptions, inbound endpoints, delivery history and inbound triggers."
      />
      <p className="muted small">
        <a
          href="https://github.com/schbubba/CronusFlow/blob/main/docs/webhooks.md"
          target="_blank"
          rel="noreferrer"
        >
          Webhook operator guide
        </a>{' '}
        covers secret setup, retry rules and troubleshooting.
      </p>
      {busy && !data && <LoadingState label="Loading webhook overview…" />}
      {error && <ErrorNotice error={error} onRetry={reload} />}
      {data && (
        <>
          <div className="webhook-overview" aria-label="Webhook overview">
            <div className="card">
              <h2>Subscriptions</h2>
              <p className="small">
                {data.overview.subscriptions.active} active ·{' '}
                {data.overview.subscriptions.disabled} disabled ·{' '}
                {data.overview.subscriptions.total} total
              </p>
            </div>
            <div className="card">
              <h2>Inbound endpoints</h2>
              <p className="small">
                {data.overview.endpoints.active} active ·{' '}
                {data.overview.endpoints.disabled} disabled ·{' '}
                {data.overview.endpoints.total} total
              </p>
            </div>
            <div className="card">
              <h2>Catalogue</h2>
              <p className="small">
                Schema version {data.overview.catalogueSchemaVersion} ·{' '}
                {data.catalogue.events.length} event types
              </p>
            </div>
          </div>
          <p className="muted small">
            Stored signing secrets are never shown. Secret status, delivery
            history and inbound history use safe metadata only.
          </p>
          <div
            className="webhook-tabs"
            role="tablist"
            aria-label="Webhook management sections"
          >
            {tabs.map((item, index) => (
              <button
                key={item.id}
                ref={(node) => {
                  tabRefs.current[index] = node;
                }}
                type="button"
                role="tab"
                id={`webhook-tab-${item.id}`}
                aria-selected={tab === item.id}
                aria-controls={`webhook-panel-${item.id}`}
                tabIndex={tab === item.id ? 0 : -1}
                onClick={() => setTab(item.id)}
                onKeyDown={(event) => onTabKeyDown(event, index)}
              >
                {item.label}
              </button>
            ))}
          </div>
          {tabs.map((item) => (
            <section
              key={item.id}
              role="tabpanel"
              id={`webhook-panel-${item.id}`}
              aria-labelledby={`webhook-tab-${item.id}`}
              tabIndex={0}
              hidden={tab !== item.id}
            >
              {tab === 'subscriptions' && item.id === 'subscriptions' && (
                <SubscriptionsPanel
                  organizationId={organizationId}
                  catalogue={data.catalogue}
                  onChanged={reload}
                />
              )}
              {tab === 'endpoints' && item.id === 'endpoints' && (
                <InboundEndpointsPanel
                  organizationId={organizationId}
                  onChanged={reload}
                />
              )}
              {tab === 'deliveries' && item.id === 'deliveries' && (
                <DeliveriesPanel />
              )}
              {tab === 'history' && item.id === 'history' && (
                <InboundHistoryPanel />
              )}
            </section>
          ))}
        </>
      )}
    </section>
  );
}
