import type { PlatformCalendar } from '../../api/calendarApi';
import { ErrorNotice } from '../../components/shared/Feedback';
import { CalendarSharingFeedsPanel } from './CalendarSharingFeedsPanel';
import { CalendarSharingSyncPanel } from './CalendarSharingSyncPanel';
import { useCalendarSharingState } from './calendarSharingState';

interface CalendarSharingPanelProps {
  calendars: PlatformCalendar[];
  onClose: () => void;
}

export function CalendarSharingPanel({
  calendars,
  onClose,
}: CalendarSharingPanelProps) {
  const sharing = useCalendarSharingState(calendars);

  return (
    <section className="card calendar-sharing" role="dialog" aria-label="Sharing and sync">
      <div className="section-header">
        <h2>Sharing and sync</h2>
        <button type="button" onClick={onClose}>
          Close
        </button>
      </div>
      {sharing.error && (
        <ErrorNotice error={sharing.error} title="Sharing request failed" />
      )}
      {sharing.notice && (
        <p className="notice" role="status">
          {sharing.notice}
        </p>
      )}

      <CalendarSharingFeedsPanel calendars={calendars} sharing={sharing} />
      <CalendarSharingSyncPanel sharing={sharing} />
    </section>
  );
}
