import type { CalendarView } from './calendarDateArithmetic';

export type { CalendarView } from './calendarDateArithmetic';

export const CALENDAR_VIEWS: CalendarView[] = [
  'day',
  'week',
  'month',
  'agenda',
];

export const OPERATIONAL_SOURCE_TYPES = [
  'commitment',
  'work_item',
  'decision',
  'reservation',
  'automation_trigger',
] as const;

export const OVERLAY_SOURCE_TYPES = [
  'project_milestone',
  'project_deliverable',
  'approval_deadline',
  'report_schedule',
] as const;

export const DEFAULT_SOURCE_TYPES = [
  'native_event',
  ...OPERATIONAL_SOURCE_TYPES,
] as const;

export const ALL_SOURCE_TYPES = [
  ...DEFAULT_SOURCE_TYPES,
  ...OVERLAY_SOURCE_TYPES,
] as const;

export {
  addDaysKey,
  browserTimeZone,
  dateKeyInZone,
  dateKeyStartUtc,
  isValidDateKey,
  isValidTimeZone,
  monthGridStartKey,
  monthStartKey,
  rangeForView,
  shiftDateForView,
  startOfWeekKey,
  todayDateKey,
  utcToZonedDateTimeInput,
  zonedDateTimeInputToUtcIso,
  zonedDateTimeToUtc,
  zonedParts,
} from './calendarDateArithmetic';

export {
  formatDateKey,
  formatEntryWhen,
  formatTime,
  formatTimestampInZone,
} from './calendarDateFormatting';

export {
  defaultEventTimes,
  entriesOnDateKey,
  entryOccursOnDateKey,
  entryStartInstant,
  occurrenceKeyForEntry,
  safeHttpUrl,
  sortEntries,
} from './calendarDateEntries';
