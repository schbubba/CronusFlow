import type { CancelTarget } from './calendarEventFormModel';

interface CalendarEventFormActionsProps {
  mode: 'create' | 'edit';
  hasEvent: boolean;
  busy: boolean;
  submitting: boolean;
  occurrenceMode: boolean;
  cancelButtonLabel: string;
  confirmCancel: CancelTarget | null;
  onRequestCancel: () => void;
  onClose: () => void;
}

export function CalendarEventFormActions({
  mode,
  hasEvent,
  busy,
  submitting,
  occurrenceMode,
  cancelButtonLabel,
  confirmCancel,
  onRequestCancel,
  onClose,
}: CalendarEventFormActionsProps) {
  return (
    <div className="actions dialog-actions calendar-form-actions">
      {mode === 'edit' && hasEvent && (
        <button
          type="button"
          className="danger calendar-cancel-event"
          disabled={busy || confirmCancel !== null}
          onClick={onRequestCancel}
        >
          {cancelButtonLabel}
        </button>
      )}
      <span className="calendar-form-spacer" />
      <button
        type="button"
        disabled={busy}
        onClick={onClose}
      >
        Cancel
      </button>
      <button
        type="submit"
        className="primary"
        disabled={busy || confirmCancel !== null}
        aria-busy={submitting || undefined}
      >
        {submitting
          ? 'Saving…'
          : mode === 'create'
            ? 'Create event'
            : occurrenceMode
              ? 'Save occurrence'
              : 'Save event'}
      </button>
    </div>
  );
}
