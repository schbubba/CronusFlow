import { BrandHeading } from '../components/shared/BrandMark';

export type SupportConsentState =
  | 'pending'
  | 'approved'
  | 'denied'
  | 'revoked'
  | 'expired'
  | 'error';

export type SupportConsentPageProps = {
  state: SupportConsentState;
  grantId?: string | null;
  accountLabel?: string | null;
  organizationLabel?: string | null;
  scope?: string | null;
  reason?: string | null;
  expiresAt?: string | null;
  message?: string | null;
  onApprove?: () => void;
  onDeny?: () => void;
};

const STATE_MESSAGES: Record<Exclude<SupportConsentState, 'pending' | 'error'>, string> = {
  approved: 'Support access is approved for the stated time window.',
  denied: 'Support access was denied.',
  revoked: 'Support access was revoked.',
  expired: 'This support access request has expired.',
};

export function SupportConsentPage({
  state,
  grantId,
  accountLabel,
  organizationLabel,
  scope,
  reason,
  expiresAt,
  message,
  onApprove,
  onDeny,
}: SupportConsentPageProps) {
  return (
    <main className="connect auth-shell">
      <BrandHeading title="CronusFlow" />
      <section aria-labelledby="support-consent-heading">
        <h2 id="support-consent-heading">Support access consent</h2>

        <dl>
          {grantId && (
            <>
              <dt>Request</dt>
              <dd>{grantId}</dd>
            </>
          )}
          {accountLabel && (
            <>
              <dt>Account</dt>
              <dd>{accountLabel}</dd>
            </>
          )}
          {organizationLabel && (
            <>
              <dt>Organization</dt>
              <dd>{organizationLabel}</dd>
            </>
          )}
          {scope && (
            <>
              <dt>Scope</dt>
              <dd>{scope}</dd>
            </>
          )}
          {reason && (
            <>
              <dt>Reason</dt>
              <dd>{reason}</dd>
            </>
          )}
          {expiresAt && (
            <>
              <dt>Expires</dt>
              <dd>
                <time dateTime={expiresAt}>{expiresAt}</time>
              </dd>
            </>
          )}
        </dl>

        {state === 'pending' && (
          <>
            <p role="status">
              {message || 'A platform operator requests temporary support access.'}
            </p>
            <div className="button-row">
              <button type="button" className="primary" onClick={onApprove}>
                Approve support access
              </button>
              <button type="button" onClick={onDeny}>
                Deny support access
              </button>
            </div>
          </>
        )}

        {state !== 'pending' && state !== 'error' && (
          <p role="status">{message || STATE_MESSAGES[state]}</p>
        )}

        {state === 'error' && (
          <p role="alert">
            {message || 'The support access request could not be loaded. Try again.'}
          </p>
        )}
      </section>
    </main>
  );
}
