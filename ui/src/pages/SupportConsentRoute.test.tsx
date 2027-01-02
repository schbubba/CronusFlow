import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { api, ApiError } from '../api/client';
import { SupportConsentRoute } from './SupportConsentRoute';

const pending = {
  grantId: 'sup_demo',
  accountId: 'acc_demo',
  accountLabel: 'Demo Account',
  organizationId: 'org_demo',
  organizationLabel: 'Demo Organization',
  scope: 'organization_read',
  reason: 'Investigate an export failure.',
  state: 'pending',
  expiresAt: '2027-01-02T12:00:00Z',
};

function renderConsent(entry = '/support-consent/sup_demo') {
  return render(
    <MemoryRouter initialEntries={[entry]}>
      <Routes>
        <Route
          path="/support-consent/:grantId"
          element={<SupportConsentRoute grantId="sup_demo" />}
        />
        <Route path="/hosted-auth" element={<div>Hosted auth destination</div>} />
      </Routes>
    </MemoryRouter>,
  );
}

describe('SupportConsentRoute', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('loads the request and approves it', async () => {
    vi.spyOn(api, 'hostedSupportConsent').mockResolvedValue(pending);
    const decide = vi.spyOn(api, 'decideHostedSupportConsent').mockResolvedValue({
      ...pending,
      state: 'approved',
    });

    renderConsent();

    expect(await screen.findByText('Demo Account')).toBeInTheDocument();
    expect(screen.getByText('Investigate an export failure.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Approve support access' }));
    expect(decide).toHaveBeenCalledWith('sup_demo', true);
    expect(await screen.findByRole('status')).toHaveTextContent(
      'Support access is approved for the stated time window.',
    );
  });

  it('denies the request and keeps an action error visible', async () => {
    vi.spyOn(api, 'hostedSupportConsent').mockResolvedValue(pending);
    vi.spyOn(api, 'decideHostedSupportConsent').mockRejectedValue(
      new ApiError('The support access decision could not be saved.', 409),
    );

    renderConsent();

    expect(await screen.findByText('Demo Account')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Deny support access' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The support access decision could not be saved.',
    );
    expect(screen.getByText('Demo Account')).toBeInTheDocument();
  });

  it('redirects an unauthenticated owner to hosted auth', async () => {
    vi.spyOn(api, 'hostedSupportConsent').mockRejectedValue(
      new ApiError(
        'A hosted customer session is required.',
        401,
        [],
        [],
        null,
        [],
        'hosted_auth_required',
      ),
    );

    renderConsent();

    expect(
      await screen.findByText(/Sign in with your organization identity provider/),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Sign in with hosted identity' }));
    expect(screen.getByText('Hosted auth destination')).toBeInTheDocument();
  });

  it('shows forbidden and not-found problems as errors', async () => {
    vi.spyOn(api, 'hostedSupportConsent').mockRejectedValue(
      new ApiError(
        'Only an active account owner can review support access requests.',
        403,
      ),
    );
    const first = renderConsent();
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Only an active account owner can review support access requests.',
    );
    expect(screen.queryByRole('button', { name: 'Approve support access' })).not.toBeInTheDocument();
    first.unmount();

    vi.restoreAllMocks();
    vi.spyOn(api, 'hostedSupportConsent').mockRejectedValue(
      new ApiError('The support access request was not found.', 404),
    );
    renderConsent();
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The support access request was not found.',
    );
  });
});
