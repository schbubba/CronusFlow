import { useEffect, useRef, useState } from 'react';
import {
  calendarApi,
  type PlatformCalendarEntriesResponse,
  type PlatformCalendarEntry,
  type PlatformCalendarEventResponse,
} from '../../api/calendarApi';
import { errorState, type ErrorState } from '../../components/shared/Feedback';

type SetSearchParams = (
  next: URLSearchParams,
  options?: { replace?: boolean },
) => void;

interface CalendarPageExternalEventOptions {
  canRead: boolean;
  eventParam: string | null;
  selectedEntryId: string | null;
  allEntries: PlatformCalendarEntry[];
  calendarsBusy: boolean;
  entriesBusy: boolean;
  entriesData: PlatformCalendarEntriesResponse | null;
  entriesError: ErrorState | null;
  queryReady: boolean;
  searchParams: URLSearchParams;
  setSearchParams: SetSearchParams;
}

export function useCalendarPageExternalEvent({
  canRead,
  eventParam,
  selectedEntryId,
  allEntries,
  calendarsBusy,
  entriesBusy,
  entriesData,
  entriesError,
  queryReady,
  searchParams,
  setSearchParams,
}: CalendarPageExternalEventOptions) {
  const [externalEvent, setExternalEvent] =
    useState<PlatformCalendarEventResponse | null>(null);
  const [externalEventBusy, setExternalEventBusy] = useState(false);
  const [externalEventError, setExternalEventError] =
    useState<ErrorState | null>(null);
  const [externalReloadToken, setExternalReloadToken] = useState(0);
  const fetchedEventRef = useRef<string | null>(null);

  useEffect(() => {
    if (!canRead || !eventParam || selectedEntryId) {
      if (!eventParam) {
        fetchedEventRef.current = null;
        setExternalEvent(null);
        setExternalEventBusy(false);
        setExternalEventError(null);
      }
      return;
    }
    const match = allEntries.find(
      (entry) =>
        entry.entryType === 'native_event' &&
        entry.source.sourceId === eventParam,
    );
    if (match) {
      const next = new URLSearchParams(searchParams);
      next.set('entry', match.entryId);
      next.delete('event');
      setSearchParams(next, { replace: true });
      return;
    }
    if (calendarsBusy || entriesBusy) {
      return;
    }
    if (queryReady && !entriesData && !entriesError) {
      return;
    }
    if (fetchedEventRef.current === eventParam) {
      return;
    }
    fetchedEventRef.current = eventParam;
    setExternalEvent(null);
    setExternalEventError(null);
    setExternalEventBusy(true);
    let active = true;
    calendarApi
      .event(eventParam)
      .then((response) => {
        if (!active) {
          return;
        }
        setExternalEvent(response.data);
        setExternalEventBusy(false);
      })
      .catch((cause: unknown) => {
        if (!active) {
          return;
        }
        setExternalEventError(
          errorState(cause, () => {
            fetchedEventRef.current = null;
            setExternalReloadToken((value) => value + 1);
          }),
        );
        setExternalEventBusy(false);
      });
    return () => {
      active = false;
    };
  }, [
    allEntries,
    canRead,
    calendarsBusy,
    entriesBusy,
    entriesData,
    entriesError,
    eventParam,
    externalReloadToken,
    queryReady,
    searchParams,
    selectedEntryId,
    setSearchParams,
  ]);

  return { externalEvent, externalEventBusy, externalEventError };
}
