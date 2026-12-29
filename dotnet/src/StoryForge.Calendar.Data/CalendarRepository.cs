using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Calendar.Data;
using StoryForge.Data;

namespace StoryForge.Calendar;

/// <summary>EF Core repository implementation for calendar.db.</summary>
internal sealed partial class CalendarRepository :
    ICalendarCalendarsRepository,
    ICalendarEventsRepository,
    ICalendarFeedsRepository,
    ICalendarSyncRepository,
    ICalendarReadQueries
{
    private readonly CalendarDbContext _context;
    private readonly ICalendarDirectoryPort? _directory;
    private readonly TrustedDataScopeSource _trustedScopes;

    public CalendarRepository(
        CalendarDbContext context,
        ICalendarDirectoryPort? directory = null,
        TrustedDataScopeSource? trustedScopes = null)
    {
        _context = context;
        _directory = directory;
        _trustedScopes = trustedScopes ?? CalendarModuleDatabase.CreateHostTrustedScopeSource();
    }

    private string UseOrganization(string? organizationId)
    {
        var organization = CalendarRules.RequireOrganization(organizationId);
        _context.UseScope(DataScope.ForOrganization(organization));
        return organization;
    }

    private void UseOrganizationRecord(string? organizationId)
    {
        _ = UseOrganization(organizationId);
    }

    private void UseTrusted(string name, string? organizationId = null)
    {
        _context.UseScope(_trustedScopes.CreateScope(name, organizationId));
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };

    private void SaveConflict(string message, string code)
    {
        try
        {
            _context.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new CalendarConflictException(message, code);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            throw new CalendarConflictException(message, code);
        }
    }

    private void Save()
    {
        _context.SaveChanges();
    }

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

    public CalendarRecord CreateCalendar(CalendarRecord calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        var normalized = CalendarValidation.ValidateCalendar(calendar);
        if (normalized.Version != 1)
        {
            throw CalendarRules.Invalid("A new calendar must start at version 1.");
        }

        CalendarRules.RequireDirectoryCalendar(normalized, _directory);
        UseOrganization(normalized.OrganizationId);
        _context.Calendars.Add(ToEntity(normalized));
        SaveConflict(
            "A calendar with this id already exists.",
            "calendar.calendar.id-conflict");
        return normalized;
    }

    public CalendarRecord? GetCalendar(string organizationId, string calendarId)
    {
        organizationId = UseOrganization(organizationId);
        calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        var entity = _context.Calendars.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.CalendarId == calendarId);
        return entity is null ? null : ToRecord(entity);
    }

    public IReadOnlyList<CalendarRecord> ListCalendars(
        string organizationId,
        CalendarScope? scope = null,
        CalendarStatus? status = null,
        int limit = 200)
    {
        organizationId = UseOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        var query = _context.Calendars.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (scope is not null)
        {
            var scopeToken = CalendarRules.ScopeToken(scope.Value);
            query = query.Where(item => item.Scope == scopeToken);
        }

        if (status is not null)
        {
            var statusToken = CalendarRules.Token(status.Value);
            query = query.Where(item => item.Status == statusToken);
        }

        return query.OrderBy(item => item.CreatedAt).ThenBy(item => item.CalendarId)
            .Take(bounded).ToList().Select(ToRecord).ToArray();
    }

    public CalendarRecord UpdateCalendar(CalendarRecord calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        var normalized = CalendarValidation.ValidateCalendar(calendar);
        CalendarRules.RequireDirectoryCalendar(normalized, _directory);
        var organizationId = UseOrganization(normalized.OrganizationId);
        var current = _context.Calendars.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.CalendarId == normalized.CalendarId)
            ?? throw new CalendarNotFoundException("Calendar was not found.");
        var currentRecord = ToRecord(current);
        if (currentRecord.Status == CalendarStatus.Archived)
        {
            throw CalendarRules.Invalid("An archived calendar cannot be changed.");
        }

        if (normalized.Version != currentRecord.Version + 1)
        {
            throw new CalendarConflictException(
                "The calendar version does not match the current version.",
                "calendar.calendar.version-conflict");
        }

        if (normalized.Scope != currentRecord.Scope
            || !string.Equals(normalized.OwnerUserId, currentRecord.OwnerUserId, StringComparison.Ordinal)
            || !string.Equals(normalized.ProjectId, currentRecord.ProjectId, StringComparison.Ordinal))
        {
            throw CalendarRules.Invalid("calendar scope, ownerUserId and projectId cannot change.");
        }

        if (normalized.Status != currentRecord.Status)
        {
            throw CalendarRules.Invalid("Use archive or unarchive to change calendar status.");
        }

        if (normalized.CreatedAt != currentRecord.CreatedAt)
        {
            throw CalendarRules.Invalid("createdAt cannot change.");
        }

        ApplyCalendar(current, normalized);
        SaveConflict(
            "The calendar changed since it was read.",
            "calendar.calendar.version-conflict");
        return normalized;
    }

    public CalendarRecord ArchiveCalendar(
        string organizationId,
        string calendarId,
        int expectedVersion,
        DateTimeOffset at,
        Action? beforeCommit = null)
    {
        organizationId = UseOrganization(organizationId);
        calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Calendars.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.CalendarId == calendarId)
            ?? throw new CalendarNotFoundException("Calendar was not found.");
        var currentRecord = ToRecord(current);
        if (currentRecord.Version != expectedVersion)
        {
            throw new CalendarConflictException(
                "The calendar version does not match the current version.",
                "calendar.calendar.version-conflict");
        }

        if (currentRecord.Status == CalendarStatus.Archived)
        {
            transaction.Commit();
            return currentRecord;
        }

        var updatedAt = at.ToUniversalTime();
        var updated = CalendarValidation.ValidateCalendar(currentRecord with
        {
            Status = CalendarStatus.Archived,
            Version = currentRecord.Version + 1,
            UpdatedAt = updatedAt,
        });
        current.Status = CalendarRules.Token(updated.Status);
        current.Version = updated.Version;
        current.UpdatedAt = CalendarRules.Timestamp(updatedAt);
        SaveConflict(
            "The calendar changed since it was read.",
            "calendar.calendar.version-conflict");
        RevokeActiveFeeds(organizationId, calendarId, updatedAt);
        beforeCommit?.Invoke();
        transaction.Commit();
        return updated;
    }

    public CalendarRecord UnarchiveCalendar(
        string organizationId,
        string calendarId,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = UseOrganization(organizationId);
        calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Calendars.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.CalendarId == calendarId)
            ?? throw new CalendarNotFoundException("Calendar was not found.");
        var currentRecord = ToRecord(current);
        if (currentRecord.Version != expectedVersion)
        {
            throw new CalendarConflictException(
                "The calendar version does not match the current version.",
                "calendar.calendar.version-conflict");
        }

        if (currentRecord.Status == CalendarStatus.Active)
        {
            transaction.Commit();
            return currentRecord;
        }

        var updatedAt = at.ToUniversalTime();
        var updated = CalendarValidation.ValidateCalendar(currentRecord with
        {
            Status = CalendarStatus.Active,
            Version = currentRecord.Version + 1,
            UpdatedAt = updatedAt,
        });
        current.Status = CalendarRules.Token(updated.Status);
        current.Version = updated.Version;
        current.UpdatedAt = CalendarRules.Timestamp(updatedAt);
        SaveConflict(
            "The calendar changed since it was read.",
            "calendar.calendar.version-conflict");
        transaction.Commit();
        return updated;
    }

    public bool DeleteCalendar(
        string organizationId,
        string calendarId,
        DateTimeOffset at,
        Action? beforeCommit = null)
    {
        organizationId = UseOrganization(organizationId);
        calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        var updatedAt = at.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Calendars.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.CalendarId == calendarId);
        if (current is null)
        {
            return false;
        }

        RevokeActiveFeeds(organizationId, calendarId, updatedAt);
        var bindingIds = _context.Bindings
            .Where(item => item.OrganizationId == organizationId && item.CalendarId == calendarId)
            .Select(item => item.BindingId).ToArray();
        var eventIds = _context.Events
            .Where(item => item.OrganizationId == organizationId && item.CalendarId == calendarId)
            .Select(item => item.EventId).ToArray();
        if (bindingIds.Length > 0)
        {
            _context.Outbox.Where(item => item.OrganizationId == organizationId
                && bindingIds.Contains(item.BindingId)).ExecuteDelete();
            _context.Conflicts.Where(item => item.OrganizationId == organizationId
                && item.State == "open" && bindingIds.Contains(item.BindingId)).ExecuteDelete();
            _context.Mappings.Where(item => item.OrganizationId == organizationId
                && item.LocalTombstoneAt == null && item.ExternalTombstoneAt == null
                && bindingIds.Contains(item.BindingId)).ExecuteDelete();
        }

        if (eventIds.Length > 0)
        {
            _context.Reminders.Where(item => item.OrganizationId == organizationId
                && eventIds.Contains(item.EventId)).ExecuteDelete();
            _context.Participants.Where(item => item.OrganizationId == organizationId
                && eventIds.Contains(item.EventId)).ExecuteDelete();
            _context.Occurrences.Where(item => item.OrganizationId == organizationId
                && eventIds.Contains(item.EventId)).ExecuteDelete();
            _context.Events.Where(item => item.OrganizationId == organizationId
                && item.CalendarId == calendarId).ExecuteDelete();
        }

        _context.Bindings.Where(item => item.OrganizationId == organizationId
            && item.CalendarId == calendarId).ExecuteDelete();
        _context.Calendars.Remove(current);
        Save();
        beforeCommit?.Invoke();
        transaction.Commit();
        return true;
    }

    private void RevokeActiveFeeds(string organizationId, string calendarId, DateTimeOffset at)
    {
        var now = CalendarRules.Timestamp(at);
        var feeds = _context.Feeds
            .Where(item => item.OrganizationId == organizationId
                && item.CalendarId == calendarId
                && item.Status == "active")
            .ToList();
        foreach (var feed in feeds)
        {
            feed.Status = "revoked";
            feed.RevokedAt = now;
            feed.UpdatedAt = now;
            feed.Version += 1;
        }

        Save();
    }

    public CalendarFeedRecord CreateFeed(CalendarFeedRecord feed)
    {
        ArgumentNullException.ThrowIfNull(feed);
        var normalized = CalendarRules.ValidateFeed(feed);
        var organizationId = UseOrganization(normalized.OrganizationId);
        using var transaction = _context.Database.BeginTransaction();
        var calendar = _context.Calendars.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.CalendarId == normalized.CalendarId)
            ?? throw new CalendarNotFoundException("Calendar was not found.");
        var calendarRecord = ToRecord(calendar);
        if (calendarRecord.Status != CalendarStatus.Active)
        {
            throw CalendarRules.Invalid("An archived calendar cannot accept feeds.");
        }

        if (calendarRecord.Scope != normalized.Scope)
        {
            throw CalendarRules.Invalid("feed.scope must match the calendar scope.");
        }

        if (_directory is not null
            && !_directory.IsActiveOrganizationUser(
                normalized.OrganizationId,
                normalized.PublisherUserId))
        {
            throw CalendarRules.Invalid("The feed publisher must be an active organization user.");
        }

        _context.Feeds.Add(ToEntity(normalized));
        SaveConflict(
            "A feed with this id or token selector already exists.",
            "calendar.feed.conflict");
        transaction.Commit();
        return normalized;
    }

    public CalendarFeedRecord? GetFeed(string organizationId, string feedId)
    {
        organizationId = UseOrganization(organizationId);
        feedId = CalendarValidation.RequireId(feedId, "feedId");
        var entity = _context.Feeds.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.FeedId == feedId);
        return entity is null ? null : ToRecord(entity);
    }

    public IReadOnlyList<CalendarFeedRecord> ListFeeds(
        string organizationId,
        string? calendarId = null,
        CalendarFeedStatus? status = null,
        int limit = 200)
    {
        organizationId = UseOrganization(organizationId);
        if (calendarId is not null)
        {
            calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        }

        var bounded = Math.Clamp(limit, 1, 500);
        var query = _context.Feeds.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (calendarId is not null)
        {
            query = query.Where(item => item.CalendarId == calendarId);
        }

        if (status is not null)
        {
            var statusToken = CalendarRules.Token(status.Value);
            query = query.Where(item => item.Status == statusToken);
        }

        return query.OrderBy(item => item.CreatedAt).ThenBy(item => item.FeedId)
            .Take(bounded).ToList().Select(ToRecord).ToArray();
    }

    public CalendarFeedRecord RevokeFeed(
        string organizationId,
        string feedId,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = UseOrganization(organizationId);
        feedId = CalendarValidation.RequireId(feedId, "feedId");
        var revokedAt = at.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Feeds.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.FeedId == feedId)
            ?? throw new CalendarNotFoundException("Feed was not found.");
        var currentRecord = ToRecord(current);
        if (currentRecord.Version != expectedVersion)
        {
            throw new CalendarConflictException(
                "The feed version does not match the current version.",
                "calendar.feed.version-conflict");
        }

        if (currentRecord.Status == CalendarFeedStatus.Revoked)
        {
            transaction.Commit();
            return currentRecord;
        }

        var updated = CalendarRules.ValidateFeed(currentRecord with
        {
            Status = CalendarFeedStatus.Revoked,
            RevokedAt = revokedAt,
            UpdatedAt = revokedAt,
            Version = currentRecord.Version + 1,
        });
        ApplyFeed(current, updated);
        SaveConflict(
            "The feed changed since it was read.",
            "calendar.feed.version-conflict");
        transaction.Commit();
        return updated;
    }

    public CalendarFeedRecord? GetFeedByTokenSelector(string? tokenSelector)
    {
        var selector = CalendarRules.RequireTokenSelector(tokenSelector);
        UseTrusted("background-worker");
        var entity = _context.Feeds.AsNoTracking()
            .SingleOrDefault(item => item.TokenSelector == selector);
        return entity is null ? null : ToRecord(entity);
    }

    public CalendarFeedRecord UpdateFeedSelection(
        string organizationId,
        string feedId,
        string fieldSelectionJson,
        bool rotate,
        string? tokenSelector,
        string? tokenHash,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = UseOrganization(organizationId);
        feedId = CalendarValidation.RequireId(feedId, "feedId");
        var fields = CalendarRules.RequireJsonStringArray(
            fieldSelectionJson, "fieldSelectionJson", 32, 64);
        if (rotate)
        {
            tokenSelector = CalendarRules.RequireTokenSelector(tokenSelector);
            tokenHash = CalendarRules.RequireTokenHash(tokenHash);
        }

        var updatedAt = at.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Feeds.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.FeedId == feedId)
            ?? throw new CalendarNotFoundException("Feed was not found.");
        var currentRecord = ToRecord(current);
        if (currentRecord.Version != expectedVersion)
        {
            throw new CalendarConflictException(
                "The feed version does not match the current version.",
                "calendar.feed.version-conflict");
        }

        if (currentRecord.Status != CalendarFeedStatus.Active)
        {
            throw new CalendarConflictException("The feed is revoked.", "calendar.feed.revoked");
        }

        var calendar = _context.Calendars.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.CalendarId == currentRecord.CalendarId)
            ?? throw new CalendarNotFoundException("Calendar was not found.");
        if (ToRecord(calendar).Status != CalendarStatus.Active)
        {
            throw CalendarRules.Invalid("An archived calendar cannot change feeds.");
        }

        var updated = CalendarRules.ValidateFeed(currentRecord with
        {
            FieldSelectionJson = fields,
            TokenSelector = rotate ? tokenSelector! : currentRecord.TokenSelector,
            TokenHash = rotate ? tokenHash! : currentRecord.TokenHash,
            TokenVersion = rotate ? currentRecord.TokenVersion + 1 : currentRecord.TokenVersion,
            RotatedAt = rotate ? updatedAt : currentRecord.RotatedAt,
            UpdatedAt = updatedAt,
            Version = currentRecord.Version + 1,
        });
        ApplyFeed(current, updated);
        try
        {
            Save();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new CalendarConflictException(
                "The feed changed since it was read.",
                "calendar.feed.version-conflict");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            throw new CalendarConflictException(
                "A feed with this token selector already exists.",
                "calendar.feed.conflict");
        }

        transaction.Commit();
        return updated;
    }

    public CalendarFeedRecord RotateFeed(
        string organizationId,
        string feedId,
        string tokenSelector,
        string tokenHash,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = UseOrganization(organizationId);
        feedId = CalendarValidation.RequireId(feedId, "feedId");
        var selector = CalendarRules.RequireTokenSelector(tokenSelector);
        var hash = CalendarRules.RequireTokenHash(tokenHash);
        var rotatedAt = at.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Feeds.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.FeedId == feedId)
            ?? throw new CalendarNotFoundException("Feed was not found.");
        var currentRecord = ToRecord(current);
        if (currentRecord.Version != expectedVersion)
        {
            throw new CalendarConflictException(
                "The feed version does not match the current version.",
                "calendar.feed.version-conflict");
        }

        if (currentRecord.Status != CalendarFeedStatus.Active)
        {
            throw new CalendarConflictException("The feed is revoked.", "calendar.feed.revoked");
        }

        var updated = CalendarRules.ValidateFeed(currentRecord with
        {
            TokenSelector = selector,
            TokenHash = hash,
            TokenVersion = currentRecord.TokenVersion + 1,
            RotatedAt = rotatedAt,
            UpdatedAt = rotatedAt,
            Version = currentRecord.Version + 1,
        });
        ApplyFeed(current, updated);
        try
        {
            Save();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new CalendarConflictException(
                "The feed changed since it was read.",
                "calendar.feed.version-conflict");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            throw new CalendarConflictException(
                "A feed with this token selector already exists.",
                "calendar.feed.conflict");
        }

        transaction.Commit();
        return updated;
    }

    public CalendarFeedRecord? RestoreFeedForRollback(CalendarFeedRecord feed)
    {
        ArgumentNullException.ThrowIfNull(feed);
        var normalized = CalendarRules.ValidateFeed(feed);
        var organizationId = UseOrganization(normalized.OrganizationId);
        var current = _context.Feeds.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.FeedId == normalized.FeedId);
        if (current is null)
        {
            return normalized;
        }

        ApplyFeed(current, normalized);
        Save();
        return normalized;
    }

    public CalendarConnectionRecord CreateConnection(CalendarConnectionRecord connectionRecord)
    {
        ArgumentNullException.ThrowIfNull(connectionRecord);
        var normalized = CalendarRules.ValidateConnection(connectionRecord);
        if (_directory is not null
            && !_directory.IsActiveOrganizationUser(
                normalized.OrganizationId,
                normalized.OwnerUserId))
        {
            throw CalendarRules.Invalid("The connection owner must be an active organization user.");
        }

        UseOrganization(normalized.OrganizationId);
        _context.Connections.Add(ToEntity(normalized));
        SaveConflict(
            "A connection with this id already exists.",
            "calendar.connection.id-conflict");
        return normalized;
    }

    public CalendarConnectionRecord? GetConnection(string organizationId, string connectionId)
    {
        organizationId = UseOrganization(organizationId);
        connectionId = CalendarValidation.RequireId(connectionId, "connectionId");
        var entity = _context.Connections.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId
                && item.ConnectionId == connectionId);
        return entity is null ? null : ToRecord(entity);
    }

    public IReadOnlyList<CalendarConnectionRecord> ListConnections(
        string organizationId,
        CalendarConnectionStatus? status = null,
        int limit = 200)
    {
        organizationId = UseOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        var query = _context.Connections.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (status is not null)
        {
            var statusToken = CalendarRules.Token(status.Value);
            query = query.Where(item => item.Status == statusToken);
        }

        return query.OrderBy(item => item.CreatedAt).ThenBy(item => item.ConnectionId)
            .Take(bounded).ToList().Select(ToRecord).ToArray();
    }

    public CalendarConnectionRecord RevokeConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = UseOrganization(organizationId);
        connectionId = CalendarValidation.RequireId(connectionId, "connectionId");
        var revokedAt = at.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Connections.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
            ?? throw new CalendarNotFoundException("Connection was not found.");
        var currentRecord = ToRecord(current);
        if (currentRecord.Version != expectedVersion)
        {
            throw new CalendarConflictException(
                "The connection version does not match the current version.",
                "calendar.connection.version-conflict");
        }

        if (currentRecord.Status == CalendarConnectionStatus.Revoked)
        {
            transaction.Commit();
            return currentRecord;
        }

        var updated = CalendarRules.ValidateConnection(currentRecord with
        {
            Status = CalendarConnectionStatus.Revoked,
            SecretReference = null,
            RevokedAt = revokedAt,
            UpdatedAt = revokedAt,
            Version = currentRecord.Version + 1,
        });
        ApplyConnection(current, updated);
        SaveConflict(
            "The connection changed since it was read.",
            "calendar.connection.version-conflict");
        transaction.Commit();
        return updated;
    }

    public CalendarConnectionRecord UpdateConnection(
        CalendarConnectionRecord connection,
        int expectedVersion,
        DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var updatedAt = at.ToUniversalTime();
        var normalized = CalendarRules.ValidateConnection(connection with
        {
            UpdatedAt = updatedAt,
            Version = expectedVersion + 1,
        });
        if (normalized.Status == CalendarConnectionStatus.Revoked)
        {
            throw CalendarRules.Invalid("Use RevokeConnection to revoke a connection.");
        }

        var organizationId = UseOrganization(normalized.OrganizationId);
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Connections.SingleOrDefault(
            item => item.OrganizationId == organizationId
                && item.ConnectionId == normalized.ConnectionId)
            ?? throw new CalendarNotFoundException("Connection was not found.");
        var currentRecord = ToRecord(current);
        if (currentRecord.Version != expectedVersion)
        {
            throw new CalendarConflictException(
                "The connection version does not match the current version.",
                "calendar.connection.version-conflict");
        }

        if (currentRecord.Status == CalendarConnectionStatus.Revoked)
        {
            throw new CalendarConflictException(
                "A revoked connection cannot be changed.",
                "calendar.connection.revoked");
        }

        if (currentRecord.OwnerType != normalized.OwnerType
            || !string.Equals(currentRecord.OwnerUserId, normalized.OwnerUserId, StringComparison.Ordinal)
            || !string.Equals(currentRecord.Provider, normalized.Provider, StringComparison.Ordinal)
            || currentRecord.CreatedAt != normalized.CreatedAt)
        {
            throw CalendarRules.Invalid("connection ownership, provider and createdAt cannot change.");
        }

        ApplyConnection(current, normalized with { RevokedAt = currentRecord.RevokedAt });
        SaveConflict(
            "The connection changed since it was read.",
            "calendar.connection.version-conflict");
        transaction.Commit();
        return normalized;
    }

    public CalendarConnectionRecord RestoreConnectionForRollback(CalendarConnectionRecord connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var normalized = CalendarRules.ValidateConnection(connection);
        var organizationId = UseOrganization(normalized.OrganizationId);
        var current = _context.Connections.SingleOrDefault(
            item => item.OrganizationId == organizationId
                && item.ConnectionId == normalized.ConnectionId);
        if (current is null)
        {
            return normalized;
        }

        ApplyConnection(current, normalized);
        Save();
        return normalized;
    }
}
