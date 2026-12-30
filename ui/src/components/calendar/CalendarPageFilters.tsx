import type { FormEvent } from 'react';
import type {
  PlatformCalendar,
  PlatformCalendarEntriesResponse,
} from '../../api/calendarApi';
import { sourceLabel, statusLabel } from './calendarDisplay';
import type {
  OPERATIONAL_SOURCE_OPTIONS,
  OVERLAY_SOURCE_OPTIONS,
} from './calendarDisplay';
import type { UpdateCalendarParams } from './calendarPageModel';

interface CalendarPageFiltersProps {
  filtersOpen: boolean;
  myCalendars: PlatformCalendar[];
  sharedCalendars: PlatformCalendar[];
  selectedCalendarIds: string[];
  toggleCalendar: (calendarId: string) => void;
  availableOperationalOptions: Array<(typeof OPERATIONAL_SOURCE_OPTIONS)[number]>;
  operationalSources: string[];
  toggleOperationalSource: (sourceType: string) => void;
  availableOverlayOptions: Array<(typeof OVERLAY_SOURCE_OPTIONS)[number]>;
  overlaySources: string[];
  toggleOverlaySource: (sourceType: string) => void;
  projectId: string;
  operationId: string;
  resourceId: string;
  handleOwnerFilterSubmit: (formEvent: FormEvent<HTMLFormElement>) => void;
  ownerChips: Array<{ key: string; label: string }>;
  searchParams: URLSearchParams;
  updateParams: UpdateCalendarParams;
  entriesData: PlatformCalendarEntriesResponse | null;
}

export function CalendarPageFilters({
  filtersOpen,
  myCalendars,
  sharedCalendars,
  selectedCalendarIds,
  toggleCalendar,
  availableOperationalOptions,
  operationalSources,
  toggleOperationalSource,
  availableOverlayOptions,
  overlaySources,
  toggleOverlaySource,
  projectId,
  operationId,
  resourceId,
  handleOwnerFilterSubmit,
  ownerChips,
  searchParams,
  updateParams,
  entriesData,
}: CalendarPageFiltersProps) {
  return (
    <aside
      className="card calendar-filters"
      id="calendar-filters"
      data-open={filtersOpen ? 'true' : 'false'}
      aria-label="Calendar filters"
    >
      <div className="calendar-filters-header">
        <h2>Filters</h2>
      </div>
      <details className="calendar-filter-group" open>
        <summary>My calendars</summary>
        {myCalendars.length === 0 ? (
          <p className="small muted">No personal calendars.</p>
        ) : (
          <ul className="calendar-check-list">
            {myCalendars.map((calendar) => (
              <li key={calendar.calendarId}>
                <label>
                  <input
                    type="checkbox"
                    checked={selectedCalendarIds.includes(
                      calendar.calendarId,
                    )}
                    onChange={() => toggleCalendar(calendar.calendarId)}
                  />
                  {calendar.name}
                  {calendar.status === 'archived' ? ' (archived)' : ''}
                </label>
              </li>
            ))}
          </ul>
        )}
      </details>
      <details className="calendar-filter-group" open>
        <summary>Shared calendars</summary>
        {sharedCalendars.length === 0 ? (
          <p className="small muted">No shared calendars.</p>
        ) : (
          <ul className="calendar-check-list">
            {sharedCalendars.map((calendar) => (
              <li key={calendar.calendarId}>
                <label>
                  <input
                    type="checkbox"
                    checked={selectedCalendarIds.includes(
                      calendar.calendarId,
                    )}
                    onChange={() => toggleCalendar(calendar.calendarId)}
                  />
                  {calendar.name}
                  {calendar.status === 'archived' ? ' (archived)' : ''}
                </label>
              </li>
            ))}
          </ul>
        )}
      </details>
      {availableOperationalOptions.length > 0 && (
        <fieldset className="calendar-filter-group">
          <legend>Operational overlays</legend>
          <ul className="calendar-check-list">
            {availableOperationalOptions.map((option) => (
              <li key={option.type}>
                <label>
                  <input
                    type="checkbox"
                    checked={operationalSources.includes(option.type)}
                    onChange={() => toggleOperationalSource(option.type)}
                  />
                  {option.label}
                </label>
              </li>
            ))}
          </ul>
        </fieldset>
      )}
      {availableOverlayOptions.length > 0 && (
        <fieldset className="calendar-filter-group">
          <legend>Dated overlays (read-only)</legend>
          <ul className="calendar-check-list">
            {availableOverlayOptions.map((option) => (
              <li key={option.type}>
                <label>
                  <input
                    type="checkbox"
                    checked={overlaySources.includes(option.type)}
                    onChange={() => toggleOverlaySource(option.type)}
                  />
                  {option.label}
                </label>
              </li>
            ))}
          </ul>
        </fieldset>
      )}
      <form
        className="calendar-owner-filters"
        key={`${projectId}|${operationId}|${resourceId}`}
        onSubmit={handleOwnerFilterSubmit}
      >
        <h3>Owner filters</h3>
        <div className="field">
          <label htmlFor="calendar-filter-project">Project ID</label>
          <input
            id="calendar-filter-project"
            name="projectId"
            defaultValue={projectId}
          />
        </div>
        <div className="field">
          <label htmlFor="calendar-filter-operation">
            Operation ID
          </label>
          <input
            id="calendar-filter-operation"
            name="operationId"
            defaultValue={operationId}
          />
        </div>
        <div className="field">
          <label htmlFor="calendar-filter-resource">Resource ID</label>
          <input
            id="calendar-filter-resource"
            name="resourceId"
            defaultValue={resourceId}
          />
        </div>
        <button type="submit">Apply owner filters</button>
      </form>
      {ownerChips.length > 0 && (
        <ul
          className="calendar-active-filters"
          aria-label="Active owner filters"
        >
          {ownerChips.map((chip) => (
            <li key={chip.key} className="calendar-filter-chip">
              <span>
                {chip.label}: {searchParams.get(chip.key)}
              </span>
              <button
                type="button"
                aria-label={`Clear ${chip.label} filter`}
                onClick={() => updateParams({ [chip.key]: null })}
              >
                Clear
              </button>
            </li>
          ))}
        </ul>
      )}
      {entriesData && entriesData.sourceStatus.length > 0 && (
        <div className="calendar-source-status">
          <h3>Source status</h3>
          <ul>
            {entriesData.sourceStatus.map((item) => (
              <li key={item.source}>
                <span>
                  {sourceLabel(item.source)}: {statusLabel(item.status)}{' '}
                  ({item.count})
                </span>
              </li>
            ))}
          </ul>
        </div>
      )}
    </aside>
  );
}
