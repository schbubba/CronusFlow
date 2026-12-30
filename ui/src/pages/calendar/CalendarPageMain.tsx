import type {
  PlatformCalendarEntriesResponse,
  PlatformCalendarEntry,
} from '../../api/calendarApi';
import { EmptyState, ErrorNotice, LoadingState, type ErrorState } from '../../components/shared/Feedback';
import type { CalendarView } from '../../lib/calendarDates';
import { CalendarViews } from './CalendarViews';
import type { UpdateCalendarParams } from './calendarPageModel';

interface CalendarPageMainProps {
  entriesError: ErrorState | null;
  onReloadEntries: () => void;
  queryReady: boolean;
  calendarsLoaded: boolean;
  entriesBusy: boolean;
  entriesData: PlatformCalendarEntriesResponse | null;
  allEntries: PlatformCalendarEntry[];
  view: CalendarView;
  dateKey: string;
  range: { startDateKey: string; dayKeys: string[] };
  displayTimeZone: string;
  selectedEntryId: string | null;
  updateParams: UpdateCalendarParams;
  onEscapeToAgenda: () => void;
  moreError: ErrorState | null;
  nextCursor: string | null;
  moreBusy: boolean;
  onLoadMore: () => void | Promise<void>;
}

export function CalendarPageMain({
  entriesError,
  onReloadEntries,
  queryReady,
  calendarsLoaded,
  entriesBusy,
  entriesData,
  allEntries,
  view,
  dateKey,
  range,
  displayTimeZone,
  selectedEntryId,
  updateParams,
  onEscapeToAgenda,
  moreError,
  nextCursor,
  moreBusy,
  onLoadMore,
}: CalendarPageMainProps) {
  return (
    <div className="calendar-main">
      {entriesError && (
        <ErrorNotice
          error={entriesError}
          title="Could not load calendar entries"
          onRetry={onReloadEntries}
        />
      )}
      {!queryReady && calendarsLoaded && (
        <EmptyState>
          Select at least one source or calendar to show entries.
        </EmptyState>
      )}
      {queryReady && entriesBusy && !entriesData && (
        <LoadingState label="Loading calendar entries…" />
      )}
      {entriesData && (
        <>
          <CalendarViews
            entries={allEntries}
            view={view}
            selectedDateKey={dateKey}
            dayKeys={range.dayKeys}
            startDateKey={range.startDateKey}
            displayTimeZone={displayTimeZone}
            selectedEntryId={selectedEntryId}
            onSelectEntry={(entryId) =>
              updateParams({ entry: entryId, event: null })
            }
            onSelectDate={(nextDate) =>
              updateParams({ date: nextDate })
            }
            onEscapeToAgenda={onEscapeToAgenda}
          />
          {moreError && <ErrorNotice error={moreError} />}
          {nextCursor && (
            <div className="actions calendar-load-more">
              <button
                type="button"
                disabled={moreBusy}
                aria-busy={moreBusy || undefined}
                onClick={() => void onLoadMore()}
              >
                {moreBusy ? 'Loading more…' : 'Load more entries'}
              </button>
            </div>
          )}
        </>
      )}
    </div>
  );
}
