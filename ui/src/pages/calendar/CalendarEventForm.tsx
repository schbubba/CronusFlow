import {
  useId,
  useRef,
  useState,
  type FormEvent,
} from 'react';
import {
  calendarApi,
  type PlatformCalendar,
  type PlatformCalendarEntry,
  type PlatformCalendarEvent,
} from '../../api/calendarApi';
import {
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../../components/shared/Feedback';
import { addDaysKey } from '../../lib/calendarDates';
import { CalendarEventFormActions } from './CalendarEventFormActions';
import { CalendarEventFormCancelConfirm } from './CalendarEventFormCancelConfirm';
import { CalendarEventFormFields } from './CalendarEventFormFields';
import { CalendarEventFormRecurrence } from './CalendarEventFormRecurrence';
import { CalendarEventFormReminders } from './CalendarEventFormReminders';
import {
  useCalendarEventDialogFocus,
  useCalendarEventLoader,
} from './calendarEventFormHooks';
import {
  MAX_REMINDERS,
  createPayload,
  fieldsForCreate,
  fieldsForEvent,
  occurrencePayload,
  seriesPatchPayload,
  validateEventFields,
  type CancelTarget,
  type EditScope,
  type FormFields,
} from './calendarEventFormModel';

interface CalendarEventFormProps {
  mode: 'create' | 'edit';
  calendars: PlatformCalendar[];
  defaultCalendarId?: string;
  displayTimeZone: string;
  entry?: PlatformCalendarEntry;
  onClose: () => void;
  onSaved: (message: string) => void;
}

export function CalendarEventForm({
  mode,
  calendars,
  defaultCalendarId,
  displayTimeZone,
  entry,
  onClose,
  onSaved,
}: CalendarEventFormProps) {
  const titleId = useId();
  const dialogRef = useRef<HTMLDivElement>(null);
  const busyRef = useRef(false);
  const onCloseRef = useRef(onClose);
  onCloseRef.current = onClose;

  const [initialFields] = useState<FormFields>(() =>
    fieldsForCreate(calendars, defaultCalendarId, displayTimeZone),
  );
  const [fields, setFields] = useState<FormFields>(initialFields);
  const [event, setEvent] = useState<PlatformCalendarEvent | null>(null);
  const [etag, setEtag] = useState<string | null>(null);
  const [occurrenceKey, setOccurrenceKey] = useState<string | null>(null);
  const [editScope, setEditScope] = useState<EditScope>('series');
  const [loadingEvent, setLoadingEvent] = useState(mode === 'edit');
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [cancelling, setCancelling] = useState(false);
  const [confirmCancel, setConfirmCancel] = useState<CancelTarget | null>(null);
  const [validationError, setValidationError] = useState<string | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);

  const busy = submitting || cancelling;
  busyRef.current = busy;

  useCalendarEventDialogFocus({ dialogRef, busyRef, onCloseRef });
  useCalendarEventLoader({
    mode,
    entry,
    setLoadingEvent,
    setLoadError,
    setEvent,
    setEtag,
    setOccurrenceKey,
    setEditScope,
    setFields,
  });

  const activeCalendars = calendars.filter(
    (calendar) => calendar.status === 'active',
  );
  const selectedCalendar =
    mode === 'create'
      ? activeCalendars.find(
          (calendar) => calendar.calendarId === fields.calendarId,
        )
      : calendars.find(
          (calendar) => calendar.calendarId === event?.calendarId,
        );
  const isShared = Boolean(
    selectedCalendar && selectedCalendar.scope !== 'personal',
  );
  const occurrenceMode =
    mode === 'edit' && Boolean(occurrenceKey) && editScope === 'occurrence';
  const showRecurrence = !occurrenceMode;
  const showSeriesFields = !occurrenceMode;
  const showScopeChoice =
    mode === 'edit' && Boolean(event?.recurrence) && Boolean(occurrenceKey);

  const updateField = <Key extends keyof FormFields>(
    key: Key,
    value: FormFields[Key],
  ) => {
    setFields((current) => ({ ...current, [key]: value }));
  };

  const changeCalendar = (nextId: string) => {
    const nextCalendar = activeCalendars.find(
      (calendar) => calendar.calendarId === nextId,
    );
    setFields((current) => ({
      ...current,
      calendarId: nextId,
      timeZone: nextCalendar?.timeZone || current.timeZone,
    }));
  };

  const changeScope = (next: EditScope) => {
    if (!event || !entry || busy) {
      return;
    }
    setEditScope(next);
    setFields(
      fieldsForEvent(event, entry, occurrenceKey, next === 'occurrence'),
    );
    setValidationError(null);
    setActionError(null);
    setConfirmCancel(null);
  };

  const toggleAllDay = (checked: boolean) => {
    setFields((current) => {
      if (checked) {
        const startDate = current.startInput.slice(0, 10);
        const endDateExclusive =
          current.endInput.slice(0, 10) > startDate
            ? current.endInput.slice(0, 10)
            : addDaysKey(startDate, 1);
        return {
          ...current,
          allDay: true,
          startDate,
          endDateExclusive,
        };
      }
      const startDate = current.startDate;
      const endDate = current.endDateExclusive;
      return {
        ...current,
        allDay: false,
        startInput: `${startDate}T09:00`,
        endInput:
          endDate > addDaysKey(startDate, 1)
            ? `${endDate}T09:00`
            : `${startDate}T10:00`,
      };
    });
  };

  const updateReminder = (index: number, value: string) => {
    setFields((current) => ({
      ...current,
      reminders: current.reminders.map((item, itemIndex) =>
        itemIndex === index ? value : item,
      ),
    }));
  };

  const addReminder = () => {
    setFields((current) =>
      current.reminders.length >= MAX_REMINDERS
        ? current
        : { ...current, reminders: [...current.reminders, '10'] },
    );
  };

  const removeReminder = (index: number) => {
    setFields((current) => ({
      ...current,
      reminders: current.reminders.filter(
        (_, itemIndex) => itemIndex !== index,
      ),
    }));
  };

  const toggleRecurrenceDay = (token: string) => {
    setFields((current) => ({
      ...current,
      recurrenceByDay: current.recurrenceByDay.includes(token)
        ? current.recurrenceByDay.filter((item) => item !== token)
        : [...current.recurrenceByDay, token],
    }));
  };

  async function handleSubmit(submitEvent: FormEvent) {
    submitEvent.preventDefault();
    setValidationError(null);
    setActionError(null);
    const problem = validateEventFields(fields, mode, showRecurrence);
    if (problem) {
      setValidationError(problem);
      return;
    }
    setSubmitting(true);
    try {
      if (mode === 'create') {
        await calendarApi.createEvent(createPayload(fields, isShared, event));
        onSaved('Event created.');
      } else if (!event) {
        return;
      } else if (occurrenceMode && occurrenceKey) {
        await calendarApi.updateOccurrence(
          event.eventId,
          occurrenceKey,
          occurrencePayload(fields),
          etag,
        );
        onSaved('Occurrence updated.');
      } else {
        await calendarApi.updateEvent(
          event.eventId,
          seriesPatchPayload(fields, isShared, event),
          etag,
        );
        onSaved('Event updated.');
      }
    } catch (cause) {
      setActionError(errorState(cause));
    } finally {
      setSubmitting(false);
    }
  }

  async function handleCancelConfirm() {
    if (!event || !confirmCancel) {
      return;
    }
    setCancelling(true);
    setActionError(null);
    try {
      if (confirmCancel === 'occurrence' && occurrenceKey) {
        await calendarApi.cancelOccurrence(event.eventId, occurrenceKey, etag);
        onSaved('Occurrence cancelled.');
      } else {
        await calendarApi.cancelEvent(event.eventId, etag);
        onSaved(event.recurrence ? 'Series cancelled.' : 'Event cancelled.');
      }
    } catch (cause) {
      setActionError(errorState(cause));
    } finally {
      setCancelling(false);
      setConfirmCancel(null);
    }
  }

  const dialogTitle =
    mode === 'create'
      ? 'New event'
      : occurrenceMode
        ? 'Edit occurrence'
        : 'Edit event';

  const cancelButtonLabel = occurrenceKey
    ? editScope === 'occurrence'
      ? 'Cancel this occurrence'
      : 'Cancel series'
    : 'Cancel event';

  const ready = mode === 'create' || Boolean(event);

  return (
    <div
      className="dialog-backdrop calendar-dialog-backdrop"
      onMouseDown={(mouseEvent) => {
        if (mouseEvent.target === mouseEvent.currentTarget && !busy) {
          onClose();
        }
      }}
    >
      <div
        className="dialog calendar-event-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        ref={dialogRef}
      >
        <h2 id={titleId}>{dialogTitle}</h2>
        {loadingEvent && <LoadingState label="Loading event…" />}
        {loadError && (
          <ErrorNotice error={loadError} title="Could not load event">
            <div className="actions">
              <button type="button" onClick={onClose}>
                Close
              </button>
            </div>
          </ErrorNotice>
        )}
        {mode === 'edit' && !loadingEvent && !event && !loadError && (
          <div className="actions">
            <button type="button" onClick={onClose}>
              Close
            </button>
          </div>
        )}
        {loadingEvent && !loadError && (
          <div className="actions dialog-actions">
            <button type="button" onClick={onClose}>
              Close
            </button>
          </div>
        )}
        {ready && (
          <form
            className="calendar-event-form"
            onSubmit={handleSubmit}
            noValidate
          >
            {validationError && <ErrorNotice message={validationError} />}
            {actionError && <ErrorNotice error={actionError} />}
            {showScopeChoice && (
              <fieldset className="calendar-scope-choice">
                <legend>Apply changes to</legend>
                <label>
                  <input
                    type="radio"
                    name="calendar-edit-scope"
                    checked={editScope === 'occurrence'}
                    disabled={busy}
                    onChange={() => changeScope('occurrence')}
                  />
                  This occurrence only
                </label>
                <label>
                  <input
                    type="radio"
                    name="calendar-edit-scope"
                    checked={editScope === 'series'}
                    disabled={busy}
                    onChange={() => changeScope('series')}
                  />
                  All occurrences in this series
                </label>
              </fieldset>
            )}
            {occurrenceMode && (
              <p className="small muted">
                Changes apply to this occurrence only. The event time zone stays{' '}
                {fields.timeZone}.
              </p>
            )}
            <CalendarEventFormFields
              mode={mode}
              fields={fields}
              activeCalendars={activeCalendars}
              selectedCalendar={selectedCalendar}
              displayTimeZone={displayTimeZone}
              busy={busy}
              showSeriesFields={showSeriesFields}
              onFieldChange={updateField}
              onCalendarChange={changeCalendar}
              onToggleAllDay={toggleAllDay}
            />
            {showRecurrence && (
              <CalendarEventFormRecurrence
                fields={fields}
                busy={busy}
                onFieldChange={updateField}
                onToggleRecurrenceDay={toggleRecurrenceDay}
              />
            )}
            <CalendarEventFormReminders
              fields={fields}
              busy={busy}
              onUpdateReminder={updateReminder}
              onAddReminder={addReminder}
              onRemoveReminder={removeReminder}
            />
            {showSeriesFields && isShared && (
              <div className="field">
                <label htmlFor="calendar-event-participants">
                  Internal participant user IDs
                </label>
                <input
                  id="calendar-event-participants"
                  value={fields.participantsText}
                  disabled={busy}
                  placeholder="user_1, user_2"
                  onChange={(changeEvent) =>
                    updateField('participantsText', changeEvent.target.value)
                  }
                  aria-describedby="calendar-event-participants-help"
                />
                <p id="calendar-event-participants-help" className="small muted">
                  Comma-separated internal user IDs. External guests and RSVPs
                  are not supported.
                </p>
              </div>
            )}
            <CalendarEventFormCancelConfirm
              confirmCancel={confirmCancel}
              event={event}
              cancelling={cancelling}
              onKeep={() => setConfirmCancel(null)}
              onConfirm={handleCancelConfirm}
            />
            <CalendarEventFormActions
              mode={mode}
              hasEvent={Boolean(event)}
              busy={busy}
              submitting={submitting}
              occurrenceMode={occurrenceMode}
              cancelButtonLabel={cancelButtonLabel}
              confirmCancel={confirmCancel}
              onRequestCancel={() =>
                setConfirmCancel(occurrenceMode ? 'occurrence' : 'series')
              }
              onClose={onClose}
            />
          </form>
        )}
      </div>
    </div>
  );
}
