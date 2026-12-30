import { useCallback, useEffect, useState } from 'react';
import {
  calendarApi,
  type PlatformCalendar,
  type PlatformCalendarBinding,
  type PlatformCalendarConflict,
  type PlatformCalendarConnection,
  type PlatformCalendarFeed,
  type PlatformCalendarFeedPreview,
  type PlatformCalendarGoogleStart,
  type PlatformCalendarSyncStatus,
} from '../../api/calendarApi';
import { errorState, type ErrorState } from '../../components/shared/Feedback';

export function useCalendarSharingState(calendars: PlatformCalendar[]) {
  const activeCalendars = calendars.filter((calendar) => calendar.status === 'active');
  const [feedCalendarId, setFeedCalendarId] = useState(activeCalendars[0]?.calendarId ?? '');
  const [connectionCalendarId, setConnectionCalendarId] = useState(
    activeCalendars[0]?.calendarId ?? '',
  );
  const [fields, setFields] = useState<string[]>(['title']);
  const [feeds, setFeeds] = useState<PlatformCalendarFeed[]>([]);
  const [preview, setPreview] = useState<PlatformCalendarFeedPreview | null>(null);
  const [issuedUrl, setIssuedUrl] = useState<string | null>(null);
  const [issuedFeedId, setIssuedFeedId] = useState<string | null>(null);
  const [connections, setConnections] = useState<PlatformCalendarConnection[]>([]);
  const [bindings, setBindings] = useState<Record<string, PlatformCalendarBinding[]>>({});
  const [syncStatus, setSyncStatus] = useState<PlatformCalendarSyncStatus | null>(null);
  const [conflicts, setConflicts] = useState<PlatformCalendarConflict[]>([]);
  const [googleStart, setGoogleStart] = useState<PlatformCalendarGoogleStart | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState('');

  const load = useCallback(async () => {
    setBusy(true);
    setError(null);
    try {
      const [feedList, connectionList, status, conflictList] = await Promise.all([
        calendarApi.feeds(),
        calendarApi.connections(),
        calendarApi.syncStatus(),
        calendarApi.conflicts(),
      ]);
      setFeeds(feedList.feeds);
      setConnections(connectionList.connections);
      setSyncStatus(status);
      setConflicts(conflictList.conflicts);
      const entries = await Promise.all(
        connectionList.connections.map(async (connection) => [
          connection.connectionId,
          (await calendarApi.bindings(connection.connectionId)).bindings,
        ] as const),
      );
      setBindings(Object.fromEntries(entries));
    } catch (cause) {
      setError(errorState(cause, () => void load()));
    } finally {
      setBusy(false);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  useEffect(() => {
    if (!feedCalendarId && activeCalendars[0]) {
      setFeedCalendarId(activeCalendars[0].calendarId);
    }
    if (!connectionCalendarId && activeCalendars[0]) {
      setConnectionCalendarId(activeCalendars[0].calendarId);
    }
  }, [activeCalendars, connectionCalendarId, feedCalendarId]);

  const toggleField = (field: string) => {
    setFields((current) =>
      current.includes(field)
        ? current.filter((item) => item !== field)
        : [...current, field],
    );
  };

  async function previewFeed() {
    setBusy(true);
    setError(null);
    try {
      setPreview(await calendarApi.previewFeed(feedCalendarId, fields));
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function createFeed() {
    setBusy(true);
    setError(null);
    try {
      const created = await calendarApi.createFeed(feedCalendarId, fields);
      setIssuedUrl(created.feedUrl ?? null);
      setIssuedFeedId(created.feedId);
      setNotice('Feed created. Copy the URL now; it will not be shown again.');
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function updateFeed(feed: PlatformCalendarFeed) {
    setBusy(true);
    setError(null);
    try {
      const updated = await calendarApi.updateFeed(
        feed.feedId,
        feed.fields,
        `"${feed.feedId}-v${feed.version}"`,
      );
      setIssuedUrl(null);
      setNotice(
        updated.feedUrl
          ? 'Feed updated. Expanding fields rotated the URL; use the new URL.'
          : 'Feed selection updated.',
      );
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function rotateFeed(feed: PlatformCalendarFeed) {
    setBusy(true);
    setError(null);
    try {
      const rotated = await calendarApi.rotateFeed(
        feed.feedId,
        `"${feed.feedId}-v${feed.version}"`,
      );
      setIssuedUrl(rotated.feedUrl ?? null);
      setIssuedFeedId(rotated.feedId);
      setNotice('Feed token rotated. Existing subscribers must re-add the new URL.');
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function revokeFeed(feed: PlatformCalendarFeed) {
    setBusy(true);
    setError(null);
    try {
      await calendarApi.revokeFeed(
        feed.feedId,
        `"${feed.feedId}-v${feed.version}"`,
      );
      if (issuedFeedId === feed.feedId) {
        setIssuedUrl(null);
      }
      setNotice('Feed revoked. Cached copies already downloaded may still remain.');
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function copyIssuedUrl() {
    if (!issuedUrl) {
      return;
    }
    try {
      await navigator.clipboard.writeText(`${window.location.origin}${issuedUrl}`);
      setNotice('Feed URL copied.');
    } catch {
      setNotice('Could not copy automatically. Copy the URL below now.');
    }
  }

  async function startGoogle() {
    setBusy(true);
    setError(null);
    try {
      setGoogleStart(await calendarApi.startGoogleConnection('/calendar?tab=connections'));
      setNotice('Review the consent text, then continue to Google consent.');
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function connectBinding(connection: PlatformCalendarConnection) {
    setBusy(true);
    setError(null);
    try {
      await calendarApi.createBinding(connection.connectionId, connectionCalendarId);
      setNotice('A dedicated secondary Google calendar is bound.');
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function syncNow(connection: PlatformCalendarConnection) {
    setBusy(true);
    setError(null);
    try {
      const result = await calendarApi.syncConnection(connection.connectionId);
      setNotice(
        result.skipped.length > 0
          ? `Sync ran. ${result.skipped.length} unsupported event(s) were skipped.`
          : 'Sync ran.',
      );
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function pauseBinding(binding: PlatformCalendarBinding) {
    setBusy(true);
    setError(null);
    try {
      const next = binding.status === 'active' ? 'paused' : 'active';
      await calendarApi.updateBinding(
        binding.bindingId,
        next,
        `"${binding.bindingId}-v${binding.version}"`,
      );
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function disconnect(connection: PlatformCalendarConnection) {
    setBusy(true);
    setError(null);
    try {
      await calendarApi.disconnectConnection(
        connection.connectionId,
        `"${connection.connectionId}-v${connection.version}"`,
      );
      setNotice(
        'Google connection disconnected. Sync stopped; copies in Google Calendar were not deleted.',
      );
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function resolveConflict(
    conflict: PlatformCalendarConflict,
    resolution: 'local' | 'external',
  ) {
    setBusy(true);
    setError(null);
    try {
      await calendarApi.resolveConflict(
        conflict.conflictId,
        resolution,
        `"${conflict.conflictId}-v${conflict.version}"`,
      );
      setNotice(
        resolution === 'local'
          ? 'Conflict resolved with StoryForge; the change will sync to Google.'
          : 'Conflict resolved with Google; StoryForge now reflects the Google event.',
      );
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  return {
    activeCalendars,
    feedCalendarId,
    setFeedCalendarId,
    connectionCalendarId,
    setConnectionCalendarId,
    fields,
    toggleField,
    feeds,
    preview,
    issuedUrl,
    connections,
    bindings,
    syncStatus,
    conflicts,
    googleStart,
    busy,
    error,
    notice,
    load,
    previewFeed,
    createFeed,
    updateFeed,
    rotateFeed,
    revokeFeed,
    copyIssuedUrl,
    startGoogle,
    connectBinding,
    syncNow,
    pauseBinding,
    disconnect,
    resolveConflict,
  };
}

export type CalendarSharingState = ReturnType<typeof useCalendarSharingState>;
