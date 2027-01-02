import { useEffect, useState } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { api, ApiError } from '../api/client';
import { HostedAuthPage, type HostedAuthState } from './HostedAuthPage';

type HostedPlane = 'customer' | 'operator';

type RouteState = {
  state: HostedAuthState;
  issuer?: string | null;
  displayName?: string | null;
  message?: string | null;
};

export type HostedAuthRouteProps = {
  forcedState?: HostedAuthState;
};

function safeReturnTo(value: string | null): string {
  if (!value || !value.startsWith('/') || value.startsWith('//')) {
    return '/';
  }
  return value;
}

function errorMessage(code: string | null): string | null {
  switch (code) {
    case 'access_denied':
      return 'Hosted sign-in was denied.';
    case 'mfa_required':
      return 'A current multi-factor sign-in is required.';
    case 'rate_limited':
      return 'Too many hosted sign-in attempts. Try again later.';
    case 'idp_unavailable':
      return 'The identity provider is unavailable. Try again later.';
    case 'callback_origin_denied':
      return 'The hosted sign-in callback origin was not accepted.';
    case 'hosted_auth_disabled':
      return 'Hosted sign-in is not enabled on this host.';
    default:
      return null;
  }
}

function readPlane(value: string | null): HostedPlane {
  return value === 'operator' ? 'operator' : 'customer';
}

function readQueryState(value: string | null): HostedAuthState | null {
  switch (value) {
    case 'consent':
    case 'signed-out':
    case 'expired':
    case 'denied':
    case 'error':
      return value;
    default:
      return null;
  }
}

export function HostedAuthRoute({ forcedState }: HostedAuthRouteProps) {
  const location = useLocation();
  const navigate = useNavigate();
  const query = new URLSearchParams(location.search);
  const plane = readPlane(query.get('plane'));
  const queryState = forcedState ?? readQueryState(query.get('state'));
  const queryCode = query.get('code');
  const queryReturnTo = query.get('returnTo');
  const storageKey = `cronusflow.hosted.returnTo.${plane}`;
  const forcedFallback =
    forcedState && !location.pathname.startsWith('/hosted-auth')
      ? `${location.pathname}${location.search}`
      : '/';
  const returnTo = safeReturnTo(
    queryReturnTo ??
      (typeof window !== 'undefined' && window.sessionStorage
        ? window.sessionStorage.getItem(storageKey)
        : null) ??
      forcedFallback,
  );
  const supportContinuation = returnTo.startsWith('/support-consent/');
  const terminalConsentMessage =
    'Hosted business routes are not enabled on this host. Your hosted session is active; sign out to end it.';
  const [view, setView] = useState<RouteState>({ state: 'loading' });

  useEffect(() => {
    let active = true;
    const load = async () => {
      let configIssuer: string | null = null;
      let configError: string | null = null;
      try {
        const config = await api.hostedConfig();
        configIssuer =
          plane === 'operator' ? config.operatorPlane.issuer : config.customer.issuer;
      } catch (error) {
        if (error instanceof ApiError && (error.status === 401 || error.status === 404)) {
          configError = 'Hosted sign-in is not enabled on this host.';
        } else {
          configError = 'Hosted sign-in configuration could not be loaded.';
        }
      }

      if (!active) {
        return;
      }

      if (queryState === 'error' || queryState === 'denied' || queryState === 'expired') {
        setView({
          state: queryState,
          issuer: configIssuer,
          message: errorMessage(queryCode),
        });
        return;
      }

      if (configError) {
        setView({ state: 'error', message: configError });
        return;
      }

      if (queryState === 'signed-out') {
        setView({ state: 'signed-out', issuer: configIssuer });
        return;
      }

      try {
        const me = await api.hostedMe(plane);
        if (!active) {
          return;
        }
        setView({
          state: 'consent',
          issuer: me.hostedIdentity?.issuer ?? configIssuer,
          displayName: me.displayName,
          message: supportContinuation ? undefined : terminalConsentMessage,
        });
      } catch (error) {
        if (!active) {
          return;
        }
        if (error instanceof ApiError && error.code === 'hosted_session_expired') {
          setView({ state: 'expired', issuer: configIssuer });
          return;
        }
        if (
          error instanceof ApiError &&
          (error.status === 401 || error.code === 'hosted_auth_required')
        ) {
          setView({ state: 'sign-in', issuer: configIssuer });
          return;
        }
        setView({
          state: 'error',
          issuer: configIssuer,
          message: error instanceof Error ? error.message : null,
        });
      }
    };
    void load();
    return () => {
      active = false;
    };
  }, [plane, queryCode, queryState, supportContinuation]);

  const beginSignIn = () => {
    if (typeof window !== 'undefined' && window.sessionStorage) {
      window.sessionStorage.setItem(storageKey, returnTo);
    }
    window.location.assign(`/api/auth/hosted/${plane}/login`);
  };

  const clearAndSignOut = async () => {
    try {
      await api.hostedLogout(plane);
    } catch (error) {
      const alreadySignedOut =
        error instanceof ApiError &&
        (error.status === 401 ||
          error.code === 'hosted_session_expired' ||
          error.code === 'hosted_auth_required');
      if (!alreadySignedOut) {
        setView((current) => ({
          ...current,
          state: 'consent',
          message:
            error instanceof Error && error.message
              ? `Sign out failed: ${error.message}`
              : 'Sign out failed. Try again.',
        }));
        return;
      }
    }
    if (typeof window !== 'undefined' && window.sessionStorage) {
      window.sessionStorage.removeItem(storageKey);
    }
    setView({ state: 'signed-out', issuer: view.issuer });
  };

  const continueFromConsent = () => {
    if (supportContinuation) {
      if (typeof window !== 'undefined' && window.sessionStorage) {
        window.sessionStorage.removeItem(storageKey);
      }
      navigate(returnTo);
      return;
    }

    setView((current) => ({
      ...current,
      state: 'consent',
      message: terminalConsentMessage,
    }));
  };

  return (
    <HostedAuthPage
      state={view.state}
      issuer={view.issuer}
      displayName={view.displayName}
      message={view.message}
      onSignIn={beginSignIn}
      onRetry={beginSignIn}
      onConsent={continueFromConsent}
      consentActionLabel={
        supportContinuation ? 'Continue to support consent' : 'Acknowledge session'
      }
      onDenyConsent={() => void clearAndSignOut()}
      onSignOut={() => void clearAndSignOut()}
    />
  );
}
