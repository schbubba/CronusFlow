import type {
  FormFields,
  RecurrenceEnd,
  RecurrenceFrequency,
} from './calendarEventFormModel';
import { WEEKDAY_TOKENS } from './calendarEventFormModel';

interface CalendarEventFormRecurrenceProps {
  fields: FormFields;
  busy: boolean;
  onFieldChange: <Key extends keyof FormFields>(
    key: Key,
    value: FormFields[Key],
  ) => void;
  onToggleRecurrenceDay: (token: string) => void;
}

export function CalendarEventFormRecurrence({
  fields,
  busy,
  onFieldChange,
  onToggleRecurrenceDay,
}: CalendarEventFormRecurrenceProps) {
  return (
    <fieldset className="calendar-recurrence">
      <legend>Recurrence</legend>
      <div className="calendar-form-row">
        <div className="field">
          <label htmlFor="calendar-event-recurrence">
            Repeat
          </label>
          <select
            id="calendar-event-recurrence"
            value={fields.recurrenceFrequency}
            disabled={busy}
            onChange={(changeEvent) =>
              onFieldChange(
                'recurrenceFrequency',
                changeEvent.target.value as RecurrenceFrequency,
              )
            }
          >
            <option value="NONE">Does not repeat</option>
            <option value="DAILY">Daily</option>
            <option value="WEEKLY">Weekly</option>
          </select>
        </div>
        {fields.recurrenceFrequency !== 'NONE' && (
          <div className="field">
            <label htmlFor="calendar-event-recurrence-interval">
              Every
            </label>
            <input
              id="calendar-event-recurrence-interval"
              type="number"
              min={1}
              max={52}
              step={1}
              value={fields.recurrenceInterval}
              disabled={busy}
              onChange={(changeEvent) =>
                onFieldChange(
                  'recurrenceInterval',
                  changeEvent.target.value,
                )
              }
            />
            <span className="small muted">
              {fields.recurrenceFrequency === 'DAILY'
                ? 'day(s)'
                : 'week(s)'}
            </span>
          </div>
        )}
      </div>
      {fields.recurrenceFrequency === 'WEEKLY' && (
        <div className="field">
          <span className="calendar-field-label">Repeat on</span>
          <div className="calendar-weekday-options">
            {WEEKDAY_TOKENS.map((token) => (
              <label key={token}>
                <input
                  type="checkbox"
                  checked={fields.recurrenceByDay.includes(token)}
                  disabled={busy}
                  onChange={() => onToggleRecurrenceDay(token)}
                />
                {token}
              </label>
            ))}
          </div>
        </div>
      )}
      {fields.recurrenceFrequency !== 'NONE' && (
        <>
          <div className="field">
            <label htmlFor="calendar-event-recurrence-end">
              End repeat
            </label>
            <select
              id="calendar-event-recurrence-end"
              value={fields.recurrenceEnd}
              disabled={busy}
              onChange={(changeEvent) =>
                onFieldChange(
                  'recurrenceEnd',
                  changeEvent.target.value as RecurrenceEnd,
                )
              }
            >
              <option value="never">Never</option>
              <option value="count">After a count</option>
              <option value="until">On a date</option>
            </select>
          </div>
          {fields.recurrenceEnd === 'count' && (
            <div className="field">
              <label htmlFor="calendar-event-recurrence-count">
                Occurrences
              </label>
              <input
                id="calendar-event-recurrence-count"
                type="number"
                min={1}
                max={500}
                step={1}
                value={fields.recurrenceCount}
                disabled={busy}
                onChange={(changeEvent) =>
                  onFieldChange(
                    'recurrenceCount',
                    changeEvent.target.value,
                  )
                }
              />
            </div>
          )}
          {fields.recurrenceEnd === 'until' && (
            <div className="field">
              <label htmlFor="calendar-event-recurrence-until">
                {fields.allDay
                  ? 'Until date'
                  : 'Until date and time (UTC)'}
              </label>
              <input
                id="calendar-event-recurrence-until"
                type={fields.allDay ? 'date' : 'datetime-local'}
                value={fields.recurrenceUntil}
                disabled={busy}
                onChange={(changeEvent) =>
                  onFieldChange(
                    'recurrenceUntil',
                    changeEvent.target.value,
                  )
                }
              />
            </div>
          )}
        </>
      )}
    </fieldset>
  );
}
