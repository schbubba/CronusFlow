import type { PlatformCalendarEvent } from '../../api/calendarApi';
import type { CancelTarget } from './calendarEventFormModel';

interface CalendarEventFormCancelConfirmProps {
  confirmCancel: CancelTarget | null;
  event: PlatformCalendarEvent | null;
  cancelling: boolean;
  onKeep: () => void;
  onConfirm: () => void;
}

export function CalendarEventFormCancelConfirm({
  confirmCancel,
  event,
  cancelling,
  onKeep,
  onConfirm,
}: CalendarEventFormCancelConfirmProps) {
  if (!confirmCancel) {
    return null;
  }
  return (
    <div
      className="calendar-cancel-confirm"
      role="group"
      aria-labelledby="calendar-cancel-confirm-title"
    >
      <h3 id="calendar-cancel-confirm-title">
        {confirmCancel === 'occurrence'
          ? 'Cancel this occurrence?'
          : event?.recurrence
            ? 'Cancel the whole series?'
            : 'Cancel this event?'}
      </h3>
      <p>
        {confirmCancel === 'occurrence'
          ? 'Only this occurrence is cancelled. The other occurrences stay.'
          : event?.recurrence
            ? 'All occurrences in this series are cancelled. To cancel one occurrence, choose This occurrence only. External calendar subscribers see the cancellation on their next sync.'
            : 'The event is marked cancelled and removed from the calendar. External calendar subscribers see the cancellation on their next sync.'}
      </p>
      <div className="actions">
        <button
          type="button"
          disabled={cancelling}
          onClick={onKeep}
        >
          Keep event
        </button>
        <button
          type="button"
          className="danger"
          disabled={cancelling}
          onClick={onConfirm}
        >
          {cancelling ? 'Cancelling…' : 'Yes, cancel'}
        </button>
      </div>
    </div>
  );
}
