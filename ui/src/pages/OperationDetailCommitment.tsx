import { useEffect, useState } from 'react';
import { operationsApi, type Commitment } from '../api/operationsApi';
import { ErrorNotice, LoadingState } from '../components/shared/Feedback';
import { useDeepLinkFocus } from '../lib/deepLinkFocus';
import { formatDateTime } from '../components/operations/shared';

interface UseOperationCommitmentOptions {
  operationId: string;
  selectedCommitmentId: string;
  canRead: boolean;
  ready: boolean;
}

export function useOperationCommitment({
  operationId,
  selectedCommitmentId,
  canRead,
  ready,
}: UseOperationCommitmentOptions) {
  const [commitment, setCommitment] = useState<Commitment | null>(null);
  const [commitmentError, setCommitmentError] = useState<string | null>(null);

  useEffect(() => {
    if (!selectedCommitmentId || !canRead) {
      setCommitment(null);
      setCommitmentError(null);
      return;
    }
    let active = true;
    setCommitment(null);
    setCommitmentError(null);
    operationsApi
      .operationCommitment(operationId, selectedCommitmentId)
      .then((result) => {
        if (active) {
          setCommitment(result);
        }
      })
      .catch(() => {
        if (active) {
          setCommitmentError('This commitment was not found on the operation.');
        }
      });
    return () => {
      active = false;
    };
  }, [canRead, operationId, selectedCommitmentId]);

  useDeepLinkFocus(
    selectedCommitmentId ? `commitment-${selectedCommitmentId}` : null,
    ready && (commitment !== null || commitmentError !== null),
  );

  return { commitment, commitmentError };
}

interface OperationDetailCommitmentSectionProps {
  selectedCommitmentId: string;
  commitment: Commitment | null;
  commitmentError: string | null;
}

export function OperationDetailCommitmentSection({
  selectedCommitmentId,
  commitment,
  commitmentError,
}: OperationDetailCommitmentSectionProps) {
  return (
    <section
      className="card"
      id={`commitment-${selectedCommitmentId}`}
      tabIndex={commitment || commitmentError ? -1 : undefined}
      aria-current={commitment || commitmentError ? 'true' : undefined}
      aria-label="Commitment"
    >
      <h2>Commitment</h2>
      {commitmentError && <ErrorNotice message={commitmentError} />}
      {!commitmentError && !commitment && (
        <LoadingState label="Loading commitment…" />
      )}
      {commitment && (
        <p>
          <strong>{commitment.title || commitment.kind}</strong> ·{' '}
          <span className="badge">{commitment.state}</span> · due{' '}
          {formatDateTime(commitment.effectiveDueAt ?? commitment.dueAt)}
        </p>
      )}
    </section>
  );
}
