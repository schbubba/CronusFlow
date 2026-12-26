import type {
  PlatformCalendar,
  PlatformCalendarEntry,
  PlatformCalendarEvent,
  PlatformCalendarEventInput,
  PlatformCalendarOccurrenceInput,
  PlatformCalendarParticipant,
  PlatformCalendarRecurrenceInput,
  PlatformCalendarReminder,
} from '../../api/calendarApi';
import {
  addDaysKey,
  defaultEventTimes,
  isValidDateKey,
  isValidTimeZone,
  safeHttpUrl,
  utcToZonedDateTimeInput,
  zonedDateTimeInputToUtcIso,
} from '../../lib/calendarDates';

export const WEEKDAY_TOKENS = ['MO', 'TU', 'WE', 'TH', 'FR', 'SA', 'SU'];
export const MAX_REMINDERS = 5;

export type RecurrenceFrequency = 'NONE' | 'DAILY' | 'WEEKLY';
export type RecurrenceEnd = 'never' | 'count' | 'until';
export type EditScope = 'occurrence' | 'series';
export type CancelTarget = 'occurrence' | 'series';

export type FormFields = {
  calendarId: string;
  title: string;
  description: string;
  location: string;
  meetingUrl: string;
  allDay: boolean;
  timeZone: string;
  startInput: string;
  endInput: string;
  startDate: string;
  endDateExclusive: string;
  visibility: string;
  status: string;
  recurrenceFrequency: RecurrenceFrequency;
  recurrenceInterval: string;
  recurrenceByDay: string[];
  recurrenceEnd: RecurrenceEnd;
  recurrenceCount: string;
  recurrenceUntil: string;
  reminders: string[];
  participantsText: string;
};

function weekdayTokenForDate(dateKey: string): string {
  const [year, month, day] = dateKey.split('-').map(Number);
  const dow = new Date(Date.UTC(year, month - 1, day)).getUTCDay();
  return WEEKDAY_TOKENS[(dow + 6) % 7];
}

export function isFullEvent(
  value: { visibility?: string; title?: unknown },
): value is PlatformCalendarEvent {
  return typeof value.title === 'string';
}

export function fieldsForCreate(
  calendars: PlatformCalendar[],
  defaultCalendarId: string | undefined,
  displayTimeZone: string,
): FormFields {
  const active = calendars.filter((calendar) => calendar.status === 'active');
  const chosen =
    active.find((calendar) => calendar.calendarId === defaultCalendarId) ??
    active[0];
  const timeZone = chosen?.timeZone || displayTimeZone;
  const times = defaultEventTimes(timeZone);
  return {
    calendarId: chosen?.calendarId ?? '',
    title: '',
    description: '',
    location: '',
    meetingUrl: '',
    allDay: false,
    timeZone,
    startInput: times.startInput,
    endInput: times.endInput,
    startDate: times.dateKey,
    endDateExclusive: addDaysKey(times.dateKey, 1),
    visibility: 'default',
    status: 'confirmed',
    recurrenceFrequency: 'NONE',
    recurrenceInterval: '1',
    recurrenceByDay: [],
    recurrenceEnd: 'never',
    recurrenceCount: '10',
    recurrenceUntil: '',
    reminders: [],
    participantsText: '',
  };
}

export function fieldsForEvent(
  event: PlatformCalendarEvent,
  entry: PlatformCalendarEntry,
  occurrenceKey: string | null,
  occurrenceMode: boolean,
): FormFields {
  const exception =
    occurrenceMode && occurrenceKey
      ? event.exceptions.find(
          (item) =>
            item.occurrenceKey === occurrenceKey && item.action === 'modified',
        )
      : undefined;
  const allDay = occurrenceMode ? entry.allDay : event.allDay;
  const timedStart = occurrenceMode ? entry.startAt : event.startAt;
  const timedEnd = occurrenceMode ? entry.endAt : event.endAt;
  const allDayStart = occurrenceMode ? entry.startDate : event.startDate;
  const allDayEnd = occurrenceMode
    ? entry.endDateExclusive
    : event.endDateExclusive;
  const startInput = timedStart
    ? utcToZonedDateTimeInput(timedStart, event.timeZone)
    : '';
  const endInput = timedEnd
    ? utcToZonedDateTimeInput(timedEnd, event.timeZone)
    : '';
  const startDate = allDayStart ?? startInput.slice(0, 10);
  const endDateExclusive =
    allDayEnd ?? (startDate ? addDaysKey(startDate, 1) : '');
  const recurrence = event.recurrence;
  let recurrenceFrequency: RecurrenceFrequency = 'NONE';
  let recurrenceEnd: RecurrenceEnd = 'never';
  let recurrenceUntil = '';
  if (recurrence) {
    recurrenceFrequency =
      recurrence.frequency === 'DAILY' ? 'DAILY' : 'WEEKLY';
    if (recurrence.count != null) {
      recurrenceEnd = 'count';
    } else if (recurrence.until) {
      recurrenceEnd = 'until';
      recurrenceUntil = event.allDay
        ? recurrence.until.slice(0, 10)
        : (() => {
            const date = new Date(recurrence.until);
            return Number.isNaN(date.getTime())
              ? ''
              : date.toISOString().slice(0, 16);
          })();
    }
  }
  const reminderSource =
    occurrenceMode && exception?.reminders != null
      ? exception.reminders
      : event.reminders;
  const participants = event.participants ?? [];
  return {
    calendarId: event.calendarId,
    title: occurrenceMode
      ? entry.title || event.title
      : event.title,
    description:
      (occurrenceMode ? exception?.description ?? event.description : event.description) ??
      '',
    location:
      (occurrenceMode ? exception?.location ?? event.location : event.location) ??
      '',
    meetingUrl:
      (occurrenceMode
        ? exception?.meetingUrl ?? event.meetingUrl
        : event.meetingUrl) ?? '',
    allDay,
    timeZone: event.timeZone,
    startInput,
    endInput,
    startDate,
    endDateExclusive,
    visibility: event.visibility === 'private' ? 'private' : 'default',
    status: event.status === 'tentative' ? 'tentative' : 'confirmed',
    recurrenceFrequency,
    recurrenceInterval: String(recurrence?.interval ?? 1),
    recurrenceByDay: recurrence?.byDay ?? [],
    recurrenceEnd,
    recurrenceCount: String(recurrence?.count ?? 10),
    recurrenceUntil,
    reminders: (reminderSource ?? []).map((reminder) =>
      String(reminder.minutesBefore),
    ),
    participantsText: participants.map((item) => item.userId).join(', '),
  };
}

export function validateEventFields(
  fields: FormFields,
  mode: 'create' | 'edit',
  showRecurrence: boolean,
): string | null {
  if (mode === 'create' && !fields.calendarId) {
    return 'Select a calendar.';
  }
  if (!fields.title.trim()) {
    return 'Title is required.';
  }
  if (!isValidTimeZone(fields.timeZone)) {
    return 'Event time zone must be a valid IANA time zone name.';
  }
  if (fields.meetingUrl.trim() && !safeHttpUrl(fields.meetingUrl.trim())) {
    return 'Meeting URL must start with http:// or https://.';
  }
  if (fields.allDay) {
    if (
      !isValidDateKey(fields.startDate) ||
      !isValidDateKey(fields.endDateExclusive)
    ) {
      return 'Enter valid start and end dates.';
    }
    if (fields.endDateExclusive <= fields.startDate) {
      return 'End date (exclusive) must be after the start date.';
    }
  } else {
    if (
      !zonedDateTimeInputToUtcIso(fields.startInput, fields.timeZone) ||
      !zonedDateTimeInputToUtcIso(fields.endInput, fields.timeZone)
    ) {
      return 'Enter valid start and end date and times.';
    }
    if (
      zonedDateTimeInputToUtcIso(fields.endInput, fields.timeZone) <=
      zonedDateTimeInputToUtcIso(fields.startInput, fields.timeZone)
    ) {
      return 'End must be after the start.';
    }
  }
  for (const reminder of fields.reminders) {
    if (!/^\d+$/.test(reminder.trim())) {
      return 'Reminder minutes must be whole numbers of 0 or more.';
    }
  }
  if (showRecurrence && fields.recurrenceFrequency !== 'NONE') {
    const interval = Number(fields.recurrenceInterval);
    if (!Number.isInteger(interval) || interval < 1 || interval > 52) {
      return 'Recurrence interval must be a whole number from 1 to 52.';
    }
    if (fields.recurrenceEnd === 'count') {
      const count = Number(fields.recurrenceCount);
      if (!Number.isInteger(count) || count < 1 || count > 500) {
        return 'Recurrence count must be a whole number from 1 to 500.';
      }
    }
    if (fields.recurrenceEnd === 'until') {
      if (fields.allDay) {
        if (!isValidDateKey(fields.recurrenceUntil)) {
          return 'Enter a valid recurrence until date.';
        }
      } else {
        const untilDate = new Date(`${fields.recurrenceUntil}:00Z`);
        if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(fields.recurrenceUntil) ||
          Number.isNaN(untilDate.getTime())) {
          return 'Enter a valid recurrence until date and time (UTC).';
        }
      }
    }
  }
  return null;
}

function reminderPayload(fields: FormFields): PlatformCalendarReminder[] {
  return fields.reminders.map((value) => ({
    minutesBefore: Number(value.trim()),
    method: 'display',
  }));
}

function recurrencePayload(
  fields: FormFields,
): PlatformCalendarRecurrenceInput | null {
  if (fields.recurrenceFrequency === 'NONE') {
    return null;
  }
  const startKey = fields.allDay
    ? fields.startDate
    : fields.startInput.slice(0, 10);
  const byDay =
    fields.recurrenceFrequency === 'WEEKLY'
      ? fields.recurrenceByDay.length > 0
        ? fields.recurrenceByDay
        : [weekdayTokenForDate(startKey)]
      : [];
  const recurrence: PlatformCalendarRecurrenceInput = {
    frequency: fields.recurrenceFrequency,
    interval: Number(fields.recurrenceInterval),
    byDay,
  };
  if (fields.recurrenceEnd === 'count') {
    recurrence.count = Number(fields.recurrenceCount);
  } else if (fields.recurrenceEnd === 'until') {
    recurrence.until = fields.allDay
      ? fields.recurrenceUntil
      : new Date(`${fields.recurrenceUntil}:00Z`).toISOString();
  }
  return recurrence;
}

function participantPayload(
  fields: FormFields,
  event: PlatformCalendarEvent | null,
): PlatformCalendarParticipant[] {
  const existing = new Map(
    (event?.participants ?? []).map((participant) => [
      participant.userId,
      participant,
    ]),
  );
  const ids = fields.participantsText
    .split(',')
    .map((value) => value.trim())
    .filter(Boolean);
  const unique = Array.from(new Set(ids));
  return unique.map(
    (userId) =>
      existing.get(userId) ?? {
        userId,
        role: 'attendee',
        response: 'pending',
      },
  );
}

function timePayload(
  fields: FormFields,
): Pick<
  PlatformCalendarEventInput,
  'allDay' | 'startAt' | 'endAt' | 'startDate' | 'endDateExclusive'
> {
  if (fields.allDay) {
    return {
      allDay: true,
      startDate: fields.startDate,
      endDateExclusive: fields.endDateExclusive,
    };
  }
  return {
    allDay: false,
    startAt: zonedDateTimeInputToUtcIso(fields.startInput, fields.timeZone),
    endAt: zonedDateTimeInputToUtcIso(fields.endInput, fields.timeZone),
  };
}

export function createPayload(
  fields: FormFields,
  isShared: boolean,
  event: PlatformCalendarEvent | null,
): PlatformCalendarEventInput {
  const payload: PlatformCalendarEventInput = {
    calendarId: fields.calendarId,
    title: fields.title.trim(),
    description: fields.description.trim() || null,
    location: fields.location.trim() || null,
    meetingUrl: fields.meetingUrl.trim() || null,
    visibility: fields.visibility,
    status: fields.status,
    timeZone: fields.timeZone,
    reminders: reminderPayload(fields),
    ...timePayload(fields),
  };
  const recurrence = recurrencePayload(fields);
  if (recurrence) {
    payload.recurrence = recurrence;
  }
  if (isShared) {
    payload.participants = participantPayload(fields, event);
  }
  return payload;
}

export function seriesPatchPayload(
  fields: FormFields,
  isShared: boolean,
  event: PlatformCalendarEvent | null,
): PlatformCalendarEventInput {
  const payload: PlatformCalendarEventInput = {
    title: fields.title.trim(),
    description: fields.description.trim() || null,
    location: fields.location.trim() || null,
    meetingUrl: fields.meetingUrl.trim() || null,
    visibility: fields.visibility,
    status: fields.status,
    timeZone: fields.timeZone,
    recurrence: recurrencePayload(fields),
    reminders: reminderPayload(fields),
    ...timePayload(fields),
  };
  if (isShared) {
    payload.participants = participantPayload(fields, event);
  }
  return payload;
}

export function occurrencePayload(
  fields: FormFields,
): PlatformCalendarOccurrenceInput {
  return {
    title: fields.title.trim(),
    description: fields.description.trim() || null,
    location: fields.location.trim() || null,
    meetingUrl: fields.meetingUrl.trim() || null,
    reminders: reminderPayload(fields),
    ...timePayload(fields),
  };
}
