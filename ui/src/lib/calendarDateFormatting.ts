import type { PlatformCalendarEntry } from '../api/calendarApi';
import {
  addDaysKey,
  dateKeyInZone,
  isValidDateKey,
  safeZone,
} from './calendarDateArithmetic';

export function formatDateKey(
  dateKey: string,
  options: Intl.DateTimeFormatOptions,
): string {
  if (!isValidDateKey(dateKey)) {
    return dateKey;
  }
  const [year, month, day] = dateKey.split('-').map(Number);
  const date = new Date(Date.UTC(year, month - 1, day, 12));
  return new Intl.DateTimeFormat('en-US', {
    ...options,
    timeZone: 'UTC',
  }).format(date);
}

export function formatTimestampInZone(
  value: string | Date,
  timeZone: string,
  options: Intl.DateTimeFormatOptions,
): string {
  const date = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(date.getTime())) {
    return '';
  }
  return new Intl.DateTimeFormat('en-US', {
    ...options,
    timeZone: safeZone(timeZone),
  }).format(date);
}

export function formatTime(value: string | Date, timeZone: string): string {
  return formatTimestampInZone(value, timeZone, {
    hour: 'numeric',
    minute: '2-digit',
  });
}

export function formatEntryWhen(
  entry: PlatformCalendarEntry,
  displayTimeZone: string,
): string {
  if (entry.allDay && entry.startDate) {
    const endExclusive = entry.endDateExclusive ?? addDaysKey(entry.startDate, 1);
    const lastDay = addDaysKey(endExclusive, -1);
    const start = formatDateKey(entry.startDate, {
      weekday: 'short',
      month: 'short',
      day: 'numeric',
      year: 'numeric',
    });
    if (lastDay === entry.startDate) {
      return `${start} · All day`;
    }
    const end = formatDateKey(lastDay, {
      month: 'short',
      day: 'numeric',
      year:
        lastDay.slice(0, 4) === entry.startDate.slice(0, 4) ? undefined : 'numeric',
    });
    return `${start} – ${end} · All day`;
  }
  if (!entry.startAt) {
    return entry.pointInTime ? 'Time not set' : 'Time not set';
  }
  const startDate = dateKeyInZone(new Date(entry.startAt), displayTimeZone);
  const start = formatTimestampInZone(entry.startAt, displayTimeZone, {
    weekday: 'short',
    month: 'short',
    day: 'numeric',
    year: 'numeric',
  });
  const startTime = formatTime(entry.startAt, displayTimeZone);
  if (!entry.endAt) {
    return `${start} · ${startTime}`;
  }
  const endDate = dateKeyInZone(new Date(entry.endAt), displayTimeZone);
  const endTime = formatTime(entry.endAt, displayTimeZone);
  if (startDate === endDate) {
    return `${start} · ${startTime}–${endTime}`;
  }
  const end = formatTimestampInZone(entry.endAt, displayTimeZone, {
    weekday: 'short',
    month: 'short',
    day: 'numeric',
    year: 'numeric',
  });
  return `${start} ${startTime} – ${end} ${endTime}`;
}
