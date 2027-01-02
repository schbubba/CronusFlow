using CronusFlow.Calendar.Data;

namespace CronusFlow.Calendar;

internal sealed partial class CalendarRepository
{
    private static CalendarRecord ToRecord(PlatformCalendarEntity entity) =>
        new(
            entity.CalendarId,
            entity.OrganizationId,
            CalendarRules.ParseToken<CalendarScope>(entity.Scope, "scope"),
            entity.OwnerUserId,
            entity.ProjectId,
            entity.Name,
            entity.Description,
            entity.TimeZone,
            CalendarRules.ParseToken<CalendarStatus>(entity.Status, "status"),
            entity.Version,
            CalendarRules.ParseTimestamp(entity.CreatedAt),
            CalendarRules.ParseTimestamp(entity.UpdatedAt));

    private static CalendarFeedRecord ToRecord(PlatformFeedEntity entity) =>
        new(
            entity.FeedId,
            entity.OrganizationId,
            entity.CalendarId,
            CalendarRules.ParseToken<CalendarScope>(entity.Scope, "scope"),
            entity.PublisherUserId,
            entity.FieldSelectionJson,
            entity.TokenSelector,
            entity.TokenHash,
            entity.TokenVersion,
            CalendarRules.ParseToken<CalendarFeedStatus>(entity.Status, "status"),
            CalendarRules.ParseTimestamp(entity.CreatedAt),
            CalendarRules.ParseNullableTimestamp(entity.RotatedAt),
            CalendarRules.ParseNullableTimestamp(entity.RevokedAt),
            CalendarRules.ParseTimestamp(entity.UpdatedAt),
            entity.Version);

    private static CalendarConnectionRecord ToRecord(PlatformConnectionEntity entity) =>
        new(
            entity.ConnectionId,
            entity.OrganizationId,
            entity.OwnerUserId,
            CalendarRules.ParseToken<CalendarConnectionOwnerType>(entity.OwnerType, "owner_type"),
            entity.Provider,
            CalendarRules.ParseToken<CalendarConnectionStatus>(entity.Status, "status"),
            entity.SecretReference,
            entity.GrantedScopesJson,
            entity.AccountLabel,
            entity.Version,
            CalendarRules.ParseTimestamp(entity.CreatedAt),
            CalendarRules.ParseTimestamp(entity.UpdatedAt),
            CalendarRules.ParseNullableTimestamp(entity.RevokedAt));

    private static CalendarSyncBindingRecord ToRecord(PlatformSyncBindingEntity entity) =>
        new(
            entity.BindingId,
            entity.OrganizationId,
            entity.ConnectionId,
            entity.CalendarId,
            CalendarRules.ParseToken<CalendarSyncBindingDirection>(entity.Direction, "direction"),
            CalendarRules.ParseToken<CalendarSyncBindingStatus>(entity.Status, "status"),
            entity.ExternalCalendarId,
            entity.SyncToken,
            entity.ChannelMetadataJson,
            CalendarRules.ParseNullableTimestamp(entity.LastSuccessAt),
            entity.LastErrorCode,
            entity.Version,
            CalendarRules.ParseTimestamp(entity.CreatedAt),
            CalendarRules.ParseTimestamp(entity.UpdatedAt));

    private static CalendarSyncMappingRecord ToRecord(PlatformSyncMappingEntity entity) =>
        new(
            entity.MappingId,
            entity.OrganizationId,
            entity.BindingId,
            entity.EventId,
            entity.ExternalCalendarId,
            entity.ExternalEventId,
            entity.ICalUid,
            entity.ExternalEtag,
            CalendarRules.ParseNullableTimestamp(entity.ExternalUpdatedAt),
            entity.LastSyncedLocalVersion,
            entity.LastSyncedHash,
            CalendarRules.ParseNullableTimestamp(entity.LocalTombstoneAt),
            CalendarRules.ParseNullableTimestamp(entity.ExternalTombstoneAt),
            CalendarRules.ParseTimestamp(entity.CreatedAt),
            CalendarRules.ParseTimestamp(entity.UpdatedAt));

    private static CalendarSyncConflictRecord ToRecord(PlatformSyncConflictEntity entity) =>
        new(
            entity.ConflictId,
            entity.OrganizationId,
            entity.ConnectionId,
            entity.BindingId,
            entity.EventId,
            entity.FieldsJson,
            entity.LocalVersion,
            entity.LocalHash,
            entity.ExternalEtag,
            entity.ExternalHash,
            CalendarRules.ParseToken<CalendarSyncConflictState>(entity.State, "state"),
            entity.Version,
            CalendarRules.ParseTimestamp(entity.CreatedAt),
            CalendarRules.ParseTimestamp(entity.UpdatedAt),
            CalendarRules.ParseNullableTimestamp(entity.ResolvedAt));

    private static CalendarSyncOutboxRecord ToRecord(PlatformSyncOutboxEntity entity) =>
        new(
            entity.OutboxId,
            entity.OrganizationId,
            entity.ConnectionId,
            entity.BindingId,
            entity.EventId,
            entity.EventVersion,
            CalendarRules.ParseToken<CalendarSyncOutboxOperation>(entity.Operation, "operation"),
            entity.IdempotencyKey,
            CalendarRules.ParseToken<CalendarSyncOutboxStatus>(entity.Status, "status"),
            entity.Attempts,
            entity.LeaseOwner,
            CalendarRules.ParseNullableTimestamp(entity.LeaseExpiresAt),
            CalendarRules.ParseTimestamp(entity.NextAttemptAt),
            entity.LastErrorCode,
            entity.ExternalEventId,
            CalendarRules.ParseTimestamp(entity.CreatedAt),
            CalendarRules.ParseTimestamp(entity.UpdatedAt),
            CalendarRules.ParseNullableTimestamp(entity.CompletedAt));

    private static PlatformCalendarEntity ToEntity(CalendarRecord record) =>
        new()
        {
            CalendarId = record.CalendarId,
            OrganizationId = record.OrganizationId,
            Scope = CalendarRules.ScopeToken(record.Scope),
            OwnerUserId = record.OwnerUserId,
            ProjectId = record.ProjectId,
            Name = record.Name,
            Description = record.Description,
            TimeZone = record.TimeZone,
            Status = CalendarRules.Token(record.Status),
            Version = record.Version,
            CreatedAt = CalendarRules.Timestamp(record.CreatedAt),
            UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt),
        };

    private static void ApplyCalendar(PlatformCalendarEntity entity, CalendarRecord record)
    {
        entity.Scope = CalendarRules.ScopeToken(record.Scope);
        entity.OwnerUserId = record.OwnerUserId;
        entity.ProjectId = record.ProjectId;
        entity.Name = record.Name;
        entity.Description = record.Description;
        entity.TimeZone = record.TimeZone;
        entity.Status = CalendarRules.Token(record.Status);
        entity.Version = record.Version;
        entity.UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt);
    }

    private static PlatformFeedEntity ToEntity(CalendarFeedRecord record) =>
        new()
        {
            FeedId = record.FeedId,
            OrganizationId = record.OrganizationId,
            CalendarId = record.CalendarId,
            Scope = CalendarRules.ScopeToken(record.Scope),
            PublisherUserId = record.PublisherUserId,
            FieldSelectionJson = record.FieldSelectionJson,
            TokenSelector = record.TokenSelector,
            TokenHash = record.TokenHash,
            TokenVersion = record.TokenVersion,
            Status = CalendarRules.Token(record.Status),
            CreatedAt = CalendarRules.Timestamp(record.CreatedAt),
            RotatedAt = record.RotatedAt is null ? null : CalendarRules.Timestamp(record.RotatedAt.Value),
            RevokedAt = record.RevokedAt is null ? null : CalendarRules.Timestamp(record.RevokedAt.Value),
            UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt),
            Version = record.Version,
        };

    private static void ApplyFeed(PlatformFeedEntity entity, CalendarFeedRecord record)
    {
        entity.CalendarId = record.CalendarId;
        entity.Scope = CalendarRules.ScopeToken(record.Scope);
        entity.PublisherUserId = record.PublisherUserId;
        entity.FieldSelectionJson = record.FieldSelectionJson;
        entity.TokenSelector = record.TokenSelector;
        entity.TokenHash = record.TokenHash;
        entity.TokenVersion = record.TokenVersion;
        entity.Status = CalendarRules.Token(record.Status);
        entity.RotatedAt = record.RotatedAt is null ? null : CalendarRules.Timestamp(record.RotatedAt.Value);
        entity.RevokedAt = record.RevokedAt is null ? null : CalendarRules.Timestamp(record.RevokedAt.Value);
        entity.UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt);
        entity.Version = record.Version;
    }

    private static PlatformConnectionEntity ToEntity(CalendarConnectionRecord record) =>
        new()
        {
            ConnectionId = record.ConnectionId,
            OrganizationId = record.OrganizationId,
            OwnerUserId = record.OwnerUserId,
            OwnerType = CalendarRules.Token(record.OwnerType),
            Provider = record.Provider,
            Status = CalendarRules.Token(record.Status),
            SecretReference = record.SecretReference,
            GrantedScopesJson = record.GrantedScopesJson,
            AccountLabel = record.AccountLabel,
            Version = record.Version,
            CreatedAt = CalendarRules.Timestamp(record.CreatedAt),
            UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt),
            RevokedAt = record.RevokedAt is null ? null : CalendarRules.Timestamp(record.RevokedAt.Value),
        };

    private static void ApplyConnection(PlatformConnectionEntity entity, CalendarConnectionRecord record)
    {
        entity.Status = CalendarRules.Token(record.Status);
        entity.SecretReference = record.SecretReference;
        entity.GrantedScopesJson = record.GrantedScopesJson;
        entity.AccountLabel = record.AccountLabel;
        entity.Version = record.Version;
        entity.UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt);
        entity.RevokedAt = record.RevokedAt is null ? null : CalendarRules.Timestamp(record.RevokedAt.Value);
    }
}
