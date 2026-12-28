export type CalendarSourceType =
  | 'native_event'
  | 'commitment'
  | 'work_item'
  | 'decision'
  | 'reservation'
  | 'automation_trigger'
  | 'project_milestone'
  | 'project_deliverable'
  | 'approval_deadline'
  | 'report_schedule';

export type CalendarEntryAction =
  | 'open'
  | 'edit_in_calendar'
  | 'edit_in_owner'
  | 'fulfill_commitment'
  | 'cancel_commitment'
  | 'complete_work_item'
  | 'cancel_work_item'
  | 'assign_work_item'
  | 'decide'
  | 'confirm_reservation'
  | 'move_reservation'
  | 'cancel_reservation'
  | 'fulfill_reservation'
  | 'mark_no_show'
  | 'retry_trigger'
  | 'toggle_trigger';

export type PlatformCalendarEntrySource = {
  sourceType: CalendarSourceType | string;
  sourceId: string;
  calendarId?: string;
  reservationSetId?: string;
  operationId?: string;
  projectId?: string;
  resourceId?: string;
};

export type PlatformCalendarEntry = {
  entryId: string;
  entryType: CalendarSourceType | string;
  source: PlatformCalendarEntrySource;
  title: string;
  startAt?: string;
  endAt?: string;
  pointInTime: boolean;
  allDay: boolean;
  startDate?: string;
  endDateExclusive?: string;
  timeZone: string;
  status: string;
  category: string;
  visibility: string;
  deepLink?: string;
  editableInCalendar: boolean;
  allowedActions: CalendarEntryAction[] | string[];
  sourceVersion?: number;
};

export type PlatformCalendarSourceStatus = {
  source: CalendarSourceType | string;
  status: 'ok' | 'forbidden' | 'unavailable' | 'truncated' | string;
  count: number;
  reasonCode?: string;
};

export type PlatformCalendarEntriesResponse = {
  asOf: string;
  generatedAt: string;
  displayTimeZone: string;
  range: { from: string; to: string };
  entries: PlatformCalendarEntry[];
  nextCursor?: string | null;
  truncated: boolean;
  sourceStatus: PlatformCalendarSourceStatus[];
};

export type PlatformCalendar = {
  calendarId: string;
  organizationId: string;
  scope: 'personal' | 'project' | 'organization' | string;
  ownerUserId?: string | null;
  projectId?: string | null;
  name: string;
  description?: string | null;
  timeZone: string;
  status: 'active' | 'archived' | string;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type PlatformCalendarRecurrence = {
  frequency: 'DAILY' | 'WEEKLY' | string;
  interval: number;
  byDay: string[];
  count?: number | null;
  until?: string | null;
};

export type PlatformCalendarRecurrenceInput = {
  frequency: 'DAILY' | 'WEEKLY';
  interval: number;
  byDay: string[];
  count?: number | null;
  until?: string | null;
};

export type PlatformCalendarOccurrenceException = {
  occurrenceKey: string;
  action: string;
  allDay?: boolean | null;
  startAt?: string | null;
  endAt?: string | null;
  startDate?: string | null;
  endDateExclusive?: string | null;
  title?: string | null;
  description?: string | null;
  location?: string | null;
  meetingUrl?: string | null;
  reminders?: PlatformCalendarReminder[] | null;
};

export type PlatformCalendarParticipant = {
  userId: string;
  role: 'organizer' | 'attendee' | string;
  response: 'pending' | 'accepted' | 'tentative' | 'declined' | string;
};

export type PlatformCalendarReminder = {
  minutesBefore: number;
  method: 'display' | string;
};

export type PlatformCalendarEvent = {
  eventId: string;
  calendarId: string;
  organizationId: string;
  organizerUserId: string;
  title: string;
  description?: string | null;
  location?: string | null;
  meetingUrl?: string | null;
  visibility: string;
  status: string;
  allDay: boolean;
  startAt?: string | null;
  endAt?: string | null;
  startDate?: string | null;
  endDateExclusive?: string | null;
  timeZone: string;
  recurrence?: PlatformCalendarRecurrence | null;
  exceptions: PlatformCalendarOccurrenceException[];
  participants: PlatformCalendarParticipant[];
  reminders: PlatformCalendarReminder[];
  sequence: number;
  version: number;
  createdAt: string;
  updatedAt: string;
  cancelledAt?: string | null;
};

export type PlatformCalendarEventBusy = {
  eventId: string;
  calendarId: string;
  visibility: 'busy' | string;
  status: string;
  allDay: boolean;
  startAt?: string | null;
  endAt?: string | null;
  startDate?: string | null;
  endDateExclusive?: string | null;
  timeZone: string;
  sequence: number;
  version: number;
  updatedAt: string;
  cancelledAt?: string | null;
};

export type PlatformCalendarEventResponse =
  | PlatformCalendarEvent
  | PlatformCalendarEventBusy;

export type PlatformCalendarEventInput = {
  calendarId?: string;
  title?: string;
  description?: string | null;
  location?: string | null;
  meetingUrl?: string | null;
  visibility?: 'default' | 'private' | string;
  status?: 'confirmed' | 'tentative' | string;
  allDay?: boolean;
  startAt?: string;
  endAt?: string;
  startDate?: string;
  endDateExclusive?: string;
  timeZone?: string;
  recurrence?: PlatformCalendarRecurrenceInput | null;
  participants?: PlatformCalendarParticipant[];
  reminders?: PlatformCalendarReminder[];
};

export type PlatformCalendarOccurrenceInput = {
  title?: string;
  description?: string | null;
  location?: string | null;
  meetingUrl?: string | null;
  allDay?: boolean;
  startAt?: string;
  endAt?: string;
  startDate?: string;
  endDateExclusive?: string;
  reminders?: PlatformCalendarReminder[] | null;
};

export type PlatformCalendarEntriesQuery = {
  from: string;
  to: string;
  timeZone?: string;
  sources?: string[];
  calendarIds?: string[];
  projectId?: string;
  operationId?: string;
  resourceId?: string;
  includeCancelled?: boolean;
  asOf?: string;
  limit?: number;
  cursor?: string;
};

export type PlatformCalendarFeed = {
  feedId: string;
  calendarId: string;
  organizationId: string;
  scope: string;
  publisherUserId: string;
  fields: string[];
  status: 'active' | 'revoked' | string;
  tokenVersion: number;
  createdAt: string;
  rotatedAt?: string | null;
  revokedAt?: string | null;
  updatedAt: string;
  version: number;
  feedUrl?: string | null;
};

export type PlatformCalendarFeedPreviewEntry = {
  eventId: string;
  title: string;
  allDay: boolean;
  startAt?: string | null;
  endAt?: string | null;
  startDate?: string | null;
  endDateExclusive?: string | null;
  timeZone: string;
  status: string;
  sequence: number;
  description?: string | null;
  location?: string | null;
  reminders?: number[] | null;
};

export type PlatformCalendarFeedPreview = {
  calendarId: string;
  from: string;
  to: string;
  fields: string[];
  entries: PlatformCalendarFeedPreviewEntry[];
  excludedPrivateCount: number;
  entryCount: number;
  truncated: boolean;
  warnings: string[];
};

export type PlatformCalendarConnection = {
  connectionId: string;
  provider: string;
  ownerType: string;
  ownerUserId: string;
  status: string;
  grantedScopes: string[];
  accountLabel?: string | null;
  createdAt: string;
  updatedAt: string;
  revokedAt?: string | null;
  version: number;
};

export type PlatformCalendarBinding = {
  bindingId: string;
  connectionId: string;
  calendarId: string;
  direction: string;
  status: string;
  externalCalendarId: string;
  lastSuccessAt?: string | null;
  lastErrorCode?: string | null;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type PlatformCalendarGoogleStart = {
  authorizationUrl: string;
  state: string;
  codeChallenge: string;
  codeChallengeMethod: string;
  scopes: string[];
  consentText: string;
  returnRoute: string;
};

export type PlatformCalendarSyncBindingStatus = {
  bindingId: string;
  calendarId: string;
  direction: string;
  status: string;
  externalCalendarId: string;
  lastSuccessAt?: string | null;
  lastErrorCode?: string | null;
  pendingCount: number;
  unknownCount: number;
  failedCount: number;
  conflictCount: number;
  skippedUnsupportedCount: number;
  version: number;
};

export type PlatformCalendarSyncStatus = {
  connections: Array<
    PlatformCalendarConnection & {
      bindings: PlatformCalendarSyncBindingStatus[];
    }
  >;
};

export type PlatformCalendarConflict = {
  conflictId: string;
  connectionId: string;
  bindingId: string;
  eventId: string;
  fields: string[];
  localVersion: number;
  externalEtag?: string | null;
  state: string;
  version: number;
  createdAt: string;
  updatedAt: string;
};
