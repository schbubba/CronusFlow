import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SupportConsentPage } from './SupportConsentPage';

const request = {
  grantId: 'sup_demo',
  accountLabel: 'Demo Account',
  organizationLabel: 'Demo Organization',
  scope: 'organization_read',
  reason: 'Investigate an export failure.',
  expiresAt: '2027-01-02T12:00:00Z',
};

describe('SupportConsentPage', () => {
  it('shows the pending request details and forwards approve and deny', async () => {
    const onApprove = vi.fn();
    const onDeny = vi.fn();
    render(<SupportConsentPage {...request} state="pending" onApprove={onApprove} onDeny={onDeny} />);

    expect(screen.getByText('sup_demo')).toBeInTheDocument();
    expect(screen.getByText('Demo Account')).toBeInTheDocument();
    expect(screen.getByText('Demo Organization')).toBeInTheDocument();
    expect(screen.getByText('organization_read')).toBeInTheDocument();
    expect(screen.getByText('Investigate an export failure.')).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent(
      'A platform operator requests temporary support access.',
    );

    await userEvent.click(screen.getByRole('button', { name: 'Approve support access' }));
    await userEvent.click(screen.getByRole('button', { name: 'Deny support access' }));
    expect(onApprove).toHaveBeenCalledTimes(1);
    expect(onDeny).toHaveBeenCalledTimes(1);
  });

  it.each([
    ['approved', 'Support access is approved for the stated time window.'],
    ['denied', 'Support access was denied.'],
    ['revoked', 'Support access was revoked.'],
    ['expired', 'This support access request has expired.'],
  ] as const)('shows the %s state without action controls', (state, message) => {
    render(<SupportConsentPage {...request} state={state} />);

    expect(screen.getByRole('status')).toHaveTextContent(message);
    expect(screen.queryByRole('button', { name: 'Approve support access' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Deny support access' })).not.toBeInTheDocument();
  });

  it('shows the error state as an alert without action controls', () => {
    render(<SupportConsentPage state="error" message="Request could not be found." />);

    expect(screen.getByRole('alert')).toHaveTextContent('Request could not be found.');
    expect(screen.queryByRole('button', { name: 'Approve support access' })).not.toBeInTheDocument();
  });

  it('uses the default error message when none is supplied', () => {
    render(<SupportConsentPage state="error" />);

    expect(screen.getByRole('alert')).toHaveTextContent(
      'The support access request could not be loaded. Try again.',
    );
  });
});
