import type { PlatformCalendar } from '../../api/calendarApi';
import { CalendarSharingPanel } from './CalendarSharingPanel';

interface CalendarPageSharingNoticeProps {
  sharingOpen: boolean;
  canWrite: boolean;
  calendars: PlatformCalendar[];
  onCloseSharing: () => void;
  liveNotice: string;
}

export function CalendarPageSharingNotice({
  sharingOpen,
  canWrite,
  calendars,
  onCloseSharing,
  liveNotice,
}: CalendarPageSharingNoticeProps) {
  return (
    <>
      {sharingOpen && canWrite && (
        <CalendarSharingPanel calendars={calendars} onClose={onCloseSharing} />
      )}
      <div
        className={liveNotice ? 'notice' : 'sr-only'}
        role="status"
        aria-live="polite"
      >
        {liveNotice}
      </div>
    </>
  );
}
