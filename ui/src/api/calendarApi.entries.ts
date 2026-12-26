import { request, requestDetailed } from './http';
import { post } from './operations/shared';
import { writeHeaders } from './calendarApi.shared';
import type {
  PlatformCalendar,
  PlatformCalendarEntriesQuery,
  PlatformCalendarEntriesResponse,
  PlatformCalendarEvent,
  PlatformCalendarEventInput,
  PlatformCalendarEventResponse,
  PlatformCalendarOccurrenceInput,
} from './calendarApi.types';

function entriesQueryString(params: PlatformCalendarEntriesQuery): string {
  const search = new URLSearchParams();
  const add = (key: string, value: string | number | boolean | undefined) => {
    if (value !== undefined && value !== '') {
      search.set(key, String(value));
    }
  };
  add('from', params.from);
  add('to', params.to);
  add('timeZone', params.timeZone);
  if (params.sources && params.sources.length > 0) {
    search.set('sources', params.sources.join(','));
  }
  if (params.calendarIds && params.calendarIds.length > 0) {
    search.set('calendarIds', params.calendarIds.join(','));
  }
  add('projectId', params.projectId);
  add('operationId', params.operationId);
  add('resourceId', params.resourceId);
  if (params.includeCancelled !== undefined) {
    search.set('includeCancelled', String(params.includeCancelled));
  }
  add('asOf', params.asOf);
  add('limit', params.limit);
  add('cursor', params.cursor);
  const text = search.toString();
  return text ? `?${text}` : '';
}

const eventPath = (eventId: string) =>
  `/api/calendar/events/${encodeURIComponent(eventId)}`;

const occurrencePath = (eventId: string, occurrenceKey: string) =>
  `${eventPath(eventId)}/occurrences/${encodeURIComponent(occurrenceKey)}`;

export const calendarEntriesApi = {
  entries: (params: PlatformCalendarEntriesQuery) =>
    request<PlatformCalendarEntriesResponse>(
      `/api/calendar/entries${entriesQueryString(params)}`,
    ),

  calendars: () =>
    request<{ calendars: PlatformCalendar[] }>('/api/calendar/calendars'),

  event: (eventId: string) =>
    requestDetailed<PlatformCalendarEventResponse>(eventPath(eventId)),

  createEvent: (body: PlatformCalendarEventInput) =>
    post<PlatformCalendarEvent>('/api/calendar/events', body, 'calendar-event'),

  updateEvent: (
    eventId: string,
    body: PlatformCalendarEventInput,
    etag?: string | null,
  ) =>
    request<PlatformCalendarEvent>(eventPath(eventId), {
      method: 'PATCH',
      headers: writeHeaders('calendar-event-update', etag),
      body: JSON.stringify(body),
    }),

  cancelEvent: async (eventId: string, etag?: string | null) =>
    request<PlatformCalendarEvent>(`${eventPath(eventId)}/cancel`, {
      method: 'POST',
      headers: writeHeaders('calendar-event-cancel', etag),
      body: '{}',
    }),

  updateOccurrence: (
    eventId: string,
    occurrenceKey: string,
    body: PlatformCalendarOccurrenceInput,
    etag?: string | null,
  ) =>
    request<PlatformCalendarEvent>(occurrencePath(eventId, occurrenceKey), {
      method: 'PATCH',
      headers: writeHeaders('calendar-occurrence-update', etag),
      body: JSON.stringify(body),
    }),

  cancelOccurrence: async (
    eventId: string,
    occurrenceKey: string,
    etag?: string | null,
  ) =>
    request<PlatformCalendarEvent>(occurrencePath(eventId, occurrenceKey), {
      method: 'DELETE',
      headers: writeHeaders('calendar-occurrence-cancel', etag),
      body: '{}',
    }),
};
