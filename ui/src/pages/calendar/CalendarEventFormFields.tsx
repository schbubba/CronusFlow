import type { PlatformCalendar } from '../../api/calendarApi';
import type { FormFields } from './calendarEventFormModel';

interface CalendarEventFormFieldsProps {
  mode: 'create' | 'edit';
  fields: FormFields;
  activeCalendars: PlatformCalendar[];
  selectedCalendar: PlatformCalendar | undefined;
  displayTimeZone: string;
  busy: boolean;
  showSeriesFields: boolean;
  onFieldChange: <Key extends keyof FormFields>(
    key: Key,
    value: FormFields[Key],
  ) => void;
  onCalendarChange: (calendarId: string) => void;
  onToggleAllDay: (checked: boolean) => void;
}

export function CalendarEventFormFields({
  mode,
  fields,
  activeCalendars,
  selectedCalendar,
  displayTimeZone,
  busy,
  showSeriesFields,
  onFieldChange,
  onCalendarChange,
  onToggleAllDay,
}: CalendarEventFormFieldsProps) {
  return (
    <>
      {mode === 'create' && (
        <div className="field">
          <label htmlFor="calendar-event-calendar">Calendar</label>
          <select
            id="calendar-event-calendar"
            value={fields.calendarId}
            disabled={busy}
            onChange={(changeEvent) => onCalendarChange(changeEvent.target.value)}
            required
          >
            {activeCalendars.length === 0 && (
              <option value="">No active calendars</option>
            )}
            {activeCalendars.map((calendar) => (
              <option
                key={calendar.calendarId}
                value={calendar.calendarId}
              >
                {calendar.name}
                {calendar.scope === 'personal'
                  ? ' (personal)'
                  : calendar.projectId
                    ? ' (project)'
                    : ' (organization)'}
              </option>
            ))}
          </select>
        </div>
      )}
      <div className="field">
        <label htmlFor="calendar-event-title">Title</label>
        <input
          id="calendar-event-title"
          value={fields.title}
          disabled={busy}
          maxLength={200}
          onChange={(changeEvent) =>
            onFieldChange('title', changeEvent.target.value)
          }
          required
        />
      </div>
      <div className="field">
        <label htmlFor="calendar-event-description">Description</label>
        <textarea
          id="calendar-event-description"
          rows={3}
          value={fields.description}
          disabled={busy}
          onChange={(changeEvent) =>
            onFieldChange('description', changeEvent.target.value)
          }
        />
      </div>
      <div className="field">
        <label htmlFor="calendar-event-location">Location</label>
        <input
          id="calendar-event-location"
          value={fields.location}
          disabled={busy}
          maxLength={300}
          onChange={(changeEvent) =>
            onFieldChange('location', changeEvent.target.value)
          }
        />
      </div>
      <div className="field">
        <label htmlFor="calendar-event-meeting-url">Meeting URL</label>
        <input
          id="calendar-event-meeting-url"
          type="text"
          inputMode="url"
          value={fields.meetingUrl}
          disabled={busy}
          placeholder="https://"
          onChange={(changeEvent) =>
            onFieldChange('meetingUrl', changeEvent.target.value)
          }
        />
      </div>
      {showSeriesFields && (
        <div className="field">
          <label htmlFor="calendar-event-time-zone">
            Event time zone (IANA)
          </label>
          <input
            id="calendar-event-time-zone"
            value={fields.timeZone}
            disabled={busy}
            list="calendar-time-zone-options"
            onChange={(changeEvent) =>
              onFieldChange('timeZone', changeEvent.target.value)
            }
            required
          />
          <datalist id="calendar-time-zone-options">
            <option value={displayTimeZone} />
            {selectedCalendar && (
              <option value={selectedCalendar.timeZone} />
            )}
            <option value="UTC" />
          </datalist>
        </div>
      )}
      {showSeriesFields && (
        <div className="field inline">
          <label>
            <input
              type="checkbox"
              checked={fields.allDay}
              disabled={busy}
              onChange={(changeEvent) =>
                onToggleAllDay(changeEvent.target.checked)
              }
            />
            All day
          </label>
        </div>
      )}
      {fields.allDay ? (
        <div className="calendar-form-row">
          <div className="field">
            <label htmlFor="calendar-event-start-date">Start date</label>
            <input
              id="calendar-event-start-date"
              type="date"
              value={fields.startDate}
              disabled={busy}
              onChange={(changeEvent) =>
                onFieldChange('startDate', changeEvent.target.value)
              }
              required
            />
          </div>
          <div className="field">
            <label htmlFor="calendar-event-end-date">
              End date (exclusive)
            </label>
            <input
              id="calendar-event-end-date"
              type="date"
              value={fields.endDateExclusive}
              disabled={busy}
              onChange={(changeEvent) =>
                onFieldChange('endDateExclusive', changeEvent.target.value)
              }
              aria-describedby="calendar-event-end-date-help"
              required
            />
            <p id="calendar-event-end-date-help" className="small muted">
              The end date is not included. For one day, use the next
              date.
            </p>
          </div>
        </div>
      ) : (
        <div className="calendar-form-row">
          <div className="field">
            <label htmlFor="calendar-event-start">Start</label>
            <input
              id="calendar-event-start"
              type="datetime-local"
              value={fields.startInput}
              disabled={busy}
              onChange={(changeEvent) =>
                onFieldChange('startInput', changeEvent.target.value)
              }
              required
            />
          </div>
          <div className="field">
            <label htmlFor="calendar-event-end">End</label>
            <input
              id="calendar-event-end"
              type="datetime-local"
              value={fields.endInput}
              disabled={busy}
              onChange={(changeEvent) =>
                onFieldChange('endInput', changeEvent.target.value)
              }
              required
            />
          </div>
          <p className="small muted calendar-form-time-zone">
            Start and end are entered in {fields.timeZone}.
          </p>
        </div>
      )}
      {showSeriesFields && (
        <div className="calendar-form-row">
          <div className="field">
            <label htmlFor="calendar-event-visibility">Visibility</label>
            <select
              id="calendar-event-visibility"
              value={fields.visibility}
              disabled={busy}
              onChange={(changeEvent) =>
                onFieldChange('visibility', changeEvent.target.value)
              }
              aria-describedby="calendar-event-visibility-help"
            >
              <option value="default">Default (calendar readers)</option>
              <option value="private">Private (other readers see Busy)</option>
            </select>
            <p
              id="calendar-event-visibility-help"
              className="small muted"
            >
              Private events show only a Busy block to other readers.
            </p>
          </div>
          <div className="field">
            <label htmlFor="calendar-event-status">Status</label>
            <select
              id="calendar-event-status"
              value={fields.status}
              disabled={busy}
              onChange={(changeEvent) =>
                onFieldChange('status', changeEvent.target.value)
              }
            >
              <option value="confirmed">Confirmed</option>
              <option value="tentative">Tentative</option>
            </select>
          </div>
        </div>
      )}
    </>
  );
}
