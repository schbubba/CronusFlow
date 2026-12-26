import type { CalendarSharingState } from './calendarSharingState';

interface CalendarSharingSyncPanelProps {
  sharing: CalendarSharingState;
}

export function CalendarSharingSyncPanel({
  sharing,
}: CalendarSharingSyncPanelProps) {
  const {
    activeCalendars,
    connectionCalendarId,
    setConnectionCalendarId,
    connections,
    bindings,
    syncStatus,
    conflicts,
    googleStart,
    busy,
    load,
    startGoogle,
    connectBinding,
    syncNow,
    pauseBinding,
    disconnect,
    resolveConflict,
  } = sharing;

  return (
    <>
      <section aria-labelledby="connected-calendars-heading">
        <h3 id="connected-calendars-heading">Connected calendars</h3>
        <p>
          StoryForge creates a dedicated secondary Google calendar for the selected
          StoryForge calendar. Only selected native single and all-day events sync.
          Disconnecting stops sync but does not silently delete copies already stored
          in Google Calendar.
        </p>
        <label>
          Calendar to bind
          <select
            value={connectionCalendarId}
            onChange={(event) => setConnectionCalendarId(event.target.value)}
          >
            {activeCalendars.map((calendar) => (
              <option key={calendar.calendarId} value={calendar.calendarId}>
                {calendar.name}
              </option>
            ))}
          </select>
        </label>
        <div className="actions">
          <button type="button" disabled={busy} onClick={() => void startGoogle()}>
            Connect Google Calendar
          </button>
          <button type="button" disabled={busy} onClick={() => void load()}>
            Refresh sharing status
          </button>
        </div>
        {googleStart && (
          <div className="notice">
            <p>{googleStart.consentText}</p>
            <p>
              Scope: <code>calendar.app.created</code>
            </p>
            <a href={googleStart.authorizationUrl} rel="noreferrer">
              Continue to Google consent
            </a>
            <p>After consent, return to Calendar and refresh sharing status.</p>
          </div>
        )}
        <ul>
          {connections.map((connection) => {
            const connectionBindings = bindings[connection.connectionId] ?? [];
            const status = syncStatus?.connections.find(
              (item) => item.connectionId === connection.connectionId,
            );
            return (
              <li key={connection.connectionId}>
                <strong>{connection.provider}</strong> · {connection.ownerType} ·{' '}
                {connection.status}
                {connection.status === 'connected' && (
                  <>
                    {' '}
                    <button
                      type="button"
                      disabled={busy || !connectionCalendarId}
                      onClick={() => void connectBinding(connection)}
                    >
                      Bind secondary calendar
                    </button>
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => void syncNow(connection)}
                    >
                      Sync now
                    </button>
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => void disconnect(connection)}
                    >
                      Disconnect Google
                    </button>
                  </>
                )}
                {connectionBindings.length > 0 && (
                  <ul>
                    {connectionBindings.map((binding) => {
                      const bindingStatus = status?.bindings.find(
                        (item) => item.bindingId === binding.bindingId,
                      );
                      return (
                        <li key={binding.bindingId}>
                          {binding.direction} · {binding.status} · pending{' '}
                          {bindingStatus?.pendingCount ?? 0} · unknown{' '}
                          {bindingStatus?.unknownCount ?? 0} · failed{' '}
                          {bindingStatus?.failedCount ?? 0} · conflicts{' '}
                          {bindingStatus?.conflictCount ?? 0} · unsupported skipped{' '}
                          {bindingStatus?.skippedUnsupportedCount ?? 0}
                          {bindingStatus?.lastErrorCode
                            ? ` · ${bindingStatus.lastErrorCode}`
                            : ''}{' '}
                          <button
                            type="button"
                            disabled={busy || binding.status === 'disabled'}
                            onClick={() => void pauseBinding(binding)}
                          >
                            {binding.status === 'active' ? 'Pause binding' : 'Resume binding'}
                          </button>
                        </li>
                      );
                    })}
                  </ul>
                )}
              </li>
            );
          })}
        </ul>
      </section>

      <section aria-labelledby="sync-conflicts-heading">
        <h3 id="sync-conflicts-heading">Sync conflicts</h3>
        {conflicts.length === 0 ? (
          <p>No open conflicts.</p>
        ) : (
          <ul>
            {conflicts.map((conflict) => (
              <li key={conflict.conflictId}>
                Changed fields: {conflict.fields.join(', ')}{' '}
                <button
                  type="button"
                  disabled={busy}
                  onClick={() => void resolveConflict(conflict, 'local')}
                >
                  Keep StoryForge
                </button>{' '}
                <button
                  type="button"
                  disabled={busy}
                  onClick={() => void resolveConflict(conflict, 'external')}
                >
                  Keep Google
                </button>
              </li>
            ))}
          </ul>
        )}
      </section>
    </>
  );
}
