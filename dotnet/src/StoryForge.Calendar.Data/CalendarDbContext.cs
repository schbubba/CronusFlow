using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Calendar.Data;

public sealed class CalendarDbContext : StoryForgeModuleDbContext
{
    public CalendarDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal DbSet<PlatformCalendarEntity> Calendars => Set<PlatformCalendarEntity>();
    internal DbSet<PlatformEventEntity> Events => Set<PlatformEventEntity>();
    internal DbSet<PlatformEventOccurrenceEntity> Occurrences => Set<PlatformEventOccurrenceEntity>();
    internal DbSet<PlatformEventParticipantEntity> Participants => Set<PlatformEventParticipantEntity>();
    internal DbSet<PlatformEventReminderEntity> Reminders => Set<PlatformEventReminderEntity>();
    internal DbSet<PlatformFeedEntity> Feeds => Set<PlatformFeedEntity>();
    internal DbSet<PlatformConnectionEntity> Connections => Set<PlatformConnectionEntity>();
    internal DbSet<PlatformSyncBindingEntity> Bindings => Set<PlatformSyncBindingEntity>();
    internal DbSet<PlatformSyncMappingEntity> Mappings => Set<PlatformSyncMappingEntity>();
    internal DbSet<PlatformSyncConflictEntity> Conflicts => Set<PlatformSyncConflictEntity>();
    internal DbSet<PlatformSyncOutboxEntity> Outbox => Set<PlatformSyncOutboxEntity>();
    internal DbSet<CalendarMigrationEntity> Migrations => Set<CalendarMigrationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<PlatformCalendarEntity>(entity =>
        {
            entity.ToTable("platform_calendars");
            entity.HasKey(item => item.CalendarId);
            entity.Property(item => item.CalendarId).HasColumnName("calendar_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Scope).HasColumnName("scope").IsRequired();
            entity.Property(item => item.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(item => item.ProjectId).HasColumnName("project_id");
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.TimeZone).HasColumnName("time_zone").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<PlatformEventEntity>(entity =>
        {
            entity.ToTable("platform_events");
            entity.HasKey(item => item.EventId);
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.CalendarId).HasColumnName("calendar_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.OrganizerUserId).HasColumnName("organizer_user_id").IsRequired();
            entity.Property(item => item.Title).HasColumnName("title").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.Location).HasColumnName("location");
            entity.Property(item => item.MeetingUrl).HasColumnName("meeting_url");
            entity.Property(item => item.Visibility).HasColumnName("visibility").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.AllDay).HasColumnName("all_day").ValueGeneratedNever();
            entity.Property(item => item.StartAt).HasColumnName("start_at");
            entity.Property(item => item.EndAt).HasColumnName("end_at");
            entity.Property(item => item.StartDate).HasColumnName("start_date");
            entity.Property(item => item.EndDateExclusive).HasColumnName("end_date_exclusive");
            entity.Property(item => item.TimeZone).HasColumnName("time_zone").IsRequired();
            entity.Property(item => item.RecurrenceFrequency).HasColumnName("recurrence_frequency");
            entity.Property(item => item.RecurrenceInterval).HasColumnName("recurrence_interval");
            entity.Property(item => item.RecurrenceByDayJson).HasColumnName("recurrence_by_day_json").IsRequired();
            entity.Property(item => item.RecurrenceCount).HasColumnName("recurrence_count");
            entity.Property(item => item.RecurrenceUntilKind).HasColumnName("recurrence_until_kind");
            entity.Property(item => item.RecurrenceUntilValue).HasColumnName("recurrence_until_value");
            entity.Property(item => item.Sequence).HasColumnName("sequence").ValueGeneratedNever();
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.CancelledAt).HasColumnName("cancelled_at");
        });

        modelBuilder.Entity<PlatformEventOccurrenceEntity>(entity =>
        {
            entity.ToTable("platform_event_occurrences");
            entity.HasKey(item => item.OccurrenceId);
            entity.Property(item => item.OccurrenceId).HasColumnName("occurrence_id").IsRequired();
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.OccurrenceKey).HasColumnName("occurrence_key").IsRequired();
            entity.Property(item => item.Action).HasColumnName("action").IsRequired();
            entity.Property(item => item.ReplacementAllDay).HasColumnName("replacement_all_day").ValueGeneratedNever();
            entity.Property(item => item.ReplacementStartAt).HasColumnName("replacement_start_at");
            entity.Property(item => item.ReplacementEndAt).HasColumnName("replacement_end_at");
            entity.Property(item => item.ReplacementStartDate).HasColumnName("replacement_start_date");
            entity.Property(item => item.ReplacementEndDateExclusive).HasColumnName("replacement_end_date_exclusive");
            entity.Property(item => item.ReplacementTitle).HasColumnName("replacement_title");
            entity.Property(item => item.ReplacementDescription).HasColumnName("replacement_description");
            entity.Property(item => item.ReplacementLocation).HasColumnName("replacement_location");
            entity.Property(item => item.ReplacementMeetingUrl).HasColumnName("replacement_meeting_url");
            entity.Property(item => item.ReplacementRemindersJson).HasColumnName("replacement_reminders_json");
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<PlatformEventParticipantEntity>(entity =>
        {
            entity.ToTable("platform_event_participants");
            entity.HasKey(item => new { item.EventId, item.UserId });
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.UserId).HasColumnName("user_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.Role).HasColumnName("role").IsRequired();
            entity.Property(item => item.Response).HasColumnName("response").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<PlatformEventReminderEntity>(entity =>
        {
            entity.ToTable("platform_event_reminders");
            entity.HasKey(item => new { item.EventId, item.MinutesBeforeStart });
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.MinutesBeforeStart).HasColumnName("minutes_before_start").ValueGeneratedNever();
            entity.Property(item => item.DisplayMethod).HasColumnName("display_method").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<PlatformFeedEntity>(entity =>
        {
            entity.ToTable("platform_feeds");
            entity.HasKey(item => item.FeedId);
            entity.Property(item => item.FeedId).HasColumnName("feed_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.CalendarId).HasColumnName("calendar_id").IsRequired();
            entity.Property(item => item.Scope).HasColumnName("scope").IsRequired();
            entity.Property(item => item.PublisherUserId).HasColumnName("publisher_user_id").IsRequired();
            entity.Property(item => item.FieldSelectionJson).HasColumnName("field_selection_json").IsRequired();
            entity.Property(item => item.TokenSelector).HasColumnName("token_selector").IsRequired();
            entity.Property(item => item.TokenHash).HasColumnName("token_hash").IsRequired();
            entity.Property(item => item.TokenVersion).HasColumnName("token_version").ValueGeneratedNever();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.RotatedAt).HasColumnName("rotated_at");
            entity.Property(item => item.RevokedAt).HasColumnName("revoked_at");
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever().IsConcurrencyToken();
        });

        modelBuilder.Entity<PlatformConnectionEntity>(entity =>
        {
            entity.ToTable("platform_connections");
            entity.HasKey(item => item.ConnectionId);
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
            entity.Property(item => item.OwnerType).HasColumnName("owner_type").IsRequired();
            entity.Property(item => item.Provider).HasColumnName("provider").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.SecretReference).HasColumnName("secret_reference");
            entity.Property(item => item.GrantedScopesJson).HasColumnName("granted_scopes_json").IsRequired();
            entity.Property(item => item.AccountLabel).HasColumnName("account_label");
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.RevokedAt).HasColumnName("revoked_at");
        });

        modelBuilder.Entity<PlatformSyncBindingEntity>(entity =>
        {
            entity.ToTable("platform_sync_bindings");
            entity.HasKey(item => item.BindingId);
            entity.Property(item => item.BindingId).HasColumnName("binding_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.CalendarId).HasColumnName("calendar_id").IsRequired();
            entity.Property(item => item.Direction).HasColumnName("direction").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.ExternalCalendarId).HasColumnName("external_calendar_id").IsRequired();
            entity.Property(item => item.SyncToken).HasColumnName("sync_token");
            entity.Property(item => item.ChannelMetadataJson).HasColumnName("channel_metadata_json");
            entity.Property(item => item.LastSuccessAt).HasColumnName("last_success_at");
            entity.Property(item => item.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<PlatformSyncMappingEntity>(entity =>
        {
            entity.ToTable("platform_sync_mappings");
            entity.HasKey(item => item.MappingId);
            entity.Property(item => item.MappingId).HasColumnName("mapping_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.BindingId).HasColumnName("binding_id").IsRequired();
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.ExternalCalendarId).HasColumnName("external_calendar_id").IsRequired();
            entity.Property(item => item.ExternalEventId).HasColumnName("external_event_id");
            entity.Property(item => item.ICalUid).HasColumnName("ical_uid").IsRequired();
            entity.Property(item => item.ExternalEtag).HasColumnName("external_etag");
            entity.Property(item => item.ExternalUpdatedAt).HasColumnName("external_updated_at");
            entity.Property(item => item.LastSyncedLocalVersion).HasColumnName("last_synced_local_version").ValueGeneratedNever();
            entity.Property(item => item.LastSyncedHash).HasColumnName("last_synced_hash");
            entity.Property(item => item.LocalTombstoneAt).HasColumnName("local_tombstone_at");
            entity.Property(item => item.ExternalTombstoneAt).HasColumnName("external_tombstone_at");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired().IsConcurrencyToken();
        });

        modelBuilder.Entity<PlatformSyncConflictEntity>(entity =>
        {
            entity.ToTable("platform_sync_conflicts");
            entity.HasKey(item => item.ConflictId);
            entity.Property(item => item.ConflictId).HasColumnName("conflict_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.BindingId).HasColumnName("binding_id").IsRequired();
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.FieldsJson).HasColumnName("fields_json").IsRequired();
            entity.Property(item => item.LocalVersion).HasColumnName("local_version").ValueGeneratedNever();
            entity.Property(item => item.LocalHash).HasColumnName("local_hash").IsRequired();
            entity.Property(item => item.ExternalEtag).HasColumnName("external_etag");
            entity.Property(item => item.ExternalHash).HasColumnName("external_hash");
            entity.Property(item => item.State).HasColumnName("state").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.ResolvedAt).HasColumnName("resolved_at");
        });

        modelBuilder.Entity<PlatformSyncOutboxEntity>(entity =>
        {
            entity.ToTable("platform_sync_outbox");
            entity.HasKey(item => item.OutboxId);
            entity.Property(item => item.OutboxId).HasColumnName("outbox_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.BindingId).HasColumnName("binding_id").IsRequired();
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.EventVersion).HasColumnName("event_version").ValueGeneratedNever();
            entity.Property(item => item.Operation).HasColumnName("operation").IsRequired();
            entity.Property(item => item.IdempotencyKey).HasColumnName("idempotency_key").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Attempts).HasColumnName("attempts").ValueGeneratedNever();
            entity.Property(item => item.LeaseOwner).HasColumnName("lease_owner");
            entity.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at");
            entity.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at").IsRequired();
            entity.Property(item => item.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(item => item.ExternalEventId).HasColumnName("external_event_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.CompletedAt).HasColumnName("completed_at");
        });

        modelBuilder.Entity<CalendarMigrationEntity>(entity =>
        {
            entity.ToTable("schema_migrations");
            entity.HasKey(item => item.Version);
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.AppliedAt).HasColumnName("applied_at").IsRequired();
        });

        StoryForgeQueryFilters.ApplyOrganizationScope<PlatformCalendarEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PlatformEventEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PlatformEventOccurrenceEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PlatformEventParticipantEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PlatformEventReminderEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PlatformFeedEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PlatformConnectionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PlatformSyncBindingEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PlatformSyncMappingEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PlatformSyncConflictEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PlatformSyncOutboxEntity>(modelBuilder, this, entity => entity.OrganizationId);

        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class PlatformCalendarEntity : IOrganizationScopedEntity
{
    public string CalendarId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;
    public string? OwnerUserId { get; set; }
    public string? ProjectId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string TimeZone { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class PlatformEventEntity : IOrganizationScopedEntity
{
    public string EventId { get; set; } = string.Empty;
    public string CalendarId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string OrganizerUserId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Location { get; set; }
    public string? MeetingUrl { get; set; }
    public string Visibility { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int AllDay { get; set; }
    public string? StartAt { get; set; }
    public string? EndAt { get; set; }
    public string? StartDate { get; set; }
    public string? EndDateExclusive { get; set; }
    public string TimeZone { get; set; } = string.Empty;
    public string? RecurrenceFrequency { get; set; }
    public int? RecurrenceInterval { get; set; }
    public string RecurrenceByDayJson { get; set; } = "[]";
    public int? RecurrenceCount { get; set; }
    public string? RecurrenceUntilKind { get; set; }
    public string? RecurrenceUntilValue { get; set; }
    public int Sequence { get; set; }
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? CancelledAt { get; set; }
}

internal sealed class PlatformEventOccurrenceEntity : IOrganizationScopedEntity
{
    public string OccurrenceId { get; set; } = string.Empty;
    public string EventId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string OccurrenceKey { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public int? ReplacementAllDay { get; set; }
    public string? ReplacementStartAt { get; set; }
    public string? ReplacementEndAt { get; set; }
    public string? ReplacementStartDate { get; set; }
    public string? ReplacementEndDateExclusive { get; set; }
    public string? ReplacementTitle { get; set; }
    public string? ReplacementDescription { get; set; }
    public string? ReplacementLocation { get; set; }
    public string? ReplacementMeetingUrl { get; set; }
    public string? ReplacementRemindersJson { get; set; }
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class PlatformEventParticipantEntity : IOrganizationScopedEntity
{
    public string EventId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Response { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class PlatformEventReminderEntity : IOrganizationScopedEntity
{
    public string EventId { get; set; } = string.Empty;
    public int MinutesBeforeStart { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string DisplayMethod { get; set; } = "display";
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class PlatformFeedEntity : IOrganizationScopedEntity
{
    public string FeedId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string CalendarId { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;
    public string PublisherUserId { get; set; } = string.Empty;
    public string FieldSelectionJson { get; set; } = "[]";
    public string TokenSelector { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public int TokenVersion { get; set; }
    public string Status { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string? RotatedAt { get; set; }
    public string? RevokedAt { get; set; }
    public string UpdatedAt { get; set; } = string.Empty;
    public int Version { get; set; }
}

internal sealed class PlatformConnectionEntity : IOrganizationScopedEntity
{
    public string ConnectionId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string OwnerUserId { get; set; } = string.Empty;
    public string OwnerType { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? SecretReference { get; set; }
    public string GrantedScopesJson { get; set; } = "[]";
    public string? AccountLabel { get; set; }
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? RevokedAt { get; set; }
}

internal sealed class PlatformSyncBindingEntity : IOrganizationScopedEntity
{
    public string BindingId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string CalendarId { get; set; } = string.Empty;
    public string Direction { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string ExternalCalendarId { get; set; } = string.Empty;
    public string? SyncToken { get; set; }
    public string? ChannelMetadataJson { get; set; }
    public string? LastSuccessAt { get; set; }
    public string? LastErrorCode { get; set; }
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class PlatformSyncMappingEntity : IOrganizationScopedEntity
{
    public string MappingId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string BindingId { get; set; } = string.Empty;
    public string EventId { get; set; } = string.Empty;
    public string ExternalCalendarId { get; set; } = string.Empty;
    public string? ExternalEventId { get; set; }
    public string ICalUid { get; set; } = string.Empty;
    public string? ExternalEtag { get; set; }
    public string? ExternalUpdatedAt { get; set; }
    public int LastSyncedLocalVersion { get; set; }
    public string? LastSyncedHash { get; set; }
    public string? LocalTombstoneAt { get; set; }
    public string? ExternalTombstoneAt { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class PlatformSyncConflictEntity : IOrganizationScopedEntity
{
    public string ConflictId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string BindingId { get; set; } = string.Empty;
    public string EventId { get; set; } = string.Empty;
    public string FieldsJson { get; set; } = "{}";
    public int LocalVersion { get; set; }
    public string LocalHash { get; set; } = string.Empty;
    public string? ExternalEtag { get; set; }
    public string? ExternalHash { get; set; }
    public string State { get; set; } = string.Empty;
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? ResolvedAt { get; set; }
}

internal sealed class PlatformSyncOutboxEntity : IOrganizationScopedEntity
{
    public string OutboxId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string BindingId { get; set; } = string.Empty;
    public string EventId { get; set; } = string.Empty;
    public int EventVersion { get; set; }
    public string Operation { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public string? LeaseOwner { get; set; }
    public string? LeaseExpiresAt { get; set; }
    public string NextAttemptAt { get; set; } = string.Empty;
    public string? LastErrorCode { get; set; }
    public string? ExternalEventId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? CompletedAt { get; set; }
}

internal sealed class CalendarMigrationEntity
{
    public int Version { get; set; }
    public string Name { get; set; } = string.Empty;
    public string AppliedAt { get; set; } = string.Empty;
}
