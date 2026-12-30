import { useEffect, useMemo, useRef, useState } from 'react';
import {
  calendarApi,
  type PlatformCalendarEntriesQuery,
  type PlatformCalendarEntriesResponse,
  type PlatformCalendarEntry,
} from '../../api/calendarApi';
import { errorState, type ErrorState } from '../../components/shared/Feedback';

interface CalendarPageEntriesOptions {
  alive: { current: boolean };
  queryReady: boolean;
  entriesParams: PlatformCalendarEntriesQuery;
  displayTimeZone: string;
  displayZone: string;
  setDisplayZone: (zone: string) => void;
}

export function useCalendarPageEntries({
  alive,
  queryReady,
  entriesParams,
  displayTimeZone,
  displayZone,
  setDisplayZone,
}: CalendarPageEntriesOptions) {
  const queryKey = useMemo(
    () => JSON.stringify({ query: entriesParams, displayTimeZone }),
    [displayTimeZone, entriesParams],
  );
  const paramsRef = useRef(entriesParams);
  paramsRef.current = entriesParams;

  const [entriesData, setEntriesData] =
    useState<PlatformCalendarEntriesResponse | null>(null);
  const [loadedQueryKey, setLoadedQueryKey] = useState<string | null>(null);
  const [extraEntries, setExtraEntries] = useState<PlatformCalendarEntry[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [entriesError, setEntriesError] = useState<ErrorState | null>(null);
  const [entriesBusy, setEntriesBusy] = useState(false);
  const [moreBusy, setMoreBusy] = useState(false);
  const [moreError, setMoreError] = useState<ErrorState | null>(null);
  const [entriesReloadToken, setEntriesReloadToken] = useState(0);
  const entriesRequest = useRef(0);
  const lastQueryKey = useRef<string>('');

  useEffect(() => {
    const id = ++entriesRequest.current;
    setEntriesError(null);
    setMoreError(null);
    setMoreBusy(false);
    setExtraEntries([]);
    setNextCursor(null);
    if (!queryReady) {
      setEntriesData(null);
      setEntriesBusy(false);
      lastQueryKey.current = queryKey;
      return;
    }
    const queryChanged = lastQueryKey.current !== queryKey;
    lastQueryKey.current = queryKey;
    if (queryChanged) {
      setEntriesData(null);
    }
    setEntriesBusy(true);
    calendarApi
      .entries(paramsRef.current)
      .then((response) => {
        if (!alive.current || id !== entriesRequest.current) {
          return;
        }
        setEntriesData(response);
        setLoadedQueryKey(queryKey);
        setExtraEntries([]);
        setNextCursor(response.nextCursor ?? null);
        setEntriesBusy(false);
        if (
          response.displayTimeZone &&
          response.displayTimeZone !== displayZone
        ) {
          setDisplayZone(response.displayTimeZone);
        }
      })
      .catch((cause: unknown) => {
        if (!alive.current || id !== entriesRequest.current) {
          return;
        }
        setEntriesError(
          errorState(cause, () =>
            setEntriesReloadToken((value) => value + 1),
          ),
        );
        setEntriesBusy(false);
      });
  }, [
    alive,
    displayZone,
    entriesReloadToken,
    queryKey,
    queryReady,
    setDisplayZone,
  ]);

  const reloadEntries = () => {
    setEntriesReloadToken((value) => value + 1);
  };

  const allEntries = useMemo(() => {
    const seen = new Set<string>();
    const combined: PlatformCalendarEntry[] = [];
    for (const entry of [...(entriesData?.entries ?? []), ...extraEntries]) {
      if (!seen.has(entry.entryId)) {
        seen.add(entry.entryId);
        combined.push(entry);
      }
    }
    return combined;
  }, [entriesData, extraEntries]);

  async function loadMoreEntries() {
    if (!nextCursor || moreBusy) {
      return;
    }
    setMoreBusy(true);
    setMoreError(null);
    const queryId = entriesRequest.current;
    try {
      const response = await calendarApi.entries({
        ...paramsRef.current,
        cursor: nextCursor,
      });
      if (!alive.current || entriesRequest.current !== queryId) {
        return;
      }
      setExtraEntries((current) => [...current, ...response.entries]);
      setNextCursor(response.nextCursor ?? null);
    } catch (cause) {
      if (!alive.current || entriesRequest.current !== queryId) {
        return;
      }
      setMoreError(errorState(cause));
    } finally {
      if (alive.current && entriesRequest.current === queryId) {
        setMoreBusy(false);
      }
    }
  }

  return {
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
  };
}
