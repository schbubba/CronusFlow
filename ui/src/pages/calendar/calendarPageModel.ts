import type { FormEvent } from 'react';
import type {
  PlatformCalendar,
  PlatformCalendarEntry,
  PlatformCalendarEventResponse,
} from '../../api/calendarApi';
import {
  OPERATIONAL_SOURCE_TYPES,
  formatDateKey,
  monthStartKey,
  type CalendarView,
} from '../../lib/calendarDates';

export type UpdateCalendarParams = (
  changes: Record<string, string | null>,
  options?: { replace?: boolean },
) => void;

export const VIEW_LABELS: Record<CalendarView, string> = {
  day: 'Day',
  week: 'Week',
  month: 'Month',
  agenda: 'Agenda',
};

export const isOperationalSource = (value: string) =>
  (OPERATIONAL_SOURCE_TYPES as readonly string[]).includes(value);

export function entryFromExternalEvent(
  event: PlatformCalendarEventResponse,
): PlatformCalendarEntry {
  const full = 'title' in event ? event : null;
  const busy = !full;
  return {
    entryId: `deep-link-${event.eventId}`,
    entryType: 'native_event',
    source: {
      sourceType: 'native_event',
      sourceId: event.eventId,
      calendarId: event.calendarId,
    },
    title: full ? full.title : 'Busy',
    startAt: event.startAt ?? undefined,
    endAt: event.endAt ?? undefined,
    pointInTime: false,
    allDay: event.allDay,
    startDate: event.startDate ?? undefined,
    endDateExclusive: event.endDateExclusive ?? undefined,
    timeZone: event.timeZone,
    status: event.status,
    category: 'event',
    visibility: busy ? 'busy' : 'default',
    deepLink: `/calendar?event=${encodeURIComponent(event.eventId)}`,
    editableInCalendar: false,
    allowedActions: [],
  };
}

export const OWNER_FILTER_CHIPS = [
  { key: 'projectId', label: 'Project' },
  { key: 'operationId', label: 'Operation' },
  { key: 'resourceId', label: 'Resource' },
];

export function ownerChipsForSearch(searchParams: URLSearchParams) {
  return OWNER_FILTER_CHIPS.filter(({ key }) => Boolean(searchParams.get(key)));
}

export function submitOwnerFilters(
  formEvent: FormEvent<HTMLFormElement>,
  updateParams: UpdateCalendarParams,
): void {
  formEvent.preventDefault();
  const form = new FormData(formEvent.currentTarget);
  const value = (name: string) => String(form.get(name) ?? '').trim();
  updateParams({
    projectId: value('projectId') || null,
    operationId: value('operationId') || null,
    resourceId: value('resourceId') || null,
  });
}

export function splitCalendars(
  calendars: PlatformCalendar[],
  userId?: string | null,
): { myCalendars: PlatformCalendar[]; sharedCalendars: PlatformCalendar[] } {
  const myCalendars = calendars.filter(
    (calendar) =>
      calendar.scope === 'personal' ||
      (Boolean(userId) && calendar.ownerUserId === userId),
  );
  return {
    myCalendars,
    sharedCalendars: calendars.filter((calendar) => !myCalendars.includes(calendar)),
  };
}

export function defaultCalendarView(): CalendarView {
  if (
    typeof window !== 'undefined' &&
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(max-width: 800px)').matches
  ) {
    return 'agenda';
  }
  return 'week';
}

export function rangeSummaryForView(
  view: CalendarView,
  dateKey: string,
  range: { startDateKey: string; dayKeys: string[] },
): string {
  if (view === 'month') {
    return formatDateKey(monthStartKey(dateKey), {
      month: 'long',
      year: 'numeric',
    });
  }
  if (view === 'week') {
    return `Week of ${formatDateKey(range.dayKeys[0], {
      month: 'short',
      day: 'numeric',
      year: 'numeric',
    })}`;
  }
  if (view === 'agenda') {
    return `${formatDateKey(range.startDateKey, {
      month: 'short',
      day: 'numeric',
      year: 'numeric',
    })} – ${formatDateKey(
      range.dayKeys[range.dayKeys.length - 1] ?? range.startDateKey,
      { month: 'short', day: 'numeric', year: 'numeric' },
    )}`;
  }
  return formatDateKey(dateKey, {
    weekday: 'long',
    month: 'long',
    day: 'numeric',
    year: 'numeric',
  });
}
