import type {
  PlatformCalendarEntry,
  PlatformCalendarEvent,
} from '../api/calendarApi';
import {
  addDaysKey,
  dateKeyStartUtc,
  pad,
  safeZone,
  todayDateKey,
  utcToZonedDateTimeInput,
  zonedDateTimeToUtc,
  zonedParts,
} from './calendarDateArithmetic';

export function entryStartInstant(
  entry: PlatformCalendarEntry,
  timeZone: string,
): number {
  if (entry.allDay && entry.startDate) {
    return dateKeyStartUtc(entry.startDate, timeZone).getTime();
  }
  if (entry.startAt) {
    const value = new Date(entry.startAt).getTime();
    return Number.isNaN(value) ? 0 : value;
  }
  return 0;
}

export function sortEntries(
  entries: PlatformCalendarEntry[],
  timeZone: string,
): PlatformCalendarEntry[] {
  return [...entries].sort((left, right) => {
    const byStart = entryStartInstant(left, timeZone) - entryStartInstant(right, timeZone);
    if (byStart !== 0) {
      return byStart;
    }
    return left.title.localeCompare(right.title);
  });
}

export function entryOccursOnDateKey(
  entry: PlatformCalendarEntry,
  dateKey: string,
  timeZone: string,
): boolean {
  if (entry.allDay && entry.startDate) {
    const end = entry.endDateExclusive ?? addDaysKey(entry.startDate, 1);
    return dateKey >= entry.startDate && dateKey < end;
  }
  if (!entry.startAt) {
    return false;
  }
  const start = new Date(entry.startAt).getTime();
  if (Number.isNaN(start)) {
    return false;
  }
  const dayStart = dateKeyStartUtc(dateKey, timeZone).getTime();
  const dayEnd = dateKeyStartUtc(addDaysKey(dateKey, 1), timeZone).getTime();
  const end = entry.endAt ? new Date(entry.endAt).getTime() : start;
  if (Number.isNaN(end) || end <= start) {
    return start >= dayStart && start < dayEnd;
  }
  return start < dayEnd && end > dayStart;
}

export function entriesOnDateKey(
  entries: PlatformCalendarEntry[],
  dateKey: string,
  timeZone: string,
): PlatformCalendarEntry[] {
  return sortEntries(
    entries.filter((entry) => entryOccursOnDateKey(entry, dateKey, timeZone)),
    timeZone,
  );
}

/**
 * Recovers the original occurrence key for an expanded native event entry.
 * Moved exceptions carry their original key; for normal occurrences the key
 * is the wall-clock start in the event time zone.
 */
export function occurrenceKeyForEntry(
  event: PlatformCalendarEvent,
  entry: PlatformCalendarEntry,
): string | null {
  if (!event.recurrence) {
    return null;
  }
  if (event.allDay) {
    if (!entry.startDate) {
      return null;
    }
    const movedException = (event.exceptions ?? []).find(
      (exception) =>
        exception.action === 'modified' &&
        exception.startDate === entry.startDate &&
        (!exception.endDateExclusive ||
          !entry.endDateExclusive ||
          exception.endDateExclusive === entry.endDateExclusive),
    );
    return movedException
      ? movedException.occurrenceKey
      : entry.startDate.replace(/-/g, '');
  }
  if (!entry.startAt) {
    return null;
  }
  const entryTime = new Date(entry.startAt).getTime();
  const matchingException = (event.exceptions ?? []).find(
    (exception) =>
      exception.action === 'modified' &&
      exception.startAt &&
      new Date(exception.startAt).getTime() === entryTime,
  );
  if (matchingException) {
    return matchingException.occurrenceKey;
  }
  const parts = zonedParts(new Date(entry.startAt), event.timeZone);
  return `${parts.year}${pad(parts.month)}${pad(parts.day)}T${pad(parts.hour)}${pad(parts.minute)}${pad(parts.second)}`;
}

export function defaultEventTimes(timeZone: string): {
  startInput: string;
  endInput: string;
  dateKey: string;
} {
  const zone = safeZone(timeZone);
  const dateKey = todayDateKey(zone);
  const parts = zonedParts(new Date(), zone);
  const startHour = (parts.hour + 1) % 24;
  const startDateKey =
    parts.hour === 23 ? addDaysKey(dateKey, 1) : dateKey;
  const startInput = `${startDateKey}T${pad(startHour)}:00`;
  const startUtc = zonedDateTimeToUtc(startDateKey, `${pad(startHour)}:00`, zone);
  const endInput = utcToZonedDateTimeInput(
    new Date(startUtc.getTime() + 60 * 60000),
    zone,
  );
  return {
    startInput,
    endInput,
    dateKey,
  };
}

export function safeHttpUrl(value: string | null | undefined): string | null {
  if (!value) {
    return null;
  }
  try {
    const url = new URL(value);
    return url.protocol === 'http:' || url.protocol === 'https:'
      ? url.toString()
      : null;
  } catch {
    return null;
  }
}
