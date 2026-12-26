export type CalendarView = 'day' | 'week' | 'month' | 'agenda';

type ZonedParts = {
  year: number;
  month: number;
  day: number;
  hour: number;
  minute: number;
  second: number;
};

const formatterCache = new Map<string, Intl.DateTimeFormat>();

function partsFormatter(timeZone: string): Intl.DateTimeFormat {
  let formatter = formatterCache.get(timeZone);
  if (!formatter) {
    formatter = new Intl.DateTimeFormat('en-US', {
      timeZone,
      hourCycle: 'h23',
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      second: '2-digit',
    });
    formatterCache.set(timeZone, formatter);
  }
  return formatter;
}

export function isValidTimeZone(timeZone: string): boolean {
  if (!timeZone || typeof Intl === 'undefined') {
    return false;
  }
  try {
    new Intl.DateTimeFormat('en-US', { timeZone });
    return true;
  } catch {
    return false;
  }
}

export function browserTimeZone(): string {
  try {
    const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    return zone && isValidTimeZone(zone) ? zone : 'UTC';
  } catch {
    return 'UTC';
  }
}

export function safeZone(timeZone: string): string {
  return isValidTimeZone(timeZone) ? timeZone : 'UTC';
}

export function zonedParts(date: Date, timeZone: string): ZonedParts {
  const values: Record<string, string> = {};
  for (const part of partsFormatter(safeZone(timeZone)).formatToParts(date)) {
    if (part.type !== 'literal') {
      values[part.type] = part.value;
    }
  }
  return {
    year: Number(values.year),
    month: Number(values.month),
    day: Number(values.day),
    hour: Number(values.hour ?? 0) % 24,
    minute: Number(values.minute ?? 0),
    second: Number(values.second ?? 0),
  };
}

export const pad = (value: number) => String(value).padStart(2, '0');

export function isValidDateKey(value: string | null | undefined): value is string {
  if (!value || !/^\d{4}-\d{2}-\d{2}$/.test(value)) {
    return false;
  }
  const [year, month, day] = value.split('-').map(Number);
  const date = new Date(Date.UTC(year, month - 1, day));
  return (
    date.getUTCFullYear() === year &&
    date.getUTCMonth() === month - 1 &&
    date.getUTCDate() === day
  );
}

function dateKeyFromParts(parts: ZonedParts): string {
  return `${parts.year}-${pad(parts.month)}-${pad(parts.day)}`;
}

export function dateKeyInZone(date: Date, timeZone: string): string {
  return dateKeyFromParts(zonedParts(date, timeZone));
}

export function todayDateKey(timeZone: string): string {
  return dateKeyInZone(new Date(), timeZone);
}

export function addDaysKey(dateKey: string, days: number): string {
  const [year, month, day] = dateKey.split('-').map(Number);
  const date = new Date(Date.UTC(year, month - 1, day + days));
  return `${date.getUTCFullYear()}-${pad(date.getUTCMonth() + 1)}-${pad(date.getUTCDate())}`;
}

/** Monday = 0 ... Sunday = 6. */
function weekdayIndex(dateKey: string): number {
  const [year, month, day] = dateKey.split('-').map(Number);
  const dow = new Date(Date.UTC(year, month - 1, day)).getUTCDay();
  return (dow + 6) % 7;
}

export function startOfWeekKey(dateKey: string): string {
  return addDaysKey(dateKey, -weekdayIndex(dateKey));
}

export function monthStartKey(dateKey: string): string {
  return `${dateKey.slice(0, 7)}-01`;
}

export function monthGridStartKey(dateKey: string): string {
  return startOfWeekKey(monthStartKey(dateKey));
}

/**
 * Interprets local wall time in an IANA zone and returns the UTC instant.
 * The fixed point iteration resolves offset changes at DST boundaries.
 */
export function zonedDateTimeToUtc(
  dateKey: string,
  timeText: string,
  timeZone: string,
): Date {
  const [year, month, day] = dateKey.split('-').map(Number);
  const timeParts = timeText.split(':').map(Number);
  const hour = timeParts[0] ?? 0;
  const minute = timeParts[1] ?? 0;
  const second = timeParts[2] ?? 0;
  const target = Date.UTC(year, month - 1, day, hour, minute, second);
  let guess = new Date(target);
  const zone = safeZone(timeZone);
  const wallMs = (instant: Date) => {
    const parts = zonedParts(instant, zone);
    return Date.UTC(
      parts.year,
      parts.month - 1,
      parts.day,
      parts.hour,
      parts.minute,
      parts.second,
    );
  };
  for (let index = 0; index < 4; index += 1) {
    const difference = target - wallMs(guess);
    if (difference === 0) {
      return guess;
    }
    guess = new Date(guess.getTime() + difference);
  }
  if (wallMs(guess) === target) {
    return guess;
  }
  // The local time is in a spring-forward gap. Return the first valid instant
  // whose wall time is at or after the requested target (for example, 03:00
  // for a requested 02:30 at a 02:00 jump).
  let low = guess.getTime() - 3 * 60 * 60 * 1000;
  let high = guess.getTime() + 3 * 60 * 60 * 1000;
  if (
    wallMs(new Date(low)) < target &&
    wallMs(new Date(high)) >= target
  ) {
    while (high - low > 1) {
      const middle = Math.floor((low + high) / 2);
      if (wallMs(new Date(middle)) >= target) {
        high = middle;
      } else {
        low = middle;
      }
    }
    return new Date(high);
  }
  return guess;
}

export function dateKeyStartUtc(dateKey: string, timeZone: string): Date {
  return zonedDateTimeToUtc(dateKey, '00:00', timeZone);
}

export function utcToZonedDateTimeInput(
  value: string | Date,
  timeZone: string,
): string {
  const date = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(date.getTime())) {
    return '';
  }
  const parts = zonedParts(date, safeZone(timeZone));
  return `${dateKeyFromParts(parts)}T${pad(parts.hour)}:${pad(parts.minute)}`;
}

export function zonedDateTimeInputToUtcIso(
  value: string,
  timeZone: string,
): string {
  const match = /^(\d{4}-\d{2}-\d{2})T(\d{2}):(\d{2})$/.exec(value);
  if (!match || !isValidDateKey(match[1])) {
    return '';
  }
  return zonedDateTimeToUtc(
    match[1],
    `${match[2]}:${match[3]}`,
    timeZone,
  ).toISOString();
}

export function rangeForView(
  view: CalendarView,
  dateKey: string,
  timeZone: string,
): { from: Date; to: Date; startDateKey: string; endDateKeyExclusive: string; dayKeys: string[] } {
  const zone = safeZone(timeZone);
  let startKey = dateKey;
  let days = 1;
  if (view === 'week') {
    startKey = startOfWeekKey(dateKey);
    days = 7;
  } else if (view === 'month') {
    startKey = monthGridStartKey(dateKey);
    days = 42;
  } else if (view === 'agenda') {
    startKey = dateKey;
    days = 30;
  }
  const endKeyExclusive = addDaysKey(startKey, days);
  const dayKeys = Array.from({ length: days }, (_, index) =>
    addDaysKey(startKey, index),
  );
  return {
    from: dateKeyStartUtc(startKey, zone),
    to: dateKeyStartUtc(endKeyExclusive, zone),
    startDateKey: startKey,
    endDateKeyExclusive: endKeyExclusive,
    dayKeys,
  };
}

export function shiftDateForView(
  view: CalendarView,
  dateKey: string,
  direction: -1 | 1,
): string {
  if (view === 'month') {
    const [year, month] = dateKey.split('-').map(Number);
    const target = new Date(Date.UTC(year, month - 1 + direction, 1));
    const targetMonth = `${target.getUTCFullYear()}-${pad(target.getUTCMonth() + 1)}-01`;
    const day = Number(dateKey.slice(8, 10));
    const maxDay = new Date(
      Date.UTC(target.getUTCFullYear(), target.getUTCMonth() + 1, 0),
    ).getUTCDate();
    return `${targetMonth.slice(0, 8)}${pad(Math.min(day, maxDay))}`;
  }
  if (view === 'week') {
    return addDaysKey(dateKey, direction * 7);
  }
  if (view === 'agenda') {
    return addDaysKey(dateKey, direction * 30);
  }
  return addDaysKey(dateKey, direction);
}
