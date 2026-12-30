import type { PlatformCalendarEntry } from '../../api/calendarApi';
import { ErrorNotice, LoadingState, type ErrorState } from '../../components/shared/Feedback';
import { CalendarDetailPanel } from './CalendarDetailPanel';

interface CalendarPageDetailProps {
  panelEntry: PlatformCalendarEntry | null;
  panelLoading: boolean;
  externalEventError: ErrorState | null;
  displayTimeZone: string;
  canWrite: boolean;
  onClose: () => void;
  onEdit: (entry: PlatformCalendarEntry) => void;
  onRefreshAfterAction: (message: string) => void;
  onRefresh: () => void;
}

export function CalendarPageDetail({
  panelEntry,
  panelLoading,
  externalEventError,
  displayTimeZone,
  canWrite,
  onClose,
  onEdit,
  onRefreshAfterAction,
  onRefresh,
}: CalendarPageDetailProps) {
  return (
    <div className="calendar-detail-column">
      {panelLoading ? (
        <aside
          className="card calendar-detail"
          id="calendar-detail-panel"
          aria-label="Entry details"
        >
          <div className="calendar-detail-header">
            <h2>Entry details</h2>
            <button type="button" onClick={onClose}>
              Close
            </button>
          </div>
          <LoadingState label="Loading event…" />
        </aside>
      ) : externalEventError && !panelEntry ? (
        <aside
          className="card calendar-detail"
          id="calendar-detail-panel"
          aria-label="Entry details"
        >
          <div className="calendar-detail-header">
            <h2>Entry details</h2>
            <button type="button" onClick={onClose}>
              Close
            </button>
          </div>
          <ErrorNotice
            error={externalEventError}
            title="Could not load event"
          />
        </aside>
      ) : (
        <CalendarDetailPanel
          entry={panelEntry}
          displayTimeZone={displayTimeZone}
          canWrite={canWrite}
          onClose={onClose}
          onEdit={onEdit}
          onActionDone={onRefreshAfterAction}
          onRefresh={onRefresh}
        />
      )}
    </div>
  );
}
