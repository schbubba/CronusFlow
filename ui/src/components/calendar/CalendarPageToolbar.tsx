import { Link } from 'react-router-dom';
import {
  CALENDAR_VIEWS,
  isValidDateKey,
  shiftDateForView,
  todayDateKey,
  type CalendarView,
} from '../../lib/calendarDates';
import { VIEW_LABELS, type UpdateCalendarParams } from './calendarPageModel';

interface CalendarPageToolbarProps {
  view: CalendarView;
  dateKey: string;
  displayTimeZone: string;
  rangeSummary: string;
  entriesBusy: boolean;
  calendarsBusy: boolean;
  filtersOpen: boolean;
  allEntriesCount: number;
  onRefresh: () => void;
  onToggleFilters: () => void;
  updateParams: UpdateCalendarParams;
}

export function CalendarPageToolbar({
  view,
  dateKey,
  displayTimeZone,
  rangeSummary,
  entriesBusy,
  calendarsBusy,
  filtersOpen,
  allEntriesCount,
  onRefresh,
  onToggleFilters,
  updateParams,
}: CalendarPageToolbarProps) {
  return (
    <div className="calendar-toolbar card">
      <div className="calendar-toolbar-row">
        <div
          className="calendar-view-tabs"
          role="group"
          aria-label="Calendar view"
        >
          {CALENDAR_VIEWS.map((item) => (
            <button
              key={item}
              type="button"
              className={view === item ? 'primary' : ''}
              aria-pressed={view === item}
              onClick={() => updateParams({ view: item })}
            >
              {VIEW_LABELS[item]}
            </button>
          ))}
        </div>
        <div className="calendar-date-nav">
          <button
            type="button"
            onClick={onRefresh}
            disabled={entriesBusy || calendarsBusy}
            aria-busy={entriesBusy || undefined}
          >
            {entriesBusy ? 'Refreshing…' : 'Refresh'}
          </button>
          <button
            type="button"
            onClick={() =>
              updateParams({ date: todayDateKey(displayTimeZone) })
            }
          >
            Today
          </button>
          <button
            type="button"
            aria-label={`Previous ${view}`}
            onClick={() =>
              updateParams({
                date: shiftDateForView(view, dateKey, -1),
              })
            }
          >
            Previous
          </button>
          <button
            type="button"
            aria-label={`Next ${view}`}
            onClick={() =>
              updateParams({
                date: shiftDateForView(view, dateKey, 1),
              })
            }
          >
            Next
          </button>
          <label className="calendar-date-input" htmlFor="calendar-date">
            Date
          </label>
          <input
            id="calendar-date"
            type="date"
            value={dateKey}
            onChange={(changeEvent) => {
              if (isValidDateKey(changeEvent.target.value)) {
                updateParams({ date: changeEvent.target.value });
              }
            }}
          />
          <button
            type="button"
            className="calendar-filters-toggle"
            aria-expanded={filtersOpen}
            aria-controls="calendar-filters"
            onClick={onToggleFilters}
          >
            Filters
          </button>
        </div>
      </div>
      <p className="calendar-range-summary" aria-live="polite">
        Showing {rangeSummary}. {allEntriesCount}{' '}
        {allEntriesCount === 1 ? 'entry' : 'entries'}.
        {entriesBusy ? ' Refreshing…' : ''}
      </p>
      <p className="calendar-display-zone small muted">
        Display time zone: <strong>{displayTimeZone}</strong>.{' '}
        <Link to="/settings">Change in settings</Link>
      </p>
    </div>
  );
}
