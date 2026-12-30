import type { PlatformCalendar, PlatformCalendarEntry } from '../../api/calendarApi';
import { CalendarEventForm } from './CalendarEventForm';

interface CalendarPageEventFormsProps {
  creating: boolean;
  editingEntry: PlatformCalendarEntry | null;
  calendars: PlatformCalendar[];
  displayTimeZone: string;
  onCloseCreate: () => void;
  onSavedCreate: (message: string) => void;
  onCloseEdit: () => void;
  onSavedEdit: (message: string) => void;
}

export function CalendarPageEventForms({
  creating,
  editingEntry,
  calendars,
  displayTimeZone,
  onCloseCreate,
  onSavedCreate,
  onCloseEdit,
  onSavedEdit,
}: CalendarPageEventFormsProps) {
  return (
    <>
      {creating && (
        <CalendarEventForm
          mode="create"
          calendars={calendars}
          displayTimeZone={displayTimeZone}
          onClose={onCloseCreate}
          onSaved={onSavedCreate}
        />
      )}
      {editingEntry && (
        <CalendarEventForm
          mode="edit"
          calendars={calendars}
          displayTimeZone={displayTimeZone}
          entry={editingEntry}
          onClose={onCloseEdit}
          onSaved={onSavedEdit}
        />
      )}
    </>
  );
}
