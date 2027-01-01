using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CronusFlow.Calendar;

internal static class CalendarRules
{
    public static string RequireOrganization(string? value) =>
        CalendarText.RequireId(value, "organizationId");

    public static void RequireDirectoryCalendar(CalendarRecord calendar, ICalendarDirectoryPort? directory)
    {
        if (directory is null)
        {
            return;
        }

        if (!directory.IsActiveOrganization(calendar.OrganizationId))
        {
            throw Invalid("organization is not active.");
        }

        if (calendar.Scope == CalendarScope.Personal
            && !directory.IsActiveOrganizationUser(calendar.OrganizationId, calendar.OwnerUserId!))
        {
            throw Invalid("A personal calendar requires an active user in the organization.");
        }

        if (calendar.Scope == CalendarScope.Project
            && !directory.ProjectBelongsToOrganization(calendar.OrganizationId, calendar.ProjectId!))
        {
            throw Invalid("A project calendar requires a project in the same organization.");
        }
    }

    public static void RequireDirectoryEvent(CalendarEventRecord calendarEvent, ICalendarDirectoryPort? directory)
    {
        if (directory is null)
        {
            return;
        }

        if (!directory.IsActiveOrganizationUser(calendarEvent.OrganizationId, calendarEvent.OrganizerUserId))
        {
            throw Invalid("The event organizer must be an active organization user.");
        }

        foreach (var participant in calendarEvent.Participants)
        {
            if (!directory.IsActiveOrganizationUser(calendarEvent.OrganizationId, participant.UserId))
            {
                throw Invalid("Every participant must be an active organization user.");
            }
        }
    }

    public static string RequireJsonStringArray(
        string? value,
        string parameter,
        int maxItems = 32,
        int maxItemLength = 256)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > CalendarLimits.MaxJsonLength)
        {
            throw Invalid($"{parameter} must be a bounded JSON string array.");
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw Invalid($"{parameter} must be a JSON string array.");
            }

            var items = new List<string>();
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String)
                {
                    throw Invalid($"{parameter} must contain only strings.");
                }

                var item = element.GetString()?.Trim() ?? string.Empty;
                if (item.Length == 0
                    || item.Length > maxItemLength
                    || item.Any(char.IsControl)
                    || CalendarText.ContainsHtml(item)
                    || !unique.Add(item))
                {
                    throw Invalid($"{parameter} contains an invalid or duplicate item.");
                }

                items.Add(item);
            }

            if (items.Count > maxItems)
            {
                throw Invalid($"{parameter} must contain at most {maxItems} items.");
            }

            return JsonSerializer.Serialize(items);
        }
        catch (JsonException exception)
        {
            throw Invalid($"{parameter} must be valid JSON.", exception);
        }
    }

    public static string? OptionalJsonObject(string? value, string parameter)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > CalendarLimits.MaxJsonLength)
        {
            throw Invalid($"{parameter} must be at most {CalendarLimits.MaxJsonLength} characters.");
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw Invalid($"{parameter} must be a JSON object.");
            }

            return document.RootElement.GetRawText();
        }
        catch (JsonException exception)
        {
            throw Invalid($"{parameter} must be valid JSON.", exception);
        }
    }

    public static string RequireOpaqueValue(
        string? value,
        string parameter,
        int maxLength = CalendarLimits.MaxOpaqueValueLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > maxLength)
        {
            throw Invalid($"{parameter} is required and must be bounded.");
        }

        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= text.Length || !char.IsLowSurrogate(text[index + 1]))
                {
                    throw Invalid($"{parameter} must contain valid Unicode.");
                }

                index++;
                continue;
            }

            if (char.IsLowSurrogate(character) || char.IsControl(character))
            {
                throw Invalid($"{parameter} must not contain invalid Unicode or control characters.");
            }
        }

        return text;
    }

    public static string? OptionalOpaqueValue(
        string? value,
        string parameter,
        int maxLength = CalendarLimits.MaxOpaqueValueLength)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : RequireOpaqueValue(text, parameter, maxLength);
    }

    public static string RequireExternalId(string? value, string parameter)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)
            || text.Length > CalendarLimits.MaxExternalIdLength
            || !char.IsAsciiLetterOrDigit(text[0])
            || text.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '@' or '.' or '_' or ':' or '+' or '-' or '=')))
        {
            throw Invalid($"{parameter} must be a bounded external identifier.");
        }

        return text;
    }

    public static string? OptionalExternalId(string? value, string parameter) =>
        string.IsNullOrWhiteSpace(value) ? null : RequireExternalId(value, parameter);

    public static string RequireTokenSelector(string? value) =>
        CalendarText.RequireId(value, "tokenSelector");

    public static string RequireTokenHash(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length is < 32 or > CalendarLimits.MaxTokenHashLength
            || !text.All(char.IsAsciiHexDigit))
        {
            throw Invalid(
                $"tokenHash must be {32}-{CalendarLimits.MaxTokenHashLength} hexadecimal characters.");
        }

        return text;
    }

    public static string? OptionalSecretReference(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!text.StartsWith("vault://", StringComparison.Ordinal)
            || text.Length > CalendarLimits.MaxSecretReferenceLength
            || text.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is ':' or '/' or '.' or '_' or '-')))
        {
            throw Invalid("secretReference must be a vault:// reference, never a secret value.");
        }

        return text;
    }

    public static string RequireProvider(string? value)
    {
        var provider = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!string.Equals(provider, "google", StringComparison.Ordinal))
        {
            throw Invalid("provider must be google.");
        }

        return provider;
    }

    public static string? OptionalErrorCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var code = CalendarText.RequireId(value, "lastErrorCode");
        if (code.Length > CalendarLimits.MaxErrorCodeLength)
        {
            throw Invalid(
                $"lastErrorCode must be at most {CalendarLimits.MaxErrorCodeLength} characters.");
        }

        return code;
    }

    public static string? OptionalSafeLabel(string? value, string parameter, int maxLength) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : CalendarText.RequireSingleLineText(value, parameter, maxLength);

    public static string RequireIdempotencyKey(string? value)
    {
        var key = CalendarText.RequireId(value, "idempotencyKey");
        if (key.Length > CalendarLimits.MaxIdempotencyKeyLength)
        {
            throw Invalid(
                $"idempotencyKey must be at most {CalendarLimits.MaxIdempotencyKeyLength} characters.");
        }

        return key;
    }

    public static string ScopeToken(CalendarScope scope) => Token(scope);

    public static string Token<T>(T value)
        where T : struct, Enum
    {
        var name = value.ToString();
        var builder = new StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            var character = name[index];
            if (char.IsUpper(character) && index > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(character));
        }

        return builder.ToString();
    }

    public static T ParseToken<T>(string value, string parameter)
        where T : struct, Enum
    {
        var normalized = value.Replace("_", string.Empty, StringComparison.Ordinal);
        if (!Enum.TryParse<T>(normalized, ignoreCase: true, out var parsed)
            || !Enum.IsDefined(parsed))
        {
            throw Invalid($"{parameter} contains an unsupported value.");
        }

        return parsed;
    }

    public static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static string DateText(DateOnly value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    public static DateTimeOffset? ParseNullableTimestamp(string? value) =>
        value is null ? null : ParseTimestamp(value);

    public static DateOnly ParseDate(string value) =>
        DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    public static CalendarValidationException Invalid(string message, Exception? inner = null) =>
        inner is null
            ? new CalendarValidationException(message)
            : new CalendarValidationException($"{message} ({inner.Message})");

    public static string SerializeWeekdays(IReadOnlyList<DayOfWeek> days) =>
        JsonSerializer.Serialize(days.Select(day => day.ToString()).ToArray());

    public static IReadOnlyList<DayOfWeek> ParseWeekdays(string json)
    {
        try
        {
            var names = JsonSerializer.Deserialize<string[]>(json) ?? [];
            return names
                .Select(name => Enum.TryParse<DayOfWeek>(name, ignoreCase: true, out var day)
                    && Enum.IsDefined(day)
                        ? day
                        : throw Invalid("recurrence_by_day_json contains an unsupported weekday."))
                .ToArray();
        }
        catch (JsonException exception)
        {
            throw Invalid("recurrence_by_day_json is not valid JSON.", exception);
        }
    }

    public static string? SerializeReminders(IReadOnlyList<CalendarReminder>? reminders) =>
        reminders is null
            ? null
            : JsonSerializer.Serialize(
                reminders.Select(reminder => reminder.MinutesBeforeStart).ToArray());

    public static IReadOnlyList<CalendarReminder> ParseReminders(string json)
    {
        try
        {
            var minutes = JsonSerializer.Deserialize<int[]>(json) ?? [];
            return minutes.Select(value => new CalendarReminder(value)).ToArray();
        }
        catch (JsonException exception)
        {
            throw Invalid("replacement_reminders_json is not valid JSON.", exception);
        }
    }

    public static CalendarFeedRecord ValidateFeed(CalendarFeedRecord feed)
    {
        var feedId = CalendarValidation.RequireId(feed.FeedId, "feedId");
        var organizationId = RequireOrganization(feed.OrganizationId);
        var calendarId = CalendarValidation.RequireId(feed.CalendarId, "calendarId");
        if (!Enum.IsDefined(feed.Scope))
        {
            throw Invalid("feed.scope must be personal, organization or project.");
        }

        var publisherUserId = CalendarValidation.RequireId(feed.PublisherUserId, "publisherUserId");
        var fields = RequireJsonStringArray(feed.FieldSelectionJson, "fieldSelectionJson", 32, 64);
        var selector = RequireTokenSelector(feed.TokenSelector);
        var hash = RequireTokenHash(feed.TokenHash);
        if (feed.TokenVersion < 1)
        {
            throw Invalid("tokenVersion must be at least 1.");
        }

        if (!Enum.IsDefined(feed.Status))
        {
            throw Invalid("feed.status must be active or revoked.");
        }

        if (feed.Version < 1)
        {
            throw Invalid("version must be at least 1.");
        }

        var createdAt = feed.CreatedAt.ToUniversalTime();
        var updatedAt = feed.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        var rotatedAt = feed.RotatedAt?.ToUniversalTime();
        var revokedAt = feed.RevokedAt?.ToUniversalTime();
        if (feed.Status == CalendarFeedStatus.Revoked && revokedAt is null)
        {
            throw Invalid("A revoked feed requires revokedAt.");
        }

        if (feed.Status == CalendarFeedStatus.Active && revokedAt is not null)
        {
            throw Invalid("revokedAt is only allowed when status is revoked.");
        }

        if (rotatedAt is not null && rotatedAt < createdAt)
        {
            throw Invalid("rotatedAt must not be earlier than createdAt.");
        }

        return new CalendarFeedRecord(
            feedId, organizationId, calendarId, feed.Scope, publisherUserId, fields,
            selector, hash, feed.TokenVersion, feed.Status, createdAt, rotatedAt,
            revokedAt, updatedAt, feed.Version);
    }

    public static CalendarConnectionRecord ValidateConnection(CalendarConnectionRecord record)
    {
        var connectionId = CalendarValidation.RequireId(record.ConnectionId, "connectionId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var ownerUserId = CalendarValidation.RequireId(record.OwnerUserId, "ownerUserId");
        if (!Enum.IsDefined(record.OwnerType))
        {
            throw Invalid("ownerType must be user or organization.");
        }

        var provider = RequireProvider(record.Provider);
        if (!Enum.IsDefined(record.Status))
        {
            throw Invalid("connection status is not supported.");
        }

        var secretReference = OptionalSecretReference(record.SecretReference);
        var scopes = RequireJsonStringArray(record.GrantedScopesJson, "grantedScopesJson", 32, 256);
        var label = OptionalSafeLabel(record.AccountLabel, "accountLabel", CalendarLimits.MaxSafeLabelLength);
        if (record.Version < 1)
        {
            throw Invalid("version must be at least 1.");
        }

        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        var revokedAt = record.RevokedAt?.ToUniversalTime();
        if (record.Status is CalendarConnectionStatus.Connected or CalendarConnectionStatus.NeedsReauth
            && secretReference is null)
        {
            throw Invalid("A connected or re-authentication connection requires a vault:// secretReference.");
        }

        if (record.Status is CalendarConnectionStatus.Disabled or CalendarConnectionStatus.Revoked
            && secretReference is not null)
        {
            throw Invalid("A disabled or revoked connection must not retain a secretReference.");
        }

        if (record.Status == CalendarConnectionStatus.Revoked && revokedAt is null)
        {
            throw Invalid("A revoked connection requires revokedAt.");
        }

        if (record.Status != CalendarConnectionStatus.Revoked && revokedAt is not null)
        {
            throw Invalid("revokedAt is only allowed when status is revoked.");
        }

        return new CalendarConnectionRecord(
            connectionId, organizationId, ownerUserId, record.OwnerType, provider, record.Status,
            secretReference, scopes, label, record.Version, createdAt, updatedAt, revokedAt);
    }

    public static CalendarSyncBindingRecord ValidateBinding(CalendarSyncBindingRecord record)
    {
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var connectionId = CalendarValidation.RequireId(record.ConnectionId, "connectionId");
        var calendarId = CalendarValidation.RequireId(record.CalendarId, "calendarId");
        if (!Enum.IsDefined(record.Direction))
        {
            throw Invalid("direction must be outbound or two_way.");
        }

        if (!Enum.IsDefined(record.Status))
        {
            throw Invalid("binding status is not supported.");
        }

        var externalCalendarId = RequireExternalId(record.ExternalCalendarId, "externalCalendarId");
        var syncToken = OptionalOpaqueValue(record.SyncToken, "syncToken");
        var channelMetadata = OptionalJsonObject(record.ChannelMetadataJson, "channelMetadataJson");
        var lastSuccess = record.LastSuccessAt?.ToUniversalTime();
        var lastError = OptionalErrorCode(record.LastErrorCode);
        if (record.Version < 1)
        {
            throw Invalid("version must be at least 1.");
        }

        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        return new CalendarSyncBindingRecord(
            bindingId, organizationId, connectionId, calendarId, record.Direction, record.Status,
            externalCalendarId, syncToken, channelMetadata, lastSuccess, lastError, record.Version,
            createdAt, updatedAt);
    }

    public static CalendarSyncMappingRecord ValidateMapping(CalendarSyncMappingRecord record)
    {
        var mappingId = CalendarValidation.RequireId(record.MappingId, "mappingId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var eventId = CalendarValidation.RequireId(record.EventId, "eventId");
        var externalCalendarId = RequireExternalId(record.ExternalCalendarId, "externalCalendarId");
        var externalEventId = OptionalExternalId(record.ExternalEventId, "externalEventId");
        var icalUid = RequireOpaqueValue(record.ICalUid, "icalUid", 512);
        var etag = OptionalOpaqueValue(record.ExternalEtag, "externalEtag", 1024);
        var externalUpdated = record.ExternalUpdatedAt?.ToUniversalTime();
        if (record.LastSyncedLocalVersion < 0)
        {
            throw Invalid("lastSyncedLocalVersion must not be negative.");
        }

        var syncedHash = OptionalOpaqueValue(record.LastSyncedHash, "lastSyncedHash", 256);
        var localTombstone = record.LocalTombstoneAt?.ToUniversalTime();
        var externalTombstone = record.ExternalTombstoneAt?.ToUniversalTime();
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        return new CalendarSyncMappingRecord(
            mappingId, organizationId, bindingId, eventId, externalCalendarId, externalEventId,
            icalUid, etag, externalUpdated, record.LastSyncedLocalVersion, syncedHash,
            localTombstone, externalTombstone, createdAt, updatedAt);
    }

    public static CalendarSyncConflictRecord ValidateConflict(CalendarSyncConflictRecord record)
    {
        var conflictId = CalendarValidation.RequireId(record.ConflictId, "conflictId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var connectionId = CalendarValidation.RequireId(record.ConnectionId, "connectionId");
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var eventId = CalendarValidation.RequireId(record.EventId, "eventId");
        var fields = RequireJsonStringArray(record.FieldsJson, "fieldsJson", 32, 64);
        if (record.LocalVersion < 1)
        {
            throw Invalid("localVersion must be at least 1.");
        }

        var localHash = RequireOpaqueValue(record.LocalHash, "localHash", 256);
        var etag = OptionalOpaqueValue(record.ExternalEtag, "externalEtag", 1024);
        var externalHash = OptionalOpaqueValue(record.ExternalHash, "externalHash", 256);
        if (!Enum.IsDefined(record.State))
        {
            throw Invalid("conflict state is not supported.");
        }

        if (record.Version < 1)
        {
            throw Invalid("version must be at least 1.");
        }

        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        var resolvedAt = record.ResolvedAt?.ToUniversalTime();
        if (record.State == CalendarSyncConflictState.Open && resolvedAt is not null)
        {
            throw Invalid("An open conflict must not set resolvedAt.");
        }

        if (record.State != CalendarSyncConflictState.Open && resolvedAt is null)
        {
            throw Invalid("A resolved conflict requires resolvedAt.");
        }

        return new CalendarSyncConflictRecord(
            conflictId, organizationId, connectionId, bindingId, eventId, fields,
            record.LocalVersion, localHash, etag, externalHash, record.State, record.Version,
            createdAt, updatedAt, resolvedAt);
    }

    public static CalendarSyncOutboxRecord ValidateOutbox(CalendarSyncOutboxRecord record)
    {
        var outboxId = CalendarValidation.RequireId(record.OutboxId, "outboxId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var connectionId = CalendarValidation.RequireId(record.ConnectionId, "connectionId");
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var eventId = CalendarValidation.RequireId(record.EventId, "eventId");
        if (record.EventVersion < 1)
        {
            throw Invalid("eventVersion must be at least 1.");
        }

        if (!Enum.IsDefined(record.Operation))
        {
            throw Invalid("operation must be upsert or delete.");
        }

        var idempotencyKey = RequireIdempotencyKey(record.IdempotencyKey);
        if (!Enum.IsDefined(record.Status))
        {
            throw Invalid("outbox status is not supported.");
        }

        if (record.Attempts < 0)
        {
            throw Invalid("attempts must not be negative.");
        }

        string? leaseOwner = null;
        DateTimeOffset? leaseExpires = null;
        if (record.Status == CalendarSyncOutboxStatus.Dispatching)
        {
            if (string.IsNullOrWhiteSpace(record.LeaseOwner) || record.LeaseExpiresAt is null)
            {
                throw Invalid("A dispatching outbox item requires leaseOwner and leaseExpiresAt.");
            }

            leaseOwner = CalendarValidation.RequireId(record.LeaseOwner, "leaseOwner");
            leaseExpires = record.LeaseExpiresAt.Value.ToUniversalTime();
        }
        else if (record.LeaseOwner is not null || record.LeaseExpiresAt is not null)
        {
            throw Invalid("Only a dispatching outbox item may carry a lease.");
        }

        var nextAttempt = record.NextAttemptAt.ToUniversalTime();
        var lastError = OptionalErrorCode(record.LastErrorCode);
        var externalEventId = OptionalExternalId(record.ExternalEventId, "externalEventId");
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        var completedAt = record.CompletedAt?.ToUniversalTime();
        if (record.Status is CalendarSyncOutboxStatus.Succeeded or CalendarSyncOutboxStatus.Failed)
        {
            if (completedAt is null)
            {
                throw Invalid("A terminal outbox item requires completedAt.");
            }
        }
        else if (completedAt is not null)
        {
            throw Invalid("completedAt is only allowed for succeeded or failed items.");
        }

        return new CalendarSyncOutboxRecord(
            outboxId, organizationId, connectionId, bindingId, eventId, record.EventVersion,
            record.Operation, idempotencyKey, record.Status, record.Attempts, leaseOwner,
            leaseExpires, nextAttempt, lastError, externalEventId, createdAt, updatedAt, completedAt);
    }
}
