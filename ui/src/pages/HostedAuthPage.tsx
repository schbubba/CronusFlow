import { BrandHeading } from '../components/shared/BrandMark';

export type HostedAuthState =
  | 'loading'
  | 'sign-in'
  | 'consent'
  | 'signed-out'
  | 'expired'
  | 'denied'
  | 'error';

export type HostedAuthPageProps = {
  state: HostedAuthState;
  issuer?: string | null;
  displayName?: string | null;
  message?: string | null;
  onSignIn?: () => void;
  onConsent?: () => void;
  consentActionLabel?: string;
  onDenyConsent?: () => void;
  onSignOut?: () => void;
  onRetry?: () => void;
};

const DEFAULT_SIGN_IN_MESSAGE = 'Sign in with your organization identity provider.';
const DEFAULT_CONSENT_MESSAGE =
  'Allow CronusFlow to use your hosted identity for this session.';
const DEFAULT_EXPIRED_MESSAGE = 'Your hosted session expired. Sign in again to continue.';
const DEFAULT_DENIED_MESSAGE = 'Hosted sign-in was denied. Contact your administrator if this continues.';
const DEFAULT_ERROR_MESSAGE = 'Hosted sign-in failed. Try again.';

export function HostedAuthPage({
  state,
  issuer,
  displayName,
  message,
  onSignIn,
  onConsent,
  consentActionLabel,
  onDenyConsent,
  onSignOut,
  onRetry,
}: HostedAuthPageProps) {
  const identityLabel = displayName?.trim() || issuer?.trim() || null;

  return (
    <main className="connect auth-shell">
      <BrandHeading title="CronusFlow" />
      <section aria-labelledby="hosted-auth-heading">
        <h2 id="hosted-auth-heading">Hosted sign-in</h2>

        {state === 'loading' && (
          <p role="status">Signing you in…</p>
        )}

        {state === 'sign-in' && (
          <>
            <p>{message || DEFAULT_SIGN_IN_MESSAGE}</p>
            {issuer && <p className="muted">Identity provider: {issuer}</p>}
            <button type="button" className="primary" onClick={onSignIn}>
              Sign in with hosted identity
            </button>
          </>
        )}

        {state === 'consent' && (
          <>
            <p>{message || DEFAULT_CONSENT_MESSAGE}</p>
            {identityLabel && <p>Identity: {identityLabel}</p>}
            <div className="button-row">
              <button type="button" className="primary" onClick={onConsent}>
                {consentActionLabel ?? 'Continue to CronusFlow'}
              </button>
              <button type="button" onClick={onDenyConsent}>
                Cancel
              </button>
            </div>
          </>
        )}

        {state === 'signed-out' && (
          <>
            <p role="status">You are signed out.</p>
            {message && <p>{message}</p>}
            <button type="button" className="primary" onClick={onSignIn}>
              Sign in again
            </button>
          </>
        )}

        {state === 'expired' && (
          <>
            <p role="alert">{message || DEFAULT_EXPIRED_MESSAGE}</p>
            <button type="button" className="primary" onClick={onRetry ?? onSignIn}>
              Sign in again
            </button>
          </>
        )}

        {state === 'denied' && (
          <>
            <p role="alert">{message || DEFAULT_DENIED_MESSAGE}</p>
            <button type="button" onClick={onRetry ?? onSignIn}>
              Try another sign-in
            </button>
          </>
        )}

        {state === 'error' && (
          <>
            <p role="alert">{message || DEFAULT_ERROR_MESSAGE}</p>
            <button type="button" onClick={onRetry ?? onSignIn}>
              Retry sign-in
            </button>
          </>
        )}

        {state === 'consent' && onSignOut && (
          <button type="button" onClick={onSignOut}>
            Sign out
          </button>
        )}
      </section>
    </main>
  );
}
