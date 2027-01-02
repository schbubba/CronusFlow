import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { api, ApiError, type HostedSupportConsent } from '../api/client';
import { LoadingState } from '../components/shared/Feedback';
import { HostedAuthPage } from './HostedAuthPage';
import {
  SupportConsentPage,
  type SupportConsentState,
} from './SupportConsentPage';

type RouteView =
  | { kind: 'loading' }
  | { kind: 'auth'; state: 'sign-in' | 'expired' }
  | { kind: 'error'; message: string }
  | { kind: 'consent'; data: HostedSupportConsent; error?: string | null };

function consentState(value: string): SupportConsentState {
  switch (value) {
    case 'pending':
    case 'approved':
    case 'denied':
    case 'revoked':
    case 'expired':
      return value;
    default:
      return 'error';
  }
}

function supportReturnTo(grantId: string): string {
  return `/support-consent/${encodeURIComponent(grantId)}`;
}

export function SupportConsentRoute({ grantId }: { grantId: string }) {
  const navigate = useNavigate();
  const [view, setView] = useState<RouteView>({ kind: 'loading' });

  useEffect(() => {
    let active = true;
    api
      .hostedSupportConsent(grantId)
      .then((data) => {
        if (active) {
          setView({ kind: 'consent', data });
        }
      })
      .catch((error: unknown) => {
        if (!active) {
          return;
        }
        if (error instanceof ApiError && error.status === 401) {
          setView({
            kind: 'auth',
            state: error.code === 'hosted_session_expired' ? 'expired' : 'sign-in',
          });
          return;
        }
        if (error instanceof ApiError && error.status === 403) {
          setView({
            kind: 'error',
            message:
              error.message ||
              'Only an active account owner can review this support access request.',
          });
          return;
        }
        if (error instanceof ApiError && error.status === 404) {
          setView({
            kind: 'error',
            message: 'The support access request was not found.',
          });
          return;
        }
        setView({
          kind: 'error',
          message: 'The support access request could not be loaded. Try again.',
        });
      });
    return () => {
      active = false;
    };
  }, [grantId]);

  if (view.kind === 'loading') {
    return (
      <main className="connect error-shell">
        <LoadingState label="Loading the support access request…" />
      </main>
    );
  }

  if (view.kind === 'error') {
    return <SupportConsentPage state="error" message={view.message} />;
  }

  if (view.kind === 'auth') {
    return (
      <HostedAuthPage
        state={view.state}
        onSignIn={() =>
          navigate(
            `/hosted-auth?plane=customer&returnTo=${encodeURIComponent(
              supportReturnTo(grantId),
            )}`,
          )
        }
        onRetry={() =>
          navigate(
            `/hosted-auth?plane=customer&returnTo=${encodeURIComponent(
              supportReturnTo(grantId),
            )}`,
          )
        }
      />
    );
  }

  const data = view.data;
  const decide = async (approve: boolean) => {
    try {
      const updated = await api.decideHostedSupportConsent(grantId, approve);
      setView({ kind: 'consent', data: updated });
    } catch (error) {
      setView({
        kind: 'consent',
        data,
        error:
          error instanceof Error
            ? error.message
            : 'The support access decision could not be saved.',
      });
    }
  };

  const state = view.error ? 'error' : consentState(data.state);
  return (
    <SupportConsentPage
      state={state}
      grantId={data.grantId}
      accountLabel={data.accountLabel}
      organizationLabel={data.organizationLabel}
      scope={data.scope}
      reason={data.reason}
      expiresAt={data.expiresAt}
      message={view.error}
      onApprove={() => void decide(true)}
      onDeny={() => void decide(false)}
    />
  );
}
