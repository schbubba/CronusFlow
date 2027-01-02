import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { api, ApiError } from '../api/client';
import { HostedAuthRoute } from './HostedAuthRoute';

const config = {
  enabled: true,
  customer: { issuer: 'https://idp.example/customers', authority: 'https://idp.example/customers' },
  operatorPlane: {
    issuer: 'https://idp.example/operators',
    authority: 'https://idp.example/operators',
  },
};

function renderRoute(entry: string) {
  return render(
    <MemoryRouter initialEntries={[entry]}>
      <Routes>
        <Route path="/hosted-auth" element={<HostedAuthRoute />} />
        <Route path="/projects" element={<div>Projects destination</div>} />
        <Route path="/support-consent/:grantId" element={<div>Support consent destination</div>} />
      </Routes>
    </MemoryRouter>,
  );
}

describe('HostedAuthRoute', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    window.sessionStorage.clear();
  });

  it('shows sign-in when hosted session is required', async () => {
    vi.spyOn(api, 'hostedConfig').mockResolvedValue(config);
    vi.spyOn(api, 'hostedMe').mockRejectedValue(
      new ApiError(
        'Hosted sign-in is required.',
        401,
        [],
        [],
        null,
        [],
        'hosted_auth_required',
      ),
    );

    renderRoute('/hosted-auth?plane=customer');

    expect(
      await screen.findByText(/Sign in with your organization identity provider/),
    ).toBeInTheDocument();
    expect(
      screen.getByText('Identity provider: https://idp.example/customers'),
    ).toBeInTheDocument();
  });

  it('keeps general consent terminal and continues to support consent', async () => {
    vi.spyOn(api, 'hostedConfig').mockResolvedValue(config);
    vi.spyOn(api, 'hostedMe').mockResolvedValue({
      mode: 'Network',
      actor: 'owner@example.com',
      scopes: [],
      kind: 'session',
      userId: 'user_demo',
      displayName: 'Ada Customer',
      hostedIdentity: {
        issuer: 'https://idp.example/customers',
        subject: 'customer-1',
        email: 'owner@example.com',
        emailVerified: true,
        mfaVerified: true,
        sessionMfaVerified: true,
      },
    });
    vi.spyOn(api, 'hostedLogout').mockResolvedValue(undefined);

    const first = renderRoute('/hosted-auth?plane=customer&returnTo=%2Fprojects');

    expect(await screen.findByText('Identity: Ada Customer')).toBeInTheDocument();
    expect(
      await screen.findByText(/Hosted business routes are not enabled on this host/),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Acknowledge session' }));
    expect(
      screen.getByText(/Hosted business routes are not enabled on this host/),
    ).toBeInTheDocument();
    expect(screen.queryByText('Projects destination')).not.toBeInTheDocument();
    first.unmount();

    renderRoute(
      '/hosted-auth?plane=customer&returnTo=%2Fsupport-consent%2Fsup_demo',
    );
    expect(await screen.findByText('Identity: Ada Customer')).toBeInTheDocument();
    await userEvent.click(
      screen.getByRole('button', { name: 'Continue to support consent' }),
    );
    expect(screen.getByText('Support consent destination')).toBeInTheDocument();
  });

  it('signs out, reports failed sign-out, and preserves the forced deep-link returnTo', async () => {
    vi.spyOn(api, 'hostedConfig').mockResolvedValue(config);
    vi.spyOn(api, 'hostedMe').mockResolvedValue({
      mode: 'Network',
      actor: 'owner@example.com',
      scopes: [],
      kind: 'session',
      userId: 'user_demo',
      displayName: 'Ada Customer',
    });
    const logout = vi.spyOn(api, 'hostedLogout').mockResolvedValue(undefined);
    const first = renderRoute('/hosted-auth?plane=operator');
    expect(await screen.findByText('Identity: Ada Customer')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Sign out' }));
    expect(logout).toHaveBeenCalledWith('operator');
    expect(await screen.findByRole('status')).toHaveTextContent('You are signed out.');
    first.unmount();

    vi.restoreAllMocks();
    window.sessionStorage.clear();
    vi.spyOn(api, 'hostedConfig').mockResolvedValue(config);
    vi.spyOn(api, 'hostedMe').mockResolvedValue({
      mode: 'Network',
      actor: 'owner@example.com',
      scopes: [],
      kind: 'session',
      userId: 'user_demo',
      displayName: 'Ada Customer',
    });
    vi.spyOn(api, 'hostedLogout').mockRejectedValue(
      new ApiError('A valid hosted CSRF token is required.', 403),
    );
    const second = renderRoute('/hosted-auth?plane=customer');
    expect(await screen.findByText('Identity: Ada Customer')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Sign out' }));
    expect(
      await screen.findByText(/Sign out failed: A valid hosted CSRF token is required/),
    ).toBeInTheDocument();
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
    second.unmount();

    vi.restoreAllMocks();
    window.sessionStorage.clear();
    vi.spyOn(api, 'hostedConfig').mockResolvedValue(config);
    vi.spyOn(api, 'hostedMe').mockRejectedValue(
      new ApiError('Hosted sign-in is required.', 401, [], [], null, [], 'hosted_auth_required'),
    );
    const assign = vi.fn();
    const originalLocation = window.location;
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: { ...originalLocation, assign },
    });
    try {
      render(
        <MemoryRouter initialEntries={['/projects?tab=active']}>
          <Routes>
            <Route path="*" element={<HostedAuthRoute forcedState="sign-in" />} />
          </Routes>
        </MemoryRouter>,
      );
      await userEvent.click(
        await screen.findByRole('button', { name: 'Sign in with hosted identity' }),
      );
      expect(assign).toHaveBeenCalledWith('/api/auth/hosted/customer/login');
      expect(window.sessionStorage.getItem('cronusflow.hosted.returnTo.customer')).toBe(
        '/projects?tab=active',
      );
    } finally {
      Object.defineProperty(window, 'location', { configurable: true, value: originalLocation });
    }
  });

  it('maps hosted session expiry and configuration errors to the right states', async () => {
    vi.spyOn(api, 'hostedConfig').mockResolvedValue(config);
    vi.spyOn(api, 'hostedMe').mockRejectedValue(
      new ApiError(
        'The hosted session expired.',
        401,
        [],
        [],
        null,
        [],
        'hosted_session_expired',
      ),
    );
    const first = renderRoute('/hosted-auth?plane=customer');
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Your hosted session expired. Sign in again to continue.',
    );
    first.unmount();

    vi.restoreAllMocks();
    vi.spyOn(api, 'hostedConfig').mockRejectedValue(
      new ApiError('Not found.', 404),
    );
    renderRoute('/hosted-auth?plane=customer');
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Hosted sign-in is not enabled on this host.',
    );
  });

  it('maps callback error codes to denial and outage messages', async () => {
    vi.spyOn(api, 'hostedConfig').mockResolvedValue(config);
    vi.spyOn(api, 'hostedMe').mockResolvedValue({
      mode: 'Network',
      actor: 'owner@example.com',
      scopes: [],
      kind: 'session',
      userId: 'user_demo',
      displayName: 'Ada Customer',
    });

    const first = renderRoute('/hosted-auth?plane=customer&state=denied&code=mfa_required');
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'A current multi-factor sign-in is required.',
    );
    first.unmount();

    renderRoute('/hosted-auth?plane=operator&state=error&code=idp_unavailable');
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The identity provider is unavailable. Try again later.',
    );
  });
});
