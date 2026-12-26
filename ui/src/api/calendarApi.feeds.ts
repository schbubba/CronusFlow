import { request } from './http';
import { writeHeaders } from './calendarApi.shared';
import type {
  PlatformCalendarFeed,
  PlatformCalendarFeedPreview,
} from './calendarApi.types';

export const calendarFeedsApi = {
  feeds: () =>
    request<{ feeds: PlatformCalendarFeed[] }>('/api/calendar/feeds'),

  previewFeed: (calendarId: string, fields: string[]) =>
    request<PlatformCalendarFeedPreview>('/api/calendar/feeds/preview', {
      method: 'POST',
      body: JSON.stringify({ calendarId, fields }),
    }),

  createFeed: (calendarId: string, fields: string[]) =>
    request<PlatformCalendarFeed>('/api/calendar/feeds', {
      method: 'POST',
      headers: writeHeaders('calendar-feed'),
      body: JSON.stringify({ calendarId, fields }),
    }),

  updateFeed: (feedId: string, fields: string[], etag?: string | null) =>
    request<PlatformCalendarFeed>(
      `/api/calendar/feeds/${encodeURIComponent(feedId)}`,
      {
        method: 'PATCH',
        headers: writeHeaders('calendar-feed-update', etag),
        body: JSON.stringify({ fields }),
      },
    ),

  rotateFeed: (feedId: string, etag?: string | null) =>
    request<PlatformCalendarFeed>(
      `/api/calendar/feeds/${encodeURIComponent(feedId)}/rotate`,
      {
        method: 'POST',
        headers: writeHeaders('calendar-feed-rotate', etag),
        body: '{}',
      },
    ),

  revokeFeed: (feedId: string, etag?: string | null) =>
    request<{
      feedId: string;
      status: string;
      revokedAt?: string | null;
      fields: string[];
      version: number;
    }>(`/api/calendar/feeds/${encodeURIComponent(feedId)}`, {
      method: 'DELETE',
      headers: writeHeaders('calendar-feed-revoke', etag),
      body: '{}',
    }),
};
