import { useEffect, type Dispatch, type SetStateAction } from 'react';
import {
  calendarApi,
  type PlatformCalendarEntry,
  type PlatformCalendarEvent,
} from '../../api/calendarApi';
import type { ErrorState } from '../../components/shared/Feedback';
import { errorState } from '../../components/shared/Feedback';
import { occurrenceKeyForEntry } from '../../lib/calendarDates';
import {
  fieldsForEvent,
  isFullEvent,
  type EditScope,
  type FormFields,
} from './calendarEventFormModel';

interface DialogFocusRefs {
  dialogRef: { current: HTMLDivElement | null };
  busyRef: { current: boolean };
  onCloseRef: { current: () => void };
}

export function useCalendarEventDialogFocus({
  dialogRef,
  busyRef,
  onCloseRef,
}: DialogFocusRefs) {
  useEffect(() => {
    const previous = document.activeElement as HTMLElement | null;
    dialogRef.current?.focus();
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        if (!busyRef.current) {
          event.preventDefault();
          onCloseRef.current();
        }
        return;
      }
      if (event.key !== 'Tab') {
        return;
      }
      const focusable = Array.from(
        dialogRef.current?.querySelectorAll<HTMLElement>(
          'button:not([disabled]), [href], input:not([disabled]), select:not([disabled]), textarea:not([disabled])',
        ) ?? [],
      );
      if (focusable.length === 0) {
        event.preventDefault();
        dialogRef.current?.focus();
        return;
      }
      const first = focusable[0];
      const last = focusable[focusable.length - 1];
      if (event.shiftKey && document.activeElement === first) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && document.activeElement === last) {
        event.preventDefault();
        first.focus();
      }
    };
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('keydown', onKeyDown);
      previous?.focus?.();
    };
    // The refs are stable for the dialog lifetime; the trap is installed once.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
}

interface CalendarEventLoaderArgs {
  mode: 'create' | 'edit';
  entry?: PlatformCalendarEntry;
  setLoadingEvent: Dispatch<SetStateAction<boolean>>;
  setLoadError: Dispatch<SetStateAction<ErrorState | null>>;
  setEvent: Dispatch<SetStateAction<PlatformCalendarEvent | null>>;
  setEtag: Dispatch<SetStateAction<string | null>>;
  setOccurrenceKey: Dispatch<SetStateAction<string | null>>;
  setEditScope: Dispatch<SetStateAction<EditScope>>;
  setFields: Dispatch<SetStateAction<FormFields>>;
}

export function useCalendarEventLoader({
  mode,
  entry,
  setLoadingEvent,
  setLoadError,
  setEvent,
  setEtag,
  setOccurrenceKey,
  setEditScope,
  setFields,
}: CalendarEventLoaderArgs) {
  useEffect(() => {
    if (mode !== 'edit' || !entry) {
      return;
    }
    let active = true;
    setLoadingEvent(true);
    setLoadError(null);
    calendarApi
      .event(entry.source.sourceId)
      .then((response) => {
        if (!active) {
          return;
        }
        if (!isFullEvent(response.data)) {
          setLoadError({
            message: 'Details for this private event are hidden.',
            requestId: null,
          });
          setLoadingEvent(false);
          return;
        }
        const loadedEvent = response.data;
        const key = occurrenceKeyForEntry(loadedEvent, entry);
        setEvent(loadedEvent);
        setEtag(response.etag ?? null);
        setOccurrenceKey(key);
        const scope: EditScope = key ? 'occurrence' : 'series';
        setEditScope(scope);
        setFields(
          fieldsForEvent(loadedEvent, entry, key, scope === 'occurrence'),
        );
        setLoadingEvent(false);
      })
      .catch((cause: unknown) => {
        if (!active) {
          return;
        }
        setLoadError(errorState(cause));
        setLoadingEvent(false);
      });
    return () => {
      active = false;
    };
    // Only entry and mode trigger reload; the state setters are stable.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [entry, mode]);
}
