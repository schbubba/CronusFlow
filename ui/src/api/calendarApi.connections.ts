import { request } from './http';
import { writeHeaders } from './calendarApi.shared';
import type {
  PlatformCalendarBinding,
  PlatformCalendarConflict,
  PlatformCalendarConnection,
  PlatformCalendarGoogleStart,
  PlatformCalendarSyncStatus,
} from './calendarApi.types';

export const calendarConnectionsApi = {
  connections: () =>
    request<{ connections: PlatformCalendarConnection[] }>(
      '/api/calendar/connections',
    ),

  startGoogleConnection: (returnRoute = '/calendar') =>
    request<PlatformCalendarGoogleStart>('/api/calendar/connections/google/start', {
      method: 'POST',
      body: JSON.stringify({ ownerType: 'user', returnRoute }),
    }),

  disconnectConnection: (connectionId: string, etag?: string | null) =>
    request<PlatformCalendarConnection>(
      `/api/calendar/connections/${encodeURIComponent(connectionId)}`,
      {
        method: 'DELETE',
        headers: writeHeaders('calendar-connection-disconnect', etag),
        body: '{}',
      },
    ),

  bindings: (connectionId: string) =>
    request<{ bindings: PlatformCalendarBinding[] }>(
      `/api/calendar/connections/${encodeURIComponent(connectionId)}/bindings`,
    ),

  createBinding: (connectionId: string, calendarId: string) =>
    request<PlatformCalendarBinding>(
      `/api/calendar/connections/${encodeURIComponent(connectionId)}/bindings`,
      {
        method: 'POST',
        headers: writeHeaders('calendar-binding'),
        body: JSON.stringify({ calendarId }),
      },
    ),

  updateBinding: (
    bindingId: string,
    status: 'active' | 'paused' | 'disabled',
    etag?: string | null,
  ) =>
    request<PlatformCalendarBinding>(
      `/api/calendar/sync/bindings/${encodeURIComponent(bindingId)}`,
      {
        method: 'PATCH',
        headers: writeHeaders('calendar-binding-update', etag),
        body: JSON.stringify({ status }),
      },
    ),

  syncConnection: (connectionId: string) =>
    request<{
      queued: boolean;
      enqueued: number;
      processed: number;
      skipped: Array<{ eventId: string; bindingId: string; reasonCode: string }>;
    }>(`/api/calendar/connections/${encodeURIComponent(connectionId)}/sync`, {
      method: 'POST',
    }),

  syncStatus: () =>
    request<PlatformCalendarSyncStatus>('/api/calendar/sync/status'),

  conflicts: () =>
    request<{ conflicts: PlatformCalendarConflict[] }>(
      '/api/calendar/sync/conflicts',
    ),

  resolveConflict: (
    conflictId: string,
    resolution: 'local' | 'external',
    etag?: string | null,
  ) =>
    request<{
      conflictId: string;
      state: string;
      resolution: string;
      eventId: string;
    }>(
      `/api/calendar/sync/conflicts/${encodeURIComponent(conflictId)}/resolve`,
      {
        method: 'POST',
        headers: writeHeaders('calendar-conflict-resolve', etag),
        body: JSON.stringify({ resolution }),
      },
    ),
};
