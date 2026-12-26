import type { PlatformCalendar } from '../../api/calendarApi';
import type { CalendarSharingState } from './calendarSharingState';

const FEED_FIELDS = [
  { id: 'description', label: 'Description' },
  { id: 'location', label: 'Location' },
  { id: 'reminders', label: 'Reminders' },
];

interface CalendarSharingFeedsPanelProps {
  calendars: PlatformCalendar[];
  sharing: CalendarSharingState;
}

export function CalendarSharingFeedsPanel({
  calendars,
  sharing,
}: CalendarSharingFeedsPanelProps) {
  const {
    activeCalendars,
    feedCalendarId,
    setFeedCalendarId,
    fields,
    toggleField,
    feeds,
    preview,
    issuedUrl,
    busy,
    previewFeed,
    createFeed,
    updateFeed,
    rotateFeed,
    revokeFeed,
    copyIssuedUrl,
  } = sharing;

  return (
    <section aria-labelledby="calendar-feeds-heading">
      <h3 id="calendar-feeds-heading">Calendar feeds</h3>
      <p>
        Anyone with the feed URL can read the published calendar. Published range:
        the past 30 days through the next 366 days. Stored-private events, meeting
        URLs, attendees and operational notes are excluded. Revoking stops future
        fetches but cannot erase cached copies.
      </p>
      <label>
        Calendar
        <select
          value={feedCalendarId}
          onChange={(event) => setFeedCalendarId(event.target.value)}
        >
          {activeCalendars.map((calendar) => (
            <option key={calendar.calendarId} value={calendar.calendarId}>
              {calendar.name}
            </option>
          ))}
        </select>
      </label>
      <fieldset>
        <legend>Published fields</legend>
        <label>
          <input type="checkbox" checked readOnly /> Title (required)
        </label>
        {FEED_FIELDS.map((field) => (
          <label key={field.id}>
            <input
              type="checkbox"
              checked={fields.includes(field.id)}
              onChange={() => toggleField(field.id)}
            />
            {field.label}
          </label>
        ))}
      </fieldset>
      <div className="actions">
        <button type="button" disabled={busy || !feedCalendarId} onClick={() => void previewFeed()}>
          Preview feed
        </button>
        <button type="button" disabled={busy || !feedCalendarId} onClick={() => void createFeed()}>
          Create feed
        </button>
      </div>
      {preview && (
        <div aria-label="Feed preview" role="region">
          <p>
            {preview.entryCount} entr{preview.entryCount === 1 ? 'y' : 'ies'} ·{' '}
            {preview.excludedPrivateCount} private event(s) excluded
            {preview.truncated ? ' · truncated at feed limits' : ''}
          </p>
          <ul>
            {preview.entries.slice(0, 10).map((entry) => (
              <li key={entry.eventId}>{entry.title}</li>
            ))}
          </ul>
        </div>
      )}
      {issuedUrl && (
        <div className="notice" role="status">
          <p>Store this URL now. It is shown once and cannot be recovered later.</p>
          <code>{`${window.location.origin}${issuedUrl}`}</code>
          <button type="button" onClick={() => void copyIssuedUrl()}>
            Copy feed URL
          </button>
        </div>
      )}
      <ul>
        {feeds.map((feed) => {
          const calendarName =
            calendars.find((calendar) => calendar.calendarId === feed.calendarId)?.name ??
            feed.calendarId;
          return (
            <li key={feed.feedId}>
              <strong>{calendarName}</strong> · {feed.status} · fields:{' '}
              {feed.fields.join(', ')}
              {feed.status === 'active' && (
                <>
                  {' '}
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => void rotateFeed(feed)}
                  >
                    Rotate feed
                  </button>{' '}
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => void updateFeed(feed)}
                  >
                    Update feed fields
                  </button>
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => void revokeFeed(feed)}
                  >
                    Revoke feed
                  </button>
                </>
              )}
            </li>
          );
        })}
      </ul>
    </section>
  );
}
