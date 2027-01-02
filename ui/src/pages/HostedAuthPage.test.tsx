import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { HostedAuthPage } from './HostedAuthPage';

describe('HostedAuthPage', () => {
  it('prompts for hosted sign-in and reports the issuer', async () => {
    const onSignIn = vi.fn();
    render(
      <HostedAuthPage
        state="sign-in"
        issuer="https://idp.example/customers"
        onSignIn={onSignIn}
      />,
    );

    expect(screen.getByText(/Sign in with your organization identity provider/)).toBeInTheDocument();
    expect(screen.getByText('Identity provider: https://idp.example/customers')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Sign in with hosted identity' }));
    expect(onSignIn).toHaveBeenCalledTimes(1);
  });

  it('shows the consent prompt and forwards continue and cancel callbacks', async () => {
    const onConsent = vi.fn();
    const onDenyConsent = vi.fn();
    render(
      <HostedAuthPage
        state="consent"
        displayName="Ada Customer"
        onConsent={onConsent}
        onDenyConsent={onDenyConsent}
      />,
    );

    expect(screen.getByText('Identity: Ada Customer')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Continue to CronusFlow' }));
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onConsent).toHaveBeenCalledTimes(1);
    expect(onDenyConsent).toHaveBeenCalledTimes(1);
  });

  it('shows the signed-out state with a sign-in again action', async () => {
    const onSignIn = vi.fn();
    render(<HostedAuthPage state="signed-out" onSignIn={onSignIn} />);

    expect(screen.getByRole('status')).toHaveTextContent('You are signed out.');
    await userEvent.click(screen.getByRole('button', { name: 'Sign in again' }));
    expect(onSignIn).toHaveBeenCalledTimes(1);
  });

  it('shows the expired-session state and retries', async () => {
    const onRetry = vi.fn();
    render(<HostedAuthPage state="expired" onRetry={onRetry} />);

    expect(screen.getByRole('alert')).toHaveTextContent(
      'Your hosted session expired. Sign in again to continue.',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Sign in again' }));
    expect(onRetry).toHaveBeenCalledTimes(1);
  });

  it('shows denied and error states with their alerts', () => {
    const { rerender } = render(
      <HostedAuthPage state="denied" message="Your role is not allowed." />,
    );
    expect(screen.getByRole('alert')).toHaveTextContent('Your role is not allowed.');

    rerender(<HostedAuthPage state="error" message="Identity provider unavailable." />);
    expect(screen.getByRole('alert')).toHaveTextContent('Identity provider unavailable.');
  });

  it('shows the loading state as a status message', () => {
    render(<HostedAuthPage state="loading" />);

    expect(screen.getByRole('status')).toHaveTextContent('Signing you in…');
  });

  it('supports signing out from the consent view when a handler is supplied', async () => {
    const onSignOut = vi.fn();
    render(<HostedAuthPage state="consent" onSignOut={onSignOut} />);

    await userEvent.click(screen.getByRole('button', { name: 'Sign out' }));
    expect(onSignOut).toHaveBeenCalledTimes(1);
  });
});
