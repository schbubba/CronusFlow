import { ErrorNotice, LoadingState, type ErrorState } from '../../components/shared/Feedback';

interface CalendarPageStatusProps {
  error: ErrorState | null;
  busy: boolean;
  hasData: boolean;
  onRetry: () => void;
}

export function CalendarPageStatus({
  error,
  busy,
  hasData,
  onRetry,
}: CalendarPageStatusProps) {
  return (
    <>
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load calendars"
          onRetry={onRetry}
        />
      )}
      {busy && !hasData && (
        <LoadingState label="Loading calendars…" />
      )}
    </>
  );
}
