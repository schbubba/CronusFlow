import { useEffect, useState, type FormEvent } from 'react';
import { webhooksApi, type WebhookSecretStatus } from '../../api/webhooksApi';
import { errorMessage, when } from '../../lib/format';
import { ConfirmDialog } from '../shared/ConfirmDialog';
import { ErrorNotice, LoadingState } from '../shared/Feedback';

interface WebhookSecretControlsProps {
  kind: 'subscription' | 'endpoint';
  webhookId: string;
  name: string;
  onChanged: () => void;
}

export function WebhookSecretControls({
  kind,
  webhookId,
  name,
  onChanged,
}: WebhookSecretControlsProps) {
  const [status, setStatus] = useState<WebhookSecretStatus | null>(null);
  const [statusLoading, setStatusLoading] = useState(true);
  const [statusError, setStatusError] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [secret, setSecret] = useState('');
  const [busy, setBusy] = useState(false);
  const [confirmRemove, setConfirmRemove] = useState(false);

  const loadStatus = async () => {
    setStatusLoading(true);
    setStatusError(null);
    try {
      const next =
        kind === 'subscription'
          ? await webhooksApi.subscriptionSecretStatus(webhookId)
          : await webhooksApi.inboundEndpointSecretStatus(webhookId);
      setStatus(next);
    } catch (cause) {
      setStatusError(errorMessage(cause));
    } finally {
      setStatusLoading(false);
    }
  };

  useEffect(() => {
    let active = true;
    setStatus(null);
    setStatusError(null);
    setActionError(null);
    setNotice(null);
    setSecret('');
    setStatusLoading(true);
    const task =
      kind === 'subscription'
        ? webhooksApi.subscriptionSecretStatus(webhookId)
        : webhooksApi.inboundEndpointSecretStatus(webhookId);
    task
      .then((next) => {
        if (active) {
          setStatus(next);
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setStatusError(errorMessage(cause));
        }
      })
      .finally(() => {
        if (active) {
          setStatusLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [kind, webhookId]);

  const submitSecret = async (event: FormEvent) => {
    event.preventDefault();
    if (!secret.trim()) {
      setActionError('Enter a signing secret.');
      return;
    }
    const wasSet = status?.secretSet ?? false;
    setBusy(true);
    setActionError(null);
    setNotice(null);
    try {
      const next =
        kind === 'subscription'
          ? await webhooksApi.setSubscriptionSecret(webhookId, secret)
          : await webhooksApi.setInboundEndpointSecret(webhookId, secret);
      setStatus(next);
      setSecret('');
      setNotice(wasSet ? 'Secret rotated.' : 'Secret saved.');
      onChanged();
    } catch (cause) {
      setActionError(errorMessage(cause));
    } finally {
      setBusy(false);
    }
  };

  const removeSecret = async () => {
    setBusy(true);
    setActionError(null);
    setNotice(null);
    try {
      const next =
        kind === 'subscription'
          ? await webhooksApi.removeSubscriptionSecret(webhookId)
          : await webhooksApi.removeInboundEndpointSecret(webhookId);
      setStatus(next);
      setSecret('');
      setNotice('Secret removed.');
      setConfirmRemove(false);
      onChanged();
    } catch (cause) {
      setActionError(errorMessage(cause));
      setConfirmRemove(false);
    } finally {
      setBusy(false);
    }
  };

  const warning =
    kind === 'subscription'
      ? 'Setting a new secret replaces the old secret immediately. The receiver must trust the new secret immediately.'
      : 'Setting a new secret replaces the old secret immediately. The sender must sign with the new secret immediately.';

  return (
    <div className="webhook-secret" role="group" aria-label={`Secret for ${name}`}>
      <h4>Signing secret</h4>
      {notice && (
        <p role="status" className="small">
          {notice}
        </p>
      )}
      {statusLoading ? (
        <LoadingState label="Loading secret status…" />
      ) : statusError !== null ? (
        <ErrorNotice message={statusError} onRetry={() => void loadStatus()} />
      ) : (
        <>
          <p className="small">
            Secret status:{' '}
            <strong>{status?.secretSet ? 'Set' : 'Not set'}</strong>
            {status?.secretUpdatedAt
              ? ` · last updated ${when(status.secretUpdatedAt)}`
              : ''}
          </p>
          {status?.warning && (
            <p className="notice notice-warning small">{status.warning}</p>
          )}
          {status?.restartRequired && (
            <p className="small">The runtime reports that a restart is required.</p>
          )}
          {actionError && <ErrorNotice message={actionError} />}
          <p className="small muted">{warning}</p>
          <form onSubmit={submitSecret} aria-label={`Secret form for ${name}`}>
            <label className="field">
              <span>Signing secret for {name}</span>
              <input
                type="password"
                autoComplete="new-password"
                value={secret}
                onChange={(event) => setSecret(event.target.value)}
              />
            </label>
            <div className="actions">
              <button
                type="submit"
                disabled={busy}
                aria-label={`${
                  status?.secretSet ? 'Rotate' : 'Set'
                } secret for ${name}`}
              >
                {status?.secretSet ? 'Rotate secret' : 'Set secret'}
              </button>
              {status?.secretSet && (
                <button
                  type="button"
                  className="danger"
                  disabled={busy}
                  aria-label={`Remove secret for ${name}`}
                  onClick={() => setConfirmRemove(true)}
                >
                  Remove secret
                </button>
              )}
            </div>
          </form>
          <ConfirmDialog
            open={confirmRemove}
            title={`Remove secret for ${name}?`}
            confirmLabel="Remove secret"
            danger
            busy={busy}
            onConfirm={() => void removeSecret()}
            onCancel={() => setConfirmRemove(false)}
          >
            {kind === 'subscription'
              ? 'The stored secret is removed. Outbound signing fails until a new secret is set.'
              : 'The stored secret is removed. Inbound verification fails until a new secret is set.'}
          </ConfirmDialog>
        </>
      )}
    </div>
  );
}
