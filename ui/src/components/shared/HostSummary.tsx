import { BusyButton, LoadingState } from './Feedback';
import { useHostStatus } from '../../hooks/useHostStatus';
import { displayProductName } from '../../lib/connect';

export function HostSummary() {
  const { info, readinessLabel, infoError, busy, retry } = useHostStatus();

  if (!info && busy) {
    return <LoadingState label="Checking the host…" />;
  }

  if (infoError) {
    return (
      <div className="host-summary">
        <p className="muted small" role="status">
          {infoError.message}
        </p>
        <BusyButton busy={busy} busyLabel="Checking…" onClick={retry}>
          Try again
        </BusyButton>
      </div>
    );
  }

  if (!info) {
    return null;
  }

  return (
    <section className="host-summary" aria-label="Host">
      <dl className="facts">
        <dt>Host</dt>
        <dd>
          {displayProductName(info.product)} {info.version} · {info.securityMode} access
        </dd>
        <dt>Readiness</dt>
        <dd>{readinessLabel}</dd>
      </dl>
    </section>
  );
}
