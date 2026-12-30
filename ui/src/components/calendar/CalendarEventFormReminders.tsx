import type { FormFields } from './calendarEventFormModel';
import { MAX_REMINDERS } from './calendarEventFormModel';

interface CalendarEventFormRemindersProps {
  fields: FormFields;
  busy: boolean;
  onUpdateReminder: (index: number, value: string) => void;
  onAddReminder: () => void;
  onRemoveReminder: (index: number) => void;
}

export function CalendarEventFormReminders({
  fields,
  busy,
  onUpdateReminder,
  onAddReminder,
  onRemoveReminder,
}: CalendarEventFormRemindersProps) {
  return (
    <fieldset className="calendar-reminders">
      <legend>Reminders</legend>
      <p className="small muted">
        Reminders are stored with the event and shown in calendar
        apps. This app does not send reminder notifications.
      </p>
      {fields.reminders.length === 0 && (
        <p className="small muted">No reminders.</p>
      )}
      {fields.reminders.map((reminder, index) => (
        <div className="calendar-reminder-row" key={index}>
          <div className="field">
            <label htmlFor={`calendar-event-reminder-${index}`}>
              Minutes before start (reminder {index + 1})
            </label>
            <input
              id={`calendar-event-reminder-${index}`}
              type="number"
              min={0}
              step={1}
              value={reminder}
              disabled={busy}
              onChange={(changeEvent) =>
                onUpdateReminder(index, changeEvent.target.value)
              }
            />
          </div>
          <button
            type="button"
            disabled={busy}
            onClick={() => onRemoveReminder(index)}
          >
            Remove reminder {index + 1}
          </button>
        </div>
      ))}
      <button
        type="button"
        disabled={busy || fields.reminders.length >= MAX_REMINDERS}
        onClick={onAddReminder}
      >
        Add reminder
      </button>
    </fieldset>
  );
}
