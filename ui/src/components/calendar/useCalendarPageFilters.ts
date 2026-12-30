import { useEffect, useMemo, useState } from 'react';
import type { PlatformCalendar } from '../../api/calendarApi';
import {
  OPERATIONAL_SOURCE_OPTIONS,
  OVERLAY_SOURCE_OPTIONS,
} from './calendarDisplay';
import { isOperationalSource } from './calendarPageModel';

type SetSearchParams = (
  next: URLSearchParams,
  options?: { replace?: boolean },
) => void;

type CalendarPageFiltersInput = {
  can: (permission: string, fallbackScope?: string) => boolean;
  calendars: PlatformCalendar[];
  calendarsLoaded: boolean;
  searchParams: URLSearchParams;
  setSearchParams: SetSearchParams;
};

export function useCalendarPageFilters({
  can,
  calendars,
  calendarsLoaded,
  searchParams,
  setSearchParams,
}: CalendarPageFiltersInput) {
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

  return {
    updateParams,
    availableOperationalOptions,
    availableOverlayOptions,
    overlaySources,
    toggleOverlaySource,
    operationalSources,
    toggleOperationalSource,
    selectedCalendarIds,
    toggleCalendar,
    calendarsParam,
  };
}
