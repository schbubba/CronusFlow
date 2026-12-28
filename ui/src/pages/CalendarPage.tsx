import { useEffect, useMemo, useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import {
  calendarApi,
  type PlatformCalendarEntriesQuery,
  type PlatformCalendarEntry,
} from '../api/calendarApi';
import { PermissionDenied } from '../components/Feedback';
import {
  CALENDAR_VIEWS,
  DEFAULT_SOURCE_TYPES,
  browserTimeZone,
  isValidDateKey,
  rangeForView,
  todayDateKey,
  type CalendarView,
} from '../lib/calendarDates';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useAlive, useAsyncLoad } from '../lib/useAsyncLoad';
import { CalendarPageDetail } from './calendar/CalendarPageDetail';
import { CalendarPageEventForms } from './calendar/CalendarPageEventForms';
import { CalendarPageFilters } from './calendar/CalendarPageFilters';
import { CalendarPageHeader } from './calendar/CalendarPageHeader';
import { CalendarPageMain } from './calendar/CalendarPageMain';
import { CalendarPageSharingNotice } from './calendar/CalendarPageSharingNotice';
import { CalendarPageStatus } from './calendar/CalendarPageStatus';
import { CalendarPageToolbar } from './calendar/CalendarPageToolbar';
import {
  OPERATIONAL_SOURCE_OPTIONS,
  OVERLAY_SOURCE_OPTIONS,
  partialResultMessage,
} from './calendar/calendarDisplay';
import { useCalendarPageEntries } from './calendar/calendarPageEntries';
import { useCalendarPageExternalEvent } from './calendar/calendarPageExternalEvent';
import {
  defaultCalendarView,
  entryFromExternalEvent,
  isOperationalSource,
  ownerChipsForSearch,
  rangeSummaryForView,
  splitCalendars,
  submitOwnerFilters,
} from './calendar/calendarPageModel';

export function CalendarPage() {
  return (
    <SessionPermissionsBoundary>
      <CalendarContent />
    </SessionPermissionsBoundary>
  );
}

function CalendarContent() {
  const { can, identity } = useSessionPermissions();
  const canRead = can('calendar.read');
  const canWrite = can('calendar.write');
  const [searchParams, setSearchParams] = useSearchParams();
  const alive = useAlive();

  const defaultViewRef = useRef<CalendarView>(defaultCalendarView());
  const rawView = searchParams.get('view');
  const view: CalendarView = CALENDAR_VIEWS.includes(rawView as CalendarView)
    ? (rawView as CalendarView)
    : defaultViewRef.current;
  const rawDate = searchParams.get('date');
  const [displayZone, setDisplayZone] = useState(browserTimeZone);
  const dateKey = isValidDateKey(rawDate)
    ? rawDate
    : todayDateKey(displayZone);
  const displayTimeZone = displayZone;

  const [filtersOpen, setFiltersOpen] = useState(false);
  const [pendingAgendaFocus, setPendingAgendaFocus] = useState(false);
  const [creating, setCreating] = useState(false);
  const [editingEntry, setEditingEntry] =
    useState<PlatformCalendarEntry | null>(null);
  const [liveNotice, setLiveNotice] = useState('');
  const [sharingOpen, setSharingOpen] = useState(
    () => searchParams.get('tab') === 'connections',
  );

  const updateParams = (
    changes: Record<string, string | null>,
    options?: { replace?: boolean },
  ) => {
    const next = new URLSearchParams(searchParams);
    for (const [key, value] of Object.entries(changes)) {
      if (value === null || value === '') {
        next.delete(key);
      } else {
        next.set(key, value);
      }
    }
    setSearchParams(next, { replace: Boolean(options?.replace) });
  };

  const calendarsLoad = useAsyncLoad(
    () => calendarApi.calendars(),
    canRead,
  );
  const calendars = useMemo(
    () => calendarsLoad.data?.calendars ?? [],
    [calendarsLoad.data],
  );
  const activeCalendars = useMemo(
    () => calendars.filter((calendar) => calendar.status === 'active'),
    [calendars],
  );

  const sourcesParam = searchParams.get('sources');
  const availableOperationalOptions = useMemo(
    () =>
      OPERATIONAL_SOURCE_OPTIONS.filter((option) =>
        can(option.permission),
      ),
    [can],
  );
  const availableOperationalTypes = useMemo(
    () => availableOperationalOptions.map((option) => option.type as string),
    [availableOperationalOptions],
  );
  const availableOverlayOptions = useMemo(
    () =>
      OVERLAY_SOURCE_OPTIONS.filter((option) =>
        option.permissions.every((permission) => can(permission)),
      ),
    [can],
  );
  const availableOverlayTypes = useMemo(
    () => availableOverlayOptions.map((option) => option.type as string),
    [availableOverlayOptions],
  );
  const overlayPreferenceKey = 'storyforge.calendar.overlaySources';
  const readOverlayPreference = () => {
    try {
      if (typeof window === 'undefined') {
        return [];
      }
      const raw = window.localStorage.getItem(overlayPreferenceKey);
      const parsed: unknown = raw ? JSON.parse(raw) : [];
      return Array.isArray(parsed)
        ? parsed.filter((value): value is string => typeof value === 'string')
        : [];
    } catch {
      return [];
    }
  };
  const [storedOverlaySources, setStoredOverlaySources] = useState<string[]>(
    readOverlayPreference,
  );
  const overlaySources = useMemo(() => {
    const available = new Set(availableOverlayTypes);
    return storedOverlaySources.filter((value) => available.has(value));
  }, [availableOverlayTypes, storedOverlaySources]);
  const setOverlaySources = (next: string[]) => {
    const available = new Set(availableOverlayTypes);
    const filtered = next.filter((value) => available.has(value));
    setStoredOverlaySources(filtered);
    try {
      if (typeof window !== 'undefined') {
        window.localStorage.setItem(
          overlayPreferenceKey,
          JSON.stringify(filtered),
        );
      }
    } catch {
      // A storage failure must not block local overlay selection.
    }
  };
  const toggleOverlaySource = (sourceType: string) => {
    setOverlaySources(
      overlaySources.includes(sourceType)
        ? overlaySources.filter((item) => item !== sourceType)
        : [...overlaySources, sourceType],
    );
  };
  const operationalSources = useMemo<string[]>(() => {
    const available = new Set(availableOperationalTypes);
    if (sourcesParam === null) {
      return [...availableOperationalTypes];
    }
    if (sourcesParam === 'none') {
      return [];
    }
    return sourcesParam
      .split(',')
      .filter((value) => isOperationalSource(value) && available.has(value));
  }, [availableOperationalTypes, sourcesParam]);

  const setOperationalSources = (next: string[]) => {
    const all = availableOperationalTypes;
    const value =
      next.length === all.length && all.every((item) => next.includes(item))
        ? null
        : next.length === 0
          ? 'none'
          : next.join(',');
    updateParams({ sources: value });
  };

  const toggleOperationalSource = (sourceType: string) => {
    setOperationalSources(
      operationalSources.includes(sourceType)
        ? operationalSources.filter((item) => item !== sourceType)
        : [...operationalSources, sourceType],
    );
  };

  const calendarsParam = searchParams.get('calendars');
  const selectedCalendarIds = useMemo(() => {
    if (calendarsParam === null) {
      return calendars.map((calendar) => calendar.calendarId);
    }
    if (calendarsParam === 'none') {
      return [];
    }
    const wanted = new Set(calendarsParam.split(','));
    return calendars
      .filter((calendar) => wanted.has(calendar.calendarId))
      .map((calendar) => calendar.calendarId);
  }, [calendars, calendarsParam]);

  const calendarsLoaded = calendarsLoad.data !== null;
  useEffect(() => {
    if (
      !calendarsLoaded ||
      calendarsParam === null ||
      calendarsParam === 'none'
    ) {
      return;
    }
    const wanted = calendarsParam.split(',').filter(Boolean);
    if (
      wanted.length > 0 &&
      wanted.every(
        (id) => !calendars.some((calendar) => calendar.calendarId === id),
      )
    ) {
      const next = new URLSearchParams(searchParams);
      next.delete('calendars');
      setSearchParams(next, { replace: true });
    }
  }, [calendars, calendarsLoaded, calendarsParam, searchParams, setSearchParams]);

  const setCalendarSelection = (next: string[]) => {
    const allIds = calendars.map((calendar) => calendar.calendarId);
    const value =
      next.length === allIds.length &&
      allIds.every((id) => next.includes(id))
        ? null
        : next.length === 0
          ? 'none'
          : allIds.filter((id) => next.includes(id)).join(',') ||
            'none';
    updateParams({ calendars: value });
  };

  const toggleCalendar = (calendarId: string) => {
    const next = selectedCalendarIds.includes(calendarId)
      ? selectedCalendarIds.filter((id) => id !== calendarId)
      : [...selectedCalendarIds, calendarId];
    setCalendarSelection(next);
  };

  const projectId = searchParams.get('projectId') ?? '';
  const operationId = searchParams.get('operationId') ?? '';
  const resourceId = searchParams.get('resourceId') ?? '';

  const range = useMemo(
    () => rangeForView(view, dateKey, displayTimeZone),
    [dateKey, displayTimeZone, view],
  );

  const nativeSelected = selectedCalendarIds.length > 0;
  const effectiveSources = useMemo(() => {
    const list = [...operationalSources, ...overlaySources];
    if (nativeSelected) {
      list.push('native_event');
    }
    return list;
  }, [nativeSelected, operationalSources, overlaySources]);

  const queryReady =
    canRead && calendarsLoaded && effectiveSources.length > 0;

  const entriesParams = useMemo<PlatformCalendarEntriesQuery>(() => {
    const defaultSources = [...DEFAULT_SOURCE_TYPES] as string[];
    const sourcesValue =
      effectiveSources.length === defaultSources.length &&
      defaultSources.every((item) => effectiveSources.includes(item))
        ? undefined
        : effectiveSources;
    const calendarIdsValue =
      calendarsParam !== null && selectedCalendarIds.length > 0
        ? selectedCalendarIds
        : undefined;
    return {
      from: range.from.toISOString(),
      to: range.to.toISOString(),
      ...(sourcesValue ? { sources: sourcesValue } : {}),
      ...(calendarIdsValue ? { calendarIds: calendarIdsValue } : {}),
      ...(projectId ? { projectId } : {}),
      ...(operationId ? { operationId } : {}),
      ...(resourceId ? { resourceId } : {}),
      limit: 200,
    };
  }, [
    calendarsParam,
    effectiveSources,
    operationId,
    projectId,
    range.from,
    range.to,
    resourceId,
    selectedCalendarIds,
  ]);

  const {
    queryKey,
    entriesData,
    loadedQueryKey,
    allEntries,
    nextCursor,
    entriesError,
    entriesBusy,
    moreBusy,
    moreError,
    reloadEntries,
    loadMoreEntries,
  } = useCalendarPageEntries({
    alive,
    queryReady,
    entriesParams,
    displayTimeZone,
    displayZone,
    setDisplayZone,
  });

  const refreshCalendar = () => {
    reloadEntries();
    calendarsLoad.reload();
  };

  const refreshAfterAction = (message: string) => {
    setLiveNotice(message);
    refreshCalendar();
  };

  useEffect(() => {
    if (
      !pendingAgendaFocus ||
      view !== 'agenda' ||
      entriesBusy ||
      loadedQueryKey !== queryKey
    ) {
      return;
    }
    const heading = document.getElementById('calendar-agenda-heading');
    if (!heading) {
      return;
    }
    // Move focus once for the explicit Escape action; later data refreshes must
    // not pull focus back to the agenda heading.
    heading.focus();
    setPendingAgendaFocus(false);
  }, [
    entriesBusy,
    loadedQueryKey,
    pendingAgendaFocus,
    queryKey,
    view,
  ]);

  const selectedEntryId = searchParams.get('entry');
  const eventParam = searchParams.get('event');
  const selectedEntry = useMemo(
    () =>
      selectedEntryId
        ? allEntries.find((entry) => entry.entryId === selectedEntryId) ?? null
        : null,
    [allEntries, selectedEntryId],
  );

  const { externalEvent, externalEventBusy, externalEventError } =
    useCalendarPageExternalEvent({
      canRead,
      eventParam,
      selectedEntryId,
      allEntries,
      calendarsBusy: calendarsLoad.busy,
      entriesBusy,
      entriesData,
      entriesError,
      queryReady,
      searchParams,
      setSearchParams,
    });

  const panelEntry =
    selectedEntry ?? (externalEvent ? entryFromExternalEvent(externalEvent) : null);
  const showPanel = Boolean(selectedEntryId || eventParam);
  const panelLoading =
    !panelEntry &&
    (externalEventBusy ||
      (Boolean(selectedEntryId) && entriesBusy && !externalEventError));

  const partialMessage = entriesData
    ? partialResultMessage(entriesData)
    : null;
  const rangeSummary = rangeSummaryForView(view, dateKey, range);

  const { myCalendars, sharedCalendars } = splitCalendars(
    calendars,
    identity?.userId,
  );

  const closePanel = () => {
    updateParams({ entry: null, event: null });
  };

  const escapeToAgenda = () => {
    updateParams({ view: 'agenda' });
    setPendingAgendaFocus(true);
  };

  return (
    <>
      <CalendarPageHeader
        canWrite={canWrite}
        activeCalendarsCount={activeCalendars.length}
        onOpenSharing={() => setSharingOpen(true)}
        onCreate={() => setCreating(true)}
      />
      {!canRead ? (
        <PermissionDenied>
          The Calendar needs the calendar.read permission.
        </PermissionDenied>
      ) : (
        <>
          <CalendarPageSharingNotice
            sharingOpen={sharingOpen}
            canWrite={canWrite}
            calendars={calendars}
            onCloseSharing={() => {
              setSharingOpen(false);
              if (searchParams.get('tab') === 'connections') {
                updateParams({ tab: null }, { replace: true });
              }
            }}
            liveNotice={liveNotice}
          />
          <CalendarPageStatus
            error={calendarsLoad.error}
            busy={calendarsLoad.busy}
            hasData={Boolean(calendarsLoad.data)}
            onRetry={calendarsLoad.reload}
          />
          <CalendarPageToolbar
            view={view}
            dateKey={dateKey}
            displayTimeZone={displayTimeZone}
            rangeSummary={rangeSummary}
            entriesBusy={entriesBusy}
            calendarsBusy={calendarsLoad.busy}
            filtersOpen={filtersOpen}
            allEntriesCount={allEntries.length}
            onRefresh={refreshCalendar}
            onToggleFilters={() => setFiltersOpen((open) => !open)}
            updateParams={updateParams}
          />
          {partialMessage && (
            <p className="notice notice-warning" role="status">
              {partialMessage}
            </p>
          )}
          <div
            className={`calendar-layout${showPanel ? ' has-detail' : ''}`}
          >
            <CalendarPageFilters
              filtersOpen={filtersOpen}
              myCalendars={myCalendars}
              sharedCalendars={sharedCalendars}
              selectedCalendarIds={selectedCalendarIds}
              toggleCalendar={toggleCalendar}
              availableOperationalOptions={availableOperationalOptions}
              operationalSources={operationalSources}
              toggleOperationalSource={toggleOperationalSource}
              availableOverlayOptions={availableOverlayOptions}
              overlaySources={overlaySources}
              toggleOverlaySource={toggleOverlaySource}
              projectId={projectId}
              operationId={operationId}
              resourceId={resourceId}
              handleOwnerFilterSubmit={(formEvent) =>
                submitOwnerFilters(formEvent, updateParams)
              }
              ownerChips={ownerChipsForSearch(searchParams)}
              searchParams={searchParams}
              updateParams={updateParams}
              entriesData={entriesData}
            />
            <CalendarPageMain
              entriesError={entriesError}
              onReloadEntries={reloadEntries}
              queryReady={queryReady}
              calendarsLoaded={calendarsLoaded}
              entriesBusy={entriesBusy}
              entriesData={entriesData}
              allEntries={allEntries}
              view={view}
              dateKey={dateKey}
              range={range}
              displayTimeZone={displayTimeZone}
              selectedEntryId={selectedEntryId}
              updateParams={updateParams}
              onEscapeToAgenda={escapeToAgenda}
              moreError={moreError}
              nextCursor={nextCursor}
              moreBusy={moreBusy}
              onLoadMore={loadMoreEntries}
            />
            {showPanel && (
              <CalendarPageDetail
                panelEntry={panelEntry}
                panelLoading={panelLoading}
                externalEventError={externalEventError}
                displayTimeZone={displayTimeZone}
                canWrite={canWrite}
                onClose={closePanel}
                onEdit={(entry) => setEditingEntry(entry)}
                onRefreshAfterAction={refreshAfterAction}
                onRefresh={refreshCalendar}
              />
            )}
          </div>
          <CalendarPageEventForms
            creating={creating}
            editingEntry={editingEntry}
            calendars={calendars}
            displayTimeZone={displayTimeZone}
            onCloseCreate={() => setCreating(false)}
            onSavedCreate={(message) => {
              setCreating(false);
              refreshAfterAction(message);
            }}
            onCloseEdit={() => setEditingEntry(null)}
            onSavedEdit={(message) => {
              setEditingEntry(null);
              refreshAfterAction(message);
            }}
          />
        </>
      )}
    </>
  );
}
